using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
#if !NATIVE_CSHARP
using System.Reflection;
#endif
using System.Runtime.ExceptionServices;
using System.Text;
using WebLingo.Bytecode;
using WebLingo.Compiler;
using WebLingo.Core;
using WebLingo.Language;
using WebLingo.Platform.Abstractions;
using WebLingo.Platform.DotNet;
using WebLingo.Runtime;
using WebLingo.StdLib;
using WebLingo.StdLib.Compression;
using WebLingo.StdLib.Console;
using WebLingo.StdLib.Crypto;
using WebLingo.StdLib.Csv;
using WebLingo.StdLib.Math;
using WebLingo.StdLib.Path;
using WebLingo.StdLib.Random;
using WebLingo.StdLib.Tasks;
using WebLingo.StdLib.Url;
using WebLingo.VM;

namespace WebLingo.Embed;

/// <summary>Result status codes matching <c>maxlingo_status</c> in <c>Bindings/C/maxlingo.h</c>.</summary>
public enum MaxLingoStatus
{
    Ok = 0,
    CompileError = 1,
    RuntimeError = 2,
    BudgetExceeded = 3,
    Cancelled = 4,
    InvalidArgument = 5
}

/// <summary>Value kind discriminators matching <c>maxlingo_value_kind</c> in <c>Bindings/C/maxlingo.h</c>.</summary>
public enum MaxLingoValueKind
{
    Null = 0,
    Bool = 1,
    Int64 = 2,
    Double = 3,
    String = 4,
    Array = 5,
    Map = 6,
    Other = 7,
    Function = 8
}

/// <summary>
/// Opaque handle to a retained script function (closure, bound method, or callable) kept alive across calls.
/// Its originating script's heap and captured globals remain live until every retained handle for that run is
/// disposed (or collected) or the owning <see cref="MaxLingoEngine"/> is disposed.
/// </summary>
public sealed class MaxLingoFunction : IDisposable
{
    private readonly MaxLingoEngine.RetainedSession _session;
    private readonly WebLingoValue _rawValue;
    private int _slot;
    private int _released;

    internal MaxLingoFunction(MaxLingoEngine.RetainedSession session, int slot, WebLingoValue rawValue)
    {
        _session = session;
        _slot = slot;
        _rawValue = rawValue;
    }

    internal MaxLingoEngine.RetainedSession Session => _session;
    internal WebLingoValue RawValue => _rawValue;

    public bool IsReleased => Volatile.Read(ref _released) != 0 || _session.IsDisposed;

    internal bool TryGetTarget(out MaxLingoEngine.RetainedSession session, out WebLingoValue value)
    {
        if (Volatile.Read(ref _released) != 0 || _session.IsDisposed)
        {
            session = null!;
            value = WebLingoValue.Null;
            return false;
        }
        session = _session;
        value = _rawValue;
        return true;
    }

    public void Dispose()
    {
        ReleaseCore();
#if !NATIVE_CSHARP
        GC.SuppressFinalize(this);
#endif
    }

#if !NATIVE_CSHARP
    ~MaxLingoFunction() => ReleaseCore();
#endif

    private void ReleaseCore()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0) return;
        var slot = Interlocked.Exchange(ref _slot, -1);
        if (slot >= 0) _session.ReleaseHandle(slot);
    }

    public override bool Equals(object? obj) =>
        obj is MaxLingoFunction other
        && !IsReleased && !other.IsReleased
        && ReferenceEquals(_session, other._session)
        && _rawValue.Equals(other._rawValue);

    public override int GetHashCode() => HashCode.Combine(_session, _rawValue);
}

/// <summary>
/// Managed value passed into <see cref="MaxLingoEngine.Call(MaxLingoFunction, MaxLingoValue[])"/> or returned in
/// <see cref="MaxLingoResult.ReturnValue"/>.
/// </summary>
public readonly struct MaxLingoValue
{
    private readonly bool _isJsonPayload;

    private MaxLingoValue(
        MaxLingoValueKind kind,
        bool boolValue = false,
        long int64Value = 0,
        double doubleValue = 0.0,
        string? stringValue = null,
        string? jsonValue = null,
        MaxLingoFunction? functionValue = null,
        bool isJsonPayload = false)
    {
        Kind = kind;
        BoolValue = boolValue;
        Int64Value = int64Value;
        DoubleValue = doubleValue;
        StringValue = stringValue ?? "";
        JsonValue = jsonValue ?? "null";
        FunctionValue = functionValue;
        _isJsonPayload = isJsonPayload;
    }

    public MaxLingoValueKind Kind { get; }
    public bool BoolValue { get; }
    public long Int64Value { get; }
    public double DoubleValue { get; }
    public string StringValue { get; }
    public string JsonValue { get; }
    public MaxLingoFunction? FunctionValue { get; }
    internal bool IsJsonPayload => _isJsonPayload;

    public static MaxLingoValue Null => new(MaxLingoValueKind.Null, stringValue: "null", jsonValue: "null");

    public static MaxLingoValue FromBool(bool value) =>
        new(MaxLingoValueKind.Bool, boolValue: value, int64Value: value ? 1 : 0,
            stringValue: value ? "true" : "false", jsonValue: value ? "true" : "false");

    public static MaxLingoValue FromInt64(long value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        return new(MaxLingoValueKind.Int64, int64Value: value, doubleValue: value, stringValue: text, jsonValue: text);
    }

    public static MaxLingoValue FromDouble(double value)
    {
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        var json = double.IsFinite(value) ? text : "null";
        return new(MaxLingoValueKind.Double, int64Value: (long)value, doubleValue: value, stringValue: text, jsonValue: json);
    }

    public static MaxLingoValue FromString(string value) =>
        new(MaxLingoValueKind.String, stringValue: value, jsonValue: MaxLingoCallContext.EscapeJsonString(value));

    /// <summary>Creates an argument parsed from UTF-8 JSON into native WebLingo values (arrays, maps, primitives) on the target heap.</summary>
    public static MaxLingoValue FromJson(string json) =>
        new(MaxLingoValueKind.Other, stringValue: json, jsonValue: json, isJsonPayload: true);

    public static MaxLingoValue FromFunction(MaxLingoFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return new(MaxLingoValueKind.Function, stringValue: "function", jsonValue: "\"function\"", functionValue: function);
    }

    internal static MaxLingoValue FromRuntimeValue(WebLingoValue value, WebLingoHeap heap)
    {
        var kind = MaxLingoCallContext.Classify(value, heap);
        var text = value.Kind == WebLingoValueKind.String ? heap.GetString(value) : WebLingoValueFormatter.Format(value, heap);
        var builder = new WebLingoJsonBuilder(heap, value, WebLingoValue.FromInt64(0));
        var json = builder.TryBuild(out _, out _) ? builder.Text : MaxLingoCallContext.EscapeJsonString(text);
        return kind switch
        {
            MaxLingoValueKind.Null => Null,
            MaxLingoValueKind.Bool => FromBool(value.AsBoolean),
            MaxLingoValueKind.Int64 => FromInt64(value.AsInt64),
            MaxLingoValueKind.Double => new(MaxLingoValueKind.Double, int64Value: (long)value.AsBinary64,
                doubleValue: value.AsBinary64, stringValue: text, jsonValue: json),
            MaxLingoValueKind.String => new(MaxLingoValueKind.String, stringValue: text, jsonValue: json),
            _ => new(kind, stringValue: text, jsonValue: json)
        };
    }
}

/// <summary>One compiler or runtime diagnostic with 1-based line and column.</summary>
public sealed record MaxLingoDiagnostic(string Code, string Message, int Line, int Column, string? Source = null);

/// <summary>Outcome of compiling, checking, running a script/bytecode module, or calling a retained function.</summary>
public sealed class MaxLingoResult
{
    public MaxLingoStatus Status { get; init; }
    public bool Ok => Status == MaxLingoStatus.Ok;
    public string Output { get; init; } = "";
    public string ErrorText { get; init; } = "";
    public IReadOnlyList<MaxLingoDiagnostic> Diagnostics { get; init; } = [];
    public byte[] Bytecode { get; init; } = [];
    public MaxLingoValue ReturnValue { get; init; } = MaxLingoValue.Null;

    public static MaxLingoResult Invalid(string message) => new()
    {
        Status = MaxLingoStatus.InvalidArgument,
        ErrorText = message,
        Diagnostics = [new MaxLingoDiagnostic("ML0001", message, 1, 1)]
    };
}

/// <summary>Delegate invoked when a script calls a host-registered function.</summary>
public delegate bool MaxLingoHostFunction(MaxLingoCallContext call);

/// <summary>Active host-function call context: argument inspection and return/error setting.</summary>
public sealed class MaxLingoCallContext
{
    private readonly WebLingoValue[] _args;
    private readonly WebLingoHeap _heap;
    private readonly MaxLingoEngine.RetainedSession? _session;
    private WebLingoValue _returnValue = WebLingoValue.Null;
    private WebLingoRuntimeError? _error;

    internal MaxLingoCallContext(ReadOnlySpan<WebLingoValue> args, WebLingoHeap heap, MaxLingoEngine.RetainedSession? session = null)
    {
        _args = args.ToArray();
        _heap = heap;
        _session = session;
    }

    public int ArgCount => _args.Length;

    internal static MaxLingoValueKind Classify(WebLingoValue value, WebLingoHeap heap) => value.Kind switch
    {
        WebLingoValueKind.Null => MaxLingoValueKind.Null,
        WebLingoValueKind.Boolean => MaxLingoValueKind.Bool,
        WebLingoValueKind.Int64 => MaxLingoValueKind.Int64,
        WebLingoValueKind.Binary64 => MaxLingoValueKind.Double,
        WebLingoValueKind.String => MaxLingoValueKind.String,
        WebLingoValueKind.Array => MaxLingoValueKind.Array,
        WebLingoValueKind.Map => MaxLingoValueKind.Map,
        WebLingoValueKind.Function or WebLingoValueKind.BoundMethod or WebLingoValueKind.Builtin => MaxLingoValueKind.Function,
        WebLingoValueKind.Instance when heap.IsCallable(value) => MaxLingoValueKind.Function,
        _ => MaxLingoValueKind.Other
    };

    public MaxLingoValueKind GetArgKind(int index)
    {
        if ((uint)index >= (uint)_args.Length) return MaxLingoValueKind.Null;
        return Classify(_args[index], _heap);
    }

    /// <summary>
    /// Retains the script function (closure, bound method, or callable) at <paramref name="index"/> so the host can
    /// invoke it later via <see cref="MaxLingoEngine.Call(MaxLingoFunction, MaxLingoValue[])"/>. Returns <c>null</c>
    /// if the argument is out of range or is not callable.
    /// </summary>
    public MaxLingoFunction? GetArgFunction(int index)
    {
        if ((uint)index >= (uint)_args.Length || _session is null) return null;
        var value = _args[index];
        if (Classify(value, _heap) != MaxLingoValueKind.Function) return null;
        return _session.RetainFunction(value);
    }

    public bool GetArgBool(int index) =>
        (uint)index < (uint)_args.Length && _args[index].Kind == WebLingoValueKind.Boolean && _args[index].AsBoolean;

    public long GetArgInt64(int index)
    {
        if ((uint)index >= (uint)_args.Length) return 0;
        return _args[index].Kind switch
        {
            WebLingoValueKind.Int64 => _args[index].AsInt64,
            WebLingoValueKind.Binary64 => (long)_args[index].AsBinary64,
            WebLingoValueKind.Boolean => _args[index].AsBoolean ? 1 : 0,
            _ => 0
        };
    }

    public double GetArgDouble(int index)
    {
        if ((uint)index >= (uint)_args.Length) return 0.0;
        return _args[index].Kind switch
        {
            WebLingoValueKind.Binary64 => _args[index].AsBinary64,
            WebLingoValueKind.Int64 => _args[index].AsInt64,
            _ => 0.0
        };
    }

    public string GetArgString(int index)
    {
        if ((uint)index >= (uint)_args.Length) return "";
        var value = _args[index];
        return value.Kind == WebLingoValueKind.String ? _heap.GetString(value) : WebLingoValueFormatter.Format(value, _heap);
    }

    public string GetArgJson(int index)
    {
        if ((uint)index >= (uint)_args.Length) return "null";
        var builder = new WebLingoJsonBuilder(_heap, _args[index], WebLingoValue.FromInt64(0));
        if (builder.TryBuild(out _, out _)) return builder.Text;
        return EscapeJsonString(GetArgString(index));
    }

    public void ReturnNull() => _returnValue = WebLingoValue.Null;
    public void ReturnBool(bool value) => _returnValue = WebLingoValue.FromBoolean(value);
    public void ReturnInt64(long value) => _returnValue = WebLingoValue.FromInt64(value);
    public void ReturnDouble(double value) => _returnValue = WebLingoValue.FromBinary64(value);

    public bool ReturnString(string value)
    {
        if (_heap.TryAllocateString(value, out var allocated, out var err))
        {
            _returnValue = allocated;
            return true;
        }
        _error = err ?? new WebLingoRuntimeError(WebLingoDiagnosticCodes.BudgetExceeded, "Heap budget exceeded.");
        return false;
    }

    public bool ReturnJson(string json)
    {
        if (WebLingoJsonParser.TryParse(json, _heap, out var parsed, out var err))
        {
            _returnValue = parsed;
            return true;
        }
        _error = err ?? new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, "Invalid JSON returned by host function.");
        return false;
    }

    /// <summary>Returns a retained script function back to the calling script (or <c>null</c> if <paramref name="function"/> is null).</summary>
    public bool ReturnFunction(MaxLingoFunction? function)
    {
        if (function is null)
        {
            _returnValue = WebLingoValue.Null;
            return true;
        }
        if (!function.TryGetTarget(out var targetSession, out var raw) || !ReferenceEquals(targetSession, _session))
        {
            _error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                "Function handle is released or belongs to a different script execution.");
            return false;
        }
        _returnValue = raw;
        return true;
    }

    public void SetError(string? code, string? message)
    {
        var effectiveCode = string.IsNullOrWhiteSpace(code) ? WebLingoDiagnosticCodes.InvalidOperation : code;
        var effectiveMessage = string.IsNullOrEmpty(message) ? "Host function failed." : message;
        _error = new WebLingoRuntimeError(effectiveCode, effectiveMessage);
    }

    internal bool TryFinish(out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        if (_error is not null)
        {
            result = WebLingoValue.Null;
            error = _error;
            return false;
        }
        result = _returnValue;
        error = null;
        return true;
    }

    internal static string EscapeJsonString(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(ch);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}

/// <summary>
/// Embeddable MaxLingo/WebLingo scripting engine with sandboxed built-in standard modules, host callback registration,
/// virtual host modules, resource budgets, and cooperative cancellation.
/// </summary>
public sealed class MaxLingoEngine : IDisposable
{
    public const int AbiVersion = 2;

#if NATIVE_CSHARP
    public static string ProductVersion => MaxLingoBuildInfo.ProductVersion;

    public static string? Commit => MaxLingoBuildInfo.Commit.Length > 0 ? MaxLingoBuildInfo.Commit : null;

    public static string BuildNumber =>
        MaxLingoBuildInfo.BuildStamp + (Commit is { } made ? "-" + made[..Math.Min(7, made.Length)] : "");

    public static string VersionString => $"MaxLingo {ProductVersion} ({BuildNumber})";
#else
    public static string ProductVersion { get; } =
        typeof(MaxLingoEngine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.27.0";

    public static string? Commit { get; } =
        typeof(MaxLingoEngine).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(m => m.Key == "Commit")?.Value is { Length: > 0 } c ? c : null;

    public static string BuildNumber { get; } =
        (typeof(MaxLingoEngine).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? "0") +
        (Commit is { } made ? "-" + made[..Math.Min(7, made.Length)] : "");

    public static string VersionString { get; } = $"MaxLingo {ProductVersion} ({BuildNumber})";
#endif

    private readonly Dictionary<string, string> _parameters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _virtualModules = new(StringComparer.Ordinal);
    private readonly List<RegisteredHostFunction> _hostFunctions = [];
    private readonly object _cancelLock = new();
    private readonly List<WebLingoCancellationSignal> _activeSignals = [];
    private readonly object _sessionsLock = new();
    private readonly HashSet<RetainedSession> _liveSessions = [];
    [ThreadStatic] private static RetainedSession? t_activeSession;

    public long MaxInstructions { get; set; } = long.MaxValue;
    public int MaxCallDepth { get; set; } = WebLingoResourceBudget.Default.MaxCallDepth;
    public long MaxHeapUnits { get; set; } = WebLingoResourceBudget.Default.MaxHeapUnits;
    public int TimeoutMilliseconds { get; set; }
    public Action<string>? OutputCallback { get; set; }

    public void SetParam(string name, string value)
    {
        if (string.IsNullOrEmpty(name)) return;
        _parameters[name] = value;
    }

    public void ClearParams() => _parameters.Clear();

    public bool RegisterModule(string moduleName, string source)
    {
        if (string.IsNullOrWhiteSpace(moduleName)) return false;
        _virtualModules[moduleName] = source;
        return true;
    }

    public bool RegisterFunction(string name, int arity, MaxLingoHostFunction callback)
    {
        if (!IsValidIdentifier(name) || arity < 0) return false;
        _hostFunctions.RemoveAll(f => f.Name == name);
        _hostFunctions.Add(new RegisteredHostFunction(name, arity, callback));
        return true;
    }

    /// <summary>
    /// Cancels any script or callback currently executing on this engine. Does not affect subsequent runs or calls.
    /// </summary>
    public void Cancel()
    {
        lock (_cancelLock)
        {
            for (var i = 0; i < _activeSignals.Count; i++)
            {
                _activeSignals[i].Cancel();
            }
        }
    }

    /// <summary>Releases a retained script function handle (equivalent to <see cref="MaxLingoFunction.Dispose"/>).</summary>
    public void ReleaseFunction(MaxLingoFunction? function) => function?.Dispose();

    /// <summary>Invokes a retained script function with the given arguments within this engine's current limits.</summary>
    public MaxLingoResult Call(MaxLingoFunction function, params MaxLingoValue[] arguments) =>
        Call(function, "<callback>", arguments);

    /// <summary>Invokes a retained script function with a diagnostic call name and arguments within this engine's current limits.</summary>
    public MaxLingoResult Call(MaxLingoFunction function, string name, params MaxLingoValue[] arguments)
    {
        if (function is null) return MaxLingoResult.Invalid("Function handle is null.");
        if (!function.TryGetTarget(out var session, out var callee))
        {
            return MaxLingoResult.Invalid("The MaxLingo function handle has been released.");
        }
        if (!ReferenceEquals(session.Owner, this))
        {
            return MaxLingoResult.Invalid("The MaxLingo function handle belongs to a different engine.");
        }
        var callName = string.IsNullOrWhiteSpace(name) ? "<callback>" : name;
        var args = arguments ?? [];
        if (session.IsCurrentThreadActive)
        {
            return InvokeRetained(session, callee, args, callName);
        }
        return RunOnCompilerStack(() => InvokeRetained(session, callee, args, callName));
    }

    /// <summary>Disposes all live retained script sessions and frees their VM heaps immediately.</summary>
    public void Dispose()
    {
        RetainedSession[] snapshot;
        lock (_sessionsLock)
        {
            snapshot = [.. _liveSessions];
            _liveSessions.Clear();
        }
        foreach (var session in snapshot) session.ForceDispose();
    }

    public MaxLingoResult Check(string source, string fileName = "script.maxl") =>
        RunOnCompilerStack(() => CheckCore(source, string.IsNullOrWhiteSpace(fileName) ? "script.maxl" : fileName));

    public MaxLingoResult Compile(string source, string fileName = "script.maxl") =>
        RunOnCompilerStack(() => CompileCore(source, string.IsNullOrWhiteSpace(fileName) ? "script.maxl" : fileName));

    public MaxLingoResult Run(string source, string fileName = "script.maxl") =>
        RunOnCompilerStack(() => RunCore(source, string.IsNullOrWhiteSpace(fileName) ? "script.maxl" : fileName));

    public MaxLingoResult RunBytecode(byte[] bytecode) =>
        RunOnCompilerStack(() => RunBytecodeCore(bytecode));

    private MaxLingoResult CheckCore(string source, string fileName)
    {
        var (_, options, _) = CreateHost();
        var result = new WebLingoCompiler(options).Compile(source, fileName);
        return ToCompileResult(result, source, fileName, includeBytecode: false);
    }

    private MaxLingoResult CompileCore(string source, string fileName)
    {
        var (_, options, _) = CreateHost();
        var result = new WebLingoCompiler(options).Compile(source, fileName);
        return ToCompileResult(result, source, fileName, includeBytecode: true);
    }

    private MaxLingoResult RunCore(string source, string fileName)
    {
        var (builtins, options, nativeResolver) = CreateHost();
        var compilation = new WebLingoCompiler(options).Compile(source, fileName);
        if (compilation.Module is null)
        {
            return ToCompileResult(compilation, source, fileName, includeBytecode: false);
        }
        var mainText = new WebLingoSourceText(source, fileName);
        WebLingoSourceLocation Locate(string? diagSource, int offset)
        {
            if (diagSource is null || diagSource == fileName) return mainText.GetLocation(offset);
            if (_virtualModules.TryGetValue(diagSource, out var modSrc)) return new WebLingoSourceText(modSrc, diagSource).GetLocation(offset);
            return new WebLingoSourceLocation(offset, 1, 1);
        }
        return ExecuteModule(compilation.Module, builtins, options, nativeResolver, fileName, Locate);
    }

    private MaxLingoResult RunBytecodeCore(byte[] bytecode)
    {
        if (bytecode.Length == 0) return MaxLingoResult.Invalid("Bytecode buffer is empty.");
        if (!WebLingoBytecodeFile.TryReadKind(bytecode, out var kind, out var kindErr))
        {
            var message = $"{WebLingoDiagnosticCodes.BytecodeVerificationFailure}: {kindErr}";
            return new MaxLingoResult
            {
                Status = MaxLingoStatus.CompileError,
                ErrorText = message,
                Diagnostics = [new MaxLingoDiagnostic(WebLingoDiagnosticCodes.BytecodeVerificationFailure, kindErr ?? "Invalid WLBC bytecode.", 1, 1)]
            };
        }
        string? readErr = null;
        if (kind != WebLingoBytecodeKind.Register || !WebLingoBytecodeFile.TryReadRegister(bytecode, out var module, out var positions, out readErr))
        {
            var why = readErr ?? "Unsupported bytecode VM kind.";
            return new MaxLingoResult
            {
                Status = MaxLingoStatus.CompileError,
                ErrorText = $"{WebLingoDiagnosticCodes.BytecodeVerificationFailure}: {why}",
                Diagnostics = [new MaxLingoDiagnostic(WebLingoDiagnosticCodes.BytecodeVerificationFailure, why, 1, 1)]
            };
        }
        var (builtins, options, nativeResolver) = CreateHost();
        foreach (var unit in module.Units)
        {
            if (unit.IsNative && !nativeResolver.TryResolve(module.Name, unit.Name, out _, out var why))
            {
                var msg = $"{unit.Name} cannot be loaded: {why}.";
                return new MaxLingoResult
                {
                    Status = MaxLingoStatus.RuntimeError,
                    ErrorText = msg,
                    Diagnostics = [new MaxLingoDiagnostic(WebLingoDiagnosticCodes.InvalidOperation, msg, 1, 1)]
                };
            }
        }
        WebLingoSourceLocation Locate(string? diagSource, int offset)
        {
            foreach (var table in positions)
            {
                if (table.Source == diagSource) return table.GetLocation(offset);
            }
            if (diagSource is not null && _virtualModules.TryGetValue(diagSource, out var modSrc))
            {
                return new WebLingoSourceText(modSrc, diagSource).GetLocation(offset);
            }
            return new WebLingoSourceLocation(offset, 1, 1);
        }
        return ExecuteModule(module, builtins, options, nativeResolver, module.Name, Locate);
    }

    private MaxLingoResult ExecuteModule(
        WebLingoCompiledModule module,
        WebLingoBuiltinRegistry builtins,
        WebLingoCompilerOptions options,
        EmbeddedNativeModuleResolver nativeResolver,
        string mainName,
        Func<string?, int, WebLingoSourceLocation> locate)
    {
        var outputBuffer = new StringBuilder();
        var outputSink = new CallbackTextOutput(outputBuffer, OutputCallback);
        var signal = new WebLingoCancellationSignal();
        Timer? timeoutTimer = null;

        lock (_cancelLock)
        {
            _activeSignals.Add(signal);
        }

        if (TimeoutMilliseconds > 0)
        {
            timeoutTimer = new Timer(static state => ((WebLingoCancellationSignal)state!).Cancel(),
                signal, TimeoutMilliseconds, Timeout.Infinite);
        }

        RetainedSession? retainedSession = null;
        var prevActiveSession = t_activeSession;
        try
        {
            var context = CreateExecutionContext(builtins, signal, outputSink, locate);
            var loader = new WebLingoModuleLoader(options);
            var vm = new WebLingoVirtualMachine { Loader = loader };
            var execution = vm.ExecuteSession(module, context, out var vmSession, created =>
            {
                retainedSession = new RetainedSession(this, created, builtins, nativeResolver, mainName, locate);
                retainedSession.BeginActiveCall();
                t_activeSession = retainedSession;
            });
            _ = vmSession;
            return BuildExecutionResult(execution, outputBuffer.ToString(), mainName, locate, MaxLingoValue.Null);
        }
        finally
        {
            t_activeSession = prevActiveSession;
            timeoutTimer?.Dispose();
            lock (_cancelLock)
            {
                _activeSignals.Remove(signal);
            }
            if (retainedSession is not null)
            {
                retainedSession.FinishInitialRun();
            }
        }
    }

    private MaxLingoResult InvokeRetained(
        RetainedSession session,
        WebLingoValue callee,
        MaxLingoValue[] arguments,
        string callName)
    {
        if (!session.TryEnterCall(out var enteredReentrant))
        {
            return MaxLingoResult.Invalid("The MaxLingo function handle has been released.");
        }

        var outputBuffer = new StringBuilder();
        var outputSink = new CallbackTextOutput(outputBuffer, OutputCallback);
        var signal = new WebLingoCancellationSignal();
        Timer? timeoutTimer = null;

        lock (_cancelLock)
        {
            _activeSignals.Add(signal);
        }

        if (TimeoutMilliseconds > 0)
        {
            timeoutTimer = new Timer(static state => ((WebLingoCancellationSignal)state!).Cancel(),
                signal, TimeoutMilliseconds, Timeout.Infinite);
        }

        var prevActiveSession = t_activeSession;
        t_activeSession = session;
        WebLingoValue[]? marshaledArgs = null;
        try
        {
            var heap = session.VmSession.Heap;
            marshaledArgs = arguments.Length == 0 ? [] : new WebLingoValue[arguments.Length];
            if (marshaledArgs.Length > 0) heap.AddRoots(marshaledArgs);
            try
            {
                for (var i = 0; i < arguments.Length; i++)
                {
                    if (!TryMarshalArgument(arguments[i], session, heap, out marshaledArgs[i], out var argError))
                    {
                        return MaxLingoResult.Invalid(argError);
                    }
                }

                var context = CreateExecutionContext(session.Builtins, signal, outputSink, session.Locate);
                var execution = session.VmSession.Invoke(callee, marshaledArgs, context, callName, out var rawReturn);
                var managedReturn = execution.Succeeded
                    ? MaxLingoValue.FromRuntimeValue(rawReturn, heap)
                    : MaxLingoValue.Null;
                return BuildExecutionResult(execution, outputBuffer.ToString(), session.MainName, session.Locate, managedReturn);
            }
            finally
            {
                if (marshaledArgs is { Length: > 0 }) heap.RemoveLastRoots(marshaledArgs);
            }
        }
        finally
        {
            t_activeSession = prevActiveSession;
            timeoutTimer?.Dispose();
            lock (_cancelLock)
            {
                _activeSignals.Remove(signal);
            }
            session.ExitCall(enteredReentrant);
        }
    }

    private WebLingoExecutionContext CreateExecutionContext(
        WebLingoBuiltinRegistry builtins,
        WebLingoCancellationSignal signal,
        IWebLingoTextOutput outputSink,
        Func<string?, int, WebLingoSourceLocation> locate)
    {
        var budget = WebLingoResourceBudget.Default with
        {
            MaxCallDepth = MaxCallDepth > 0 ? MaxCallDepth : WebLingoResourceBudget.Default.MaxCallDepth,
            MaxHeapUnits = MaxHeapUnits > 0 ? MaxHeapUnits : WebLingoResourceBudget.Default.MaxHeapUnits
        };
        return new WebLingoExecutionContext(new WebLingoWorkerId(0))
        {
            Services = builtins,
            Cancellation = signal,
            InstructionBudget = MaxInstructions > 0 ? MaxInstructions : long.MaxValue,
            Resources = budget,
            Lines = (src, off) => locate(src, off).Line,
            Clock = new CancellableExecutionClock(new DotNetClock(), signal),
            WallClock = new DotNetClock(),
            TimeZone = new DotNetTimeZone(),
            Output = outputSink,
            ErrorOutput = outputSink,
            Parameters = new Dictionary<string, string>(_parameters, StringComparer.Ordinal),
            Crypto = new DotNetCrypto(),
            SchedulerHost = new DotNetSchedulerHost()
        };
    }

    private static MaxLingoResult BuildExecutionResult(
        WebLingoExecutionResult execution,
        string captured,
        string mainName,
        Func<string?, int, WebLingoSourceLocation> locate,
        MaxLingoValue returnValue)
    {
        if (execution.Succeeded)
        {
            return new MaxLingoResult
            {
                Status = MaxLingoStatus.Ok,
                Output = captured,
                ReturnValue = returnValue
            };
        }
        var diag = execution.Error!;
        var loc = locate(diag.Source, diag.Span.Start);
        var file = diag.Source ?? mainName;
        var status = diag.Code switch
        {
            WebLingoDiagnosticCodes.BudgetExceeded => MaxLingoStatus.BudgetExceeded,
            WebLingoDiagnosticCodes.Cancelled => MaxLingoStatus.Cancelled,
            _ => MaxLingoStatus.RuntimeError
        };
        var errorLine = $"{file}({loc.Line},{loc.Column}): ERROR {diag.Code}: {diag.Message}";
        return new MaxLingoResult
        {
            Status = status,
            Output = captured,
            ErrorText = errorLine,
            Diagnostics = [new MaxLingoDiagnostic(diag.Code, diag.Message, loc.Line, loc.Column, file)]
        };
    }

    private static bool TryMarshalArgument(
        MaxLingoValue argument,
        RetainedSession targetSession,
        WebLingoHeap heap,
        out WebLingoValue value,
        out string error)
    {
        error = "";
        if (argument.IsJsonPayload)
        {
            if (WebLingoJsonParser.TryParse(argument.JsonValue, heap, out value, out var jsonErr)) return true;
            value = WebLingoValue.Null;
            error = jsonErr?.Message ?? "Invalid JSON argument.";
            return false;
        }
        switch (argument.Kind)
        {
            case MaxLingoValueKind.Null:
                value = WebLingoValue.Null;
                return true;
            case MaxLingoValueKind.Bool:
                value = WebLingoValue.FromBoolean(argument.BoolValue);
                return true;
            case MaxLingoValueKind.Int64:
                value = WebLingoValue.FromInt64(argument.Int64Value);
                return true;
            case MaxLingoValueKind.Double:
                value = WebLingoValue.FromBinary64(argument.DoubleValue);
                return true;
            case MaxLingoValueKind.String:
                if (heap.TryAllocateString(argument.StringValue, out value, out var strErr)) return true;
                value = WebLingoValue.Null;
                error = strErr?.Message ?? "Heap budget exceeded.";
                return false;
            case MaxLingoValueKind.Function:
                if (argument.FunctionValue is not null
                    && argument.FunctionValue.TryGetTarget(out var fnSession, out var rawFn)
                    && ReferenceEquals(fnSession, targetSession))
                {
                    value = rawFn;
                    return true;
                }
                value = WebLingoValue.Null;
                error = "Function argument is released or belongs to a different script execution.";
                return false;
            default:
                if (heap.TryAllocateString(argument.StringValue, out value, out var otherErr)) return true;
                value = WebLingoValue.Null;
                error = otherErr?.Message ?? "Heap budget exceeded.";
                return false;
        }
    }

    internal void RegisterLiveSession(RetainedSession session)
    {
        lock (_sessionsLock) _liveSessions.Add(session);
    }

    internal void UnregisterLiveSession(RetainedSession session)
    {
        lock (_sessionsLock) _liveSessions.Remove(session);
    }

    internal sealed class RetainedSession(
        MaxLingoEngine owner,
        WebLingoVmSession vmSession,
        WebLingoBuiltinRegistry builtins,
        EmbeddedNativeModuleResolver nativeResolver,
        string mainName,
        Func<string?, int, WebLingoSourceLocation> locate)
    {
        private readonly object _lock = new();
        private readonly object _invokeGate = new();
        private readonly List<int> _pendingReleaseSlots = [];
        private int _liveHandles;
        private int _activeCalls;
        private int _activeThreadId;
        private bool _initialRunFinished;
        private bool _disposed;
        private bool _vmDisposed;

        public MaxLingoEngine Owner => owner;
        public WebLingoVmSession VmSession => vmSession;
        public WebLingoBuiltinRegistry Builtins => builtins;
        public string MainName => mainName;
        public Func<string?, int, WebLingoSourceLocation> Locate => locate;

        public bool IsDisposed
        {
            get { lock (_lock) return _disposed; }
        }

        public bool IsCurrentThreadActive
        {
            get
            {
                lock (_lock)
                {
                    return !_disposed && _activeCalls > 0 && _activeThreadId == Environment.CurrentManagedThreadId;
                }
            }
        }

        public void BeginActiveCall()
        {
            lock (_lock)
            {
                _activeCalls++;
                _activeThreadId = Environment.CurrentManagedThreadId;
            }
        }

        public MaxLingoFunction RetainFunction(WebLingoValue value)
        {
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var slot = vmSession.Retain(value);
                _liveHandles++;
                return new MaxLingoFunction(this, slot, value);
            }
        }

        public void ReleaseHandle(int slot)
        {
            var disposeNow = false;
            lock (_lock)
            {
                if (_liveHandles > 0) _liveHandles--;
                if (_vmDisposed) return;
                if (_activeCalls > 0)
                {
                    _pendingReleaseSlots.Add(slot);
                }
                else
                {
                    vmSession.Release(slot);
                    if (_initialRunFinished && _liveHandles == 0)
                    {
                        _disposed = true;
                        _vmDisposed = true;
                        disposeNow = true;
                    }
                }
            }
            if (disposeNow) DisposeVmSession();
        }

        public void FinishInitialRun()
        {
            var disposeNow = false;
            var keepAlive = false;
            lock (_lock)
            {
                _initialRunFinished = true;
                _activeCalls--;
                if (_activeCalls == 0)
                {
                    _activeThreadId = 0;
                    DrainPendingReleasesLocked();
                }
                if (!_vmDisposed && _activeCalls == 0 && (_disposed || _liveHandles == 0))
                {
                    _disposed = true;
                    _vmDisposed = true;
                    disposeNow = true;
                }
                else if (!_disposed)
                {
                    keepAlive = true;
                }
            }
            if (keepAlive) owner.RegisterLiveSession(this);
            if (disposeNow) DisposeVmSession();
        }

        public bool TryEnterCall(out bool reentrant)
        {
            reentrant = false;
            lock (_lock)
            {
                if (_disposed) return false;
                if (_activeCalls > 0 && _activeThreadId == Environment.CurrentManagedThreadId)
                {
                    _activeCalls++;
                    reentrant = true;
                    return true;
                }
            }
            Monitor.Enter(_invokeGate);
            lock (_lock)
            {
                if (_disposed)
                {
                    Monitor.Exit(_invokeGate);
                    return false;
                }
                _activeCalls++;
                _activeThreadId = Environment.CurrentManagedThreadId;
                DrainPendingReleasesLocked();
                return true;
            }
        }

        public void ExitCall(bool reentrant)
        {
            var disposeNow = false;
            lock (_lock)
            {
                _activeCalls--;
                if (_activeCalls == 0)
                {
                    _activeThreadId = 0;
                    DrainPendingReleasesLocked();
                    if (!_vmDisposed && (_disposed || (_initialRunFinished && _liveHandles == 0)))
                    {
                        _disposed = true;
                        _vmDisposed = true;
                        disposeNow = true;
                    }
                }
            }
            if (!reentrant) Monitor.Exit(_invokeGate);
            if (disposeNow) DisposeVmSession();
        }

        public void ForceDispose()
        {
            var disposeNow = false;
            lock (_lock)
            {
                _disposed = true;
                if (!_vmDisposed && _activeCalls == 0)
                {
                    _vmDisposed = true;
                    disposeNow = true;
                }
            }
            if (disposeNow) DisposeVmSession();
        }

        private void DrainPendingReleasesLocked()
        {
            for (var i = 0; i < _pendingReleaseSlots.Count; i++)
            {
                vmSession.Release(_pendingReleaseSlots[i]);
            }
            _pendingReleaseSlots.Clear();
        }

        private void DisposeVmSession()
        {
            owner.UnregisterLiveSession(this);
            vmSession.Dispose();
            _ = nativeResolver;
        }
    }

    private (WebLingoBuiltinRegistry Builtins, WebLingoCompilerOptions Options, EmbeddedNativeModuleResolver NativeResolver) CreateHost()
    {
        var builtins = new WebLingoBuiltinRegistry();
        var nativeResolver = new EmbeddedNativeModuleResolver(builtins);
        var declarations = new List<WebLingoBuiltinDeclaration>();

        // Register std:system built-ins (delay) globally, matching weblingo.
        if (nativeResolver.TryResolve("embed", "std:system", out var systemModule, out _))
        {
            foreach (var fn in nativeResolver.FunctionsOf(systemModule))
            {
                if (!builtins.TryGetBuiltin(fn.Name, out _)) builtins.Register(fn);
                declarations.Add(new WebLingoBuiltinDeclaration(fn.Name, fn.Arity));
            }
        }

        // Register host-supplied callback functions globally.
        foreach (var hostFn in _hostFunctions)
        {
            builtins.Register(hostFn);
            declarations.Add(new WebLingoBuiltinDeclaration(hostFn.Name, hostFn.Arity));
        }

        var options = new WebLingoCompilerOptions(declarations)
        {
            Native = nativeResolver,
            Resolver = new VirtualModuleSourceResolver(_virtualModules)
        };
        return (builtins, options, nativeResolver);
    }

    private MaxLingoResult ToCompileResult(WebLingoCompilationResult result, string source, string fileName, bool includeBytecode)
    {
        var mainText = new WebLingoSourceText(source, fileName);
        var diagnostics = new List<MaxLingoDiagnostic>(result.Diagnostics.Count);
        var lines = new StringBuilder();
        foreach (var d in result.Diagnostics)
        {
            var file = d.Source ?? fileName;
            var loc = (d.Source is null || d.Source == fileName)
                ? mainText.GetLocation(d.Span.Start)
                : _virtualModules.TryGetValue(file, out var modSrc)
                    ? new WebLingoSourceText(modSrc, file).GetLocation(d.Span.Start)
                    : new WebLingoSourceLocation(d.Span.Start, 1, 1);
            diagnostics.Add(new MaxLingoDiagnostic(d.Code, d.Message, loc.Line, loc.Column, file));
            if (d.Severity == WebLingoDiagnosticSeverity.Error)
            {
                if (lines.Length > 0) lines.Append('\n');
                lines.Append($"{file}({loc.Line},{loc.Column}): ERROR {d.Code}: {d.Message}");
            }
        }

        if (result.Module is null)
        {
            return new MaxLingoResult
            {
                Status = MaxLingoStatus.CompileError,
                ErrorText = lines.ToString(),
                Diagnostics = diagnostics
            };
        }

        byte[] bytes = [];
        if (includeBytecode)
        {
            bytes = WebLingoBytecodeFile.Write(result.Module, name =>
            {
                if (name is null || name == fileName) return mainText;
                return _virtualModules.TryGetValue(name, out var modSrc) ? new WebLingoSourceText(modSrc, name) : null;
            });
        }
        return new MaxLingoResult
        {
            Status = MaxLingoStatus.Ok,
            Diagnostics = diagnostics,
            Bytecode = bytes
        };
    }

    private static T RunOnCompilerStack<T>(Func<T> action)
    {
        T? value = default;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { value = action(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        }, WebLingoParser.CompilerStackSize) { Name = "MaxLingo embed", IsBackground = true };
        thread.Start();
        thread.Join();
        failure?.Throw();
        return value!;
    }

    private static bool IsValidIdentifier(string name)
    {
        if (string.IsNullOrEmpty(name) || char.IsAsciiDigit(name[0])) return false;
        foreach (var ch in name)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '_') return false;
        }
        return true;
    }

    private sealed class RegisteredHostFunction(string name, int arity, MaxLingoHostFunction callback) : IWebLingoBuiltinFunction
    {
        public string Name => name;
        public int Arity => arity;

        public bool TryInvoke(ReadOnlySpan<WebLingoValue> arguments, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
        {
            var context = new MaxLingoCallContext(arguments, heap, t_activeSession);
            var ok = callback(context);
            if (!ok)
            {
                if (!context.TryFinish(out result, out error)) return false;
                result = WebLingoValue.Null;
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, $"Host function '{name}' failed.");
                return false;
            }
            return context.TryFinish(out result, out error);
        }
    }

    private sealed class CallbackTextOutput(StringBuilder buffer, Action<string>? callback) : IWebLingoTextOutput
    {
        public void Write(string text)
        {
            buffer.Append(text);
            callback?.Invoke(text);
        }
    }

    private sealed class CancellableExecutionClock(DotNetClock clock, WebLingoCancellationSignal signal) : IWebLingoExecutionClock
    {
        private readonly long _startTicks = clock.GetMonotonicTicks();
        private readonly double _ticksToMs = 1000.0 / clock.MonotonicFrequency;

        public long Milliseconds => (long)((clock.GetMonotonicTicks() - _startTicks) * _ticksToMs);

        public void WaitUntil(long milliseconds)
        {
            while (!signal.IsCancellationRequested)
            {
                var remaining = milliseconds - Milliseconds;
                if (remaining <= 0) return;
                Thread.Sleep((int)Math.Min(remaining, 15));
            }
        }
    }

    private sealed class VirtualModuleSourceResolver(IReadOnlyDictionary<string, string> modules) : IWebLingoSourceResolver
    {
        public bool TryResolve(string importer, string path, out string name, out string source, out string? error)
        {
            if (modules.TryGetValue(path, out var text))
            {
                name = path;
                source = text;
                error = null;
                return true;
            }
            name = "";
            source = "";
            error = $"module '{path}' is not registered in this embedded host";
            return false;
        }
    }

    /// <summary>
    /// NativeAOT-safe static registry for sandboxed standard modules (zero reflection, zero external assembly loading).
    /// </summary>
    internal sealed class EmbeddedNativeModuleResolver(WebLingoBuiltinRegistry builtins) : IWebLingoNativeResolver
    {
        private static readonly Dictionary<string, Func<IWebLingoNativeModule>> Factories = new(StringComparer.Ordinal)
        {
            ["std:system"] = static () => new WebLingoSystemModule(),
            ["std:console"] = static () => new WebLingoConsoleModule(),
            ["std:math"] = static () => new WebLingoMathModule(),
            ["std:path"] = static () => new WebLingoPathModule(),
            ["std:csv"] = static () => new WebLingoCsvModule(),
            ["std:random"] = static () => new WebLingoRandomModule(),
            ["std:url"] = static () => new WebLingoUrlModule(),
            ["std:compression"] = static () => new WebLingoCompressionModule(),
            ["std:crypto"] = static () => new WebLingoCryptoModule(),
            ["std:tasks"] = static () => new WebLingoTasksModule()
        };

        private readonly Dictionary<string, WebLingoNativeModuleInfo> _loaded = new(StringComparer.Ordinal);

        public bool Names(string path) => Factories.ContainsKey(path);

        public IReadOnlyList<WebLingoNativeModuleInfo> StandardModules()
        {
            var list = new List<WebLingoNativeModuleInfo>();
            foreach (var name in Factories.Keys)
            {
                if (name != "std:system" && TryResolve(name, name, out var mod, out _)) list.Add(mod);
            }
            return list;
        }

        public IReadOnlyList<IWebLingoBuiltinFunction> FunctionsOf(WebLingoNativeModuleInfo module)
        {
            var list = new List<IWebLingoBuiltinFunction>(module.Exports.Count);
            foreach (var export in module.Exports)
            {
                if (builtins.TryGetBuiltin(export.Builtin, out var fn))
                {
                    list.Add(fn is IWebLingoTextBuiltin ? new RenamedText(export.Name, fn) : new Renamed(export.Name, fn));
                }
            }
            return list;
        }

        public bool TryResolve(string importer, string path, [NotNullWhen(true)] out WebLingoNativeModuleInfo? module, out string? error)
        {
            if (_loaded.TryGetValue(path, out module))
            {
                error = null;
                return true;
            }
            if (!Factories.TryGetValue(path, out var create))
            {
                module = null;
                error = $"module '{path}' is not available in the embedded host";
                return false;
            }
            var registry = new StaticRegistry(path);
            create().Register(registry);
            if (registry.Error is { } wrong)
            {
                module = null;
                error = wrong;
                return false;
            }
            foreach (var maker in registry.Makers)
            {
                if (!builtins.TryGetBuiltin(maker.Name, out _)) builtins.Register(maker);
            }
            var exports = new List<WebLingoNativeExport>(registry.Functions.Count);
            foreach (var fn in registry.Functions)
            {
                if (!builtins.TryGetBuiltin(fn.Name, out _)) builtins.Register(fn);
                exports.Add(new WebLingoNativeExport(fn.Export, fn.Name, fn.Arity)
                {
                    Optional = fn.Optional,
                    Rest = fn.Rest
                });
            }
            var classes = new List<WebLingoNativeClassInfo>(registry.Classes.Count);
            foreach (var nativeClass in registry.Classes)
            {
                var members = nativeClass.Builtins(path + "." + nativeClass.Name);
                foreach (var member in members)
                {
                    if (!builtins.TryGetBuiltin(member.Name, out _)) builtins.Register(member);
                }
                var next = 0;
                var ctor = Export("constructor", members[next++]);
                var methods = new List<WebLingoNativeExport>();
                var statics = new List<WebLingoNativeExport>();
                var props = new List<WebLingoNativePropertyInfo>();
                var staticProps = new List<WebLingoNativePropertyInfo>();
                foreach (var m in nativeClass.Methods) methods.Add(Export(m.Name, members[next++]) with { Optional = m.Optional });
                foreach (var m in nativeClass.StaticMethods)
                {
                    statics.Add(Export(m.Name, members[next++]) with
                    {
                        Optional = m.Optional,
                        Factory = m.Factory,
                        FactoryMethod = m.FactoryMethod,
                        FactoryAsync = m.FactoryAsync,
                        FactoryToConstructor = m.FactoryToConstructor
                    });
                }
                foreach (var p in nativeClass.Properties)
                {
                    var getter = Export(p.Name, members[next++]);
                    props.Add(new WebLingoNativePropertyInfo(p.Name, getter, p.Setter is null ? null : Export(p.Name, members[next++])));
                }
                foreach (var p in nativeClass.StaticProperties)
                {
                    var getter = Export(p.Name, members[next++]);
                    staticProps.Add(new WebLingoNativePropertyInfo(p.Name, getter, p.Setter is null ? null : Export(p.Name, members[next++])));
                }
                WebLingoNativeExport? idxGet = null, idxSet = null, idxOpt = null;
                if (nativeClass.Indexer is { } indexer)
                {
                    idxGet = Export("[]", members[next++]);
                    if (indexer.Setter is not null) idxSet = Export("[]=", members[next++]);
                    idxOpt = Export("?[]", members[next++]);
                }
                var written = new List<WebLingoMethodSyntax>();
                var taken = new HashSet<string>(StringComparer.Ordinal);
                foreach (var m in methods) taken.Add(m.Name);
                foreach (var p in props) taken.Add(p.Name);
                foreach (var src in nativeClass.WebLingoMethods)
                {
                    if (!WebLingoNativeClassInfo.TryParseMethods(src, taken, out var parsed, out var wrongMethods))
                    {
                        module = null;
                        error = $"its class '{nativeClass.Name}': {wrongMethods}";
                        return false;
                    }
                    written.AddRange(parsed);
                }
                classes.Add(new WebLingoNativeClassInfo(nativeClass.Name, ctor, methods, statics)
                {
                    Registration = nativeClass.MadeByModule ? Export("class", members[^1]) : null,
                    WebLingoMethods = written,
                    Properties = props,
                    StaticProperties = staticProps,
                    IndexGetter = idxGet,
                    IndexSetter = idxSet,
                    IndexOptional = idxOpt
                });
            }
            module = new WebLingoNativeModuleInfo(path, exports)
            {
                Classes = classes,
                Constants = registry.Constants,
                MakesErrors = registry.MakingErrors
            };
            _loaded[path] = module;
            error = null;
            return true;
        }

        private static WebLingoNativeExport Export(string name, IWebLingoBuiltinFunction builtin) =>
            new(name, builtin.Name, builtin.Arity);

        private class Renamed(string name, IWebLingoBuiltinFunction inner) : IWebLingoBuiltinFunction
        {
            public string Name => name;
            public int Arity => inner.Arity;
            public bool TryInvoke(ReadOnlySpan<WebLingoValue> arguments, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
                inner.TryInvoke(arguments, heap, out result, out error);
        }

        private sealed class RenamedText(string name, IWebLingoBuiltinFunction inner) : Renamed(name, inner), IWebLingoTextBuiltin;

        private sealed class StaticRegistry(string module) : IWebLingoNativeRegistry
        {
            public List<NativeFunction> Functions { get; } = [];
            public List<WebLingoNativeClass> Classes { get; } = [];
            public List<WebLingoNativeConstant> Constants { get; } = [];
            public List<NativeFunction> Makers { get; } = [];
            public bool MakingErrors { get; private set; }
            private string? _error;

            public string? Error
            {
                get
                {
                    if (_error is not null) return _error;
                    foreach (var c in Classes)
                    {
                        if (c.Error is { } wrong) return $"it registers {wrong}";
                    }
                    return null;
                }
            }

            public void MakesErrors() => MakingErrors = true;

            public WebLingoNativeClass Class(string name)
            {
                var made = new WebLingoNativeClass(name);
                if (_error is null) Classes.Add(made);
                return made;
            }

            public void Constant(string name, WebLingoValue value)
            {
                if (_error is not null) return;
                object? given = value.Kind switch
                {
                    WebLingoValueKind.Null => null,
                    WebLingoValueKind.Boolean => value.AsBoolean,
                    WebLingoValueKind.Int64 => value.AsInt64,
                    WebLingoValueKind.Binary64 => value.AsBinary64,
                    _ => this
                };
                if (given == this) _error = $"unsupported constant '{name}'";
                else Constants.Add(new WebLingoNativeConstant(name, given));
            }

            public void Value(string name, WebLingoNativeFunction make)
            {
                if (_error is not null) return;
                var maker = new NativeFunction(module + ".value:" + name, name, 0, make);
                Makers.Add(maker);
                Constants.Add(new WebLingoNativeConstant(name, null) { Maker = new WebLingoNativeExport(name, maker.Name, 0) });
            }

            public void Function(string name, int arity, WebLingoNativeFunction function) => Add(name, arity, 0, function, false, false);
            public void Function(string name, int arity, int optional, WebLingoNativeFunction function) => Add(name, arity, optional, function, false, false);
            public void TextFunction(string name, int arity, WebLingoNativeFunction function) => Add(name, arity, 0, function, true, false);
            public void RestFunction(string name, int arity, WebLingoNativeFunction function) => Add(name, arity, 0, function, false, true);

            private void Add(string name, int arity, int optional, WebLingoNativeFunction function, bool writesText, bool rest)
            {
                if (_error is not null) return;
                if (writesText) Functions.Add(new NativeTextFunction(module + "." + name, name, arity, function));
                else Functions.Add(new NativeFunction(module + "." + name, name, arity, function) { Optional = optional, Rest = rest });
            }
        }

        private sealed class NativeTextFunction(string name, string export, int arity, WebLingoNativeFunction function)
            : NativeFunction(name, export, arity, function), IWebLingoTextBuiltin;

        private class NativeFunction(string name, string export, int arity, WebLingoNativeFunction function) : IWebLingoBuiltinFunction
        {
            public string Name => name;
            public string Export => export;
            public int Arity => arity;
            public int Optional { get; init; }
            public bool Rest { get; init; }

            public bool TryInvoke(ReadOnlySpan<WebLingoValue> arguments, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
                this is not IWebLingoTextBuiltin && heap.TryUnwrapHeld(arguments, 0, out var unwrapped)
                    ? function(unwrapped, heap, out result, out error)
                    : function(arguments, heap, out result, out error);
        }
    }
}
