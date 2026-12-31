using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace WebLingo.Embed;

/// <summary>
/// Unmanaged C ABI v2 exports for <c>maxlingo.dll</c> (see <c>Documents/maxlingo-embedding-abi.md</c> and
/// <c>Bindings/C/maxlingo.h</c>). Uses <c>cdecl</c> on all platforms and UTF-8 strings owned by their handle.
/// </summary>
public static unsafe class MaxLingoExports
{
    private static readonly object s_staticLock = new();
    private static byte* s_versionUtf8;
    private static byte* s_emptyUtf8;

    private static byte* GetEmptyUtf8()
    {
        if (s_emptyUtf8 == null)
        {
            lock (s_staticLock)
            {
                if (s_emptyUtf8 == null) s_emptyUtf8 = AllocateStaticUtf8("");
            }
        }
        return s_emptyUtf8;
    }

    private static byte* GetVersionUtf8()
    {
        if (s_versionUtf8 == null)
        {
            lock (s_staticLock)
            {
                if (s_versionUtf8 == null) s_versionUtf8 = AllocateStaticUtf8(MaxLingoEngine.VersionString);
            }
        }
        return s_versionUtf8;
    }

    private sealed class NativeResultHolder(MaxLingoResult result) : IDisposable
    {
        private readonly List<nint> _allocations = [];
        private byte* _output;
        private int _outputLen = -1;
        private byte* _errorText;
        private int _errorTextLen = -1;
        private byte* _bytecode;
        private int _bytecodeLen = -1;
        private byte* _returnString;
        private int _returnStringLen = -1;
        private byte* _returnJson;
        private int _returnJsonLen = -1;
        private byte*[]? _diagCodes;
        private byte*[]? _diagMessages;

        public MaxLingoResult Result => result;

        public byte* GetOutput(int* outLen) => GetCachedUtf8(result.Output, ref _output, ref _outputLen, outLen);
        public byte* GetErrorText(int* outLen) => GetCachedUtf8(result.ErrorText, ref _errorText, ref _errorTextLen, outLen);
        public byte* GetReturnString(int* outLen) => GetCachedUtf8(result.ReturnValue.StringValue, ref _returnString, ref _returnStringLen, outLen);
        public byte* GetReturnJson(int* outLen) => GetCachedUtf8(result.ReturnValue.JsonValue, ref _returnJson, ref _returnJsonLen, outLen);

        public byte* GetBytecode(int* outLen)
        {
            if (_bytecodeLen < 0)
            {
                var bytes = result.Bytecode;
                _bytecodeLen = bytes.Length;
                if (bytes.Length == 0)
                {
                    _bytecode = null;
                }
                else
                {
                    var mem = (byte*)Marshal.AllocHGlobal(bytes.Length);
                    Marshal.Copy(bytes, 0, (nint)mem, bytes.Length);
                    _allocations.Add((nint)mem);
                    _bytecode = mem;
                }
            }
            if (outLen != null) *outLen = _bytecodeLen;
            return _bytecode;
        }

        public byte* GetDiagnosticCode(int index)
        {
            if ((uint)index >= (uint)result.Diagnostics.Count) return GetEmptyUtf8();
            _diagCodes ??= new byte*[result.Diagnostics.Count];
            if (_diagCodes[index] == null) _diagCodes[index] = AllocOwnedUtf8(result.Diagnostics[index].Code, out _);
            return _diagCodes[index];
        }

        public byte* GetDiagnosticMessage(int index)
        {
            if ((uint)index >= (uint)result.Diagnostics.Count) return GetEmptyUtf8();
            _diagMessages ??= new byte*[result.Diagnostics.Count];
            if (_diagMessages[index] == null) _diagMessages[index] = AllocOwnedUtf8(result.Diagnostics[index].Message, out _);
            return _diagMessages[index];
        }

        private byte* GetCachedUtf8(string value, ref byte* cached, ref int cachedLen, int* outLen)
        {
            if (cachedLen < 0) cached = AllocOwnedUtf8(value, out cachedLen);
            if (outLen != null) *outLen = cachedLen;
            return cached;
        }

        private byte* AllocOwnedUtf8(string value, out int byteLen)
        {
            var ptr = AllocateUtf8(value, out byteLen);
            _allocations.Add((nint)ptr);
            return ptr;
        }

        public void Dispose()
        {
            foreach (var ptr in _allocations) Marshal.FreeHGlobal(ptr);
            _allocations.Clear();
        }
    }

    private sealed class NativeCallHolder(MaxLingoCallContext call) : IDisposable
    {
        private readonly List<nint> _allocations = [];
        public MaxLingoCallContext Call => call;

        public byte* AllocOwnedUtf8(string value, out int byteLen)
        {
            var ptr = AllocateUtf8(value, out byteLen);
            _allocations.Add((nint)ptr);
            return ptr;
        }

        public void Dispose()
        {
            foreach (var ptr in _allocations) Marshal.FreeHGlobal(ptr);
            _allocations.Clear();
        }
    }

    private sealed class NativeArgsHolder
    {
        private readonly List<MaxLingoValue> _values = [];
        public void Clear() => _values.Clear();
        public void Add(MaxLingoValue value) => _values.Add(value);
        public MaxLingoValue[] ToArray() => _values.Count == 0 ? [] : _values.ToArray();
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_abi_version", CallConvs = [typeof(CallConvCdecl)])]
    public static int AbiVersion() => MaxLingoEngine.AbiVersion;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_version", CallConvs = [typeof(CallConvCdecl)])]
    public static byte* Version() => GetVersionUtf8();

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_create", CallConvs = [typeof(CallConvCdecl)])]
    public static nint EngineCreate()
    {
        try { return GCHandle.ToIntPtr(GCHandle.Alloc(new MaxLingoEngine())); }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_destroy", CallConvs = [typeof(CallConvCdecl)])]
    public static void EngineDestroy(nint engineHandle)
    {
        if (engineHandle == 0) return;
        try
        {
            var handle = GCHandle.FromIntPtr(engineHandle);
            if (handle.Target is MaxLingoEngine engine) engine.Dispose();
            handle.Free();
        }
        catch { }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_set_max_instructions", CallConvs = [typeof(CallConvCdecl)])]
    public static void EngineSetMaxInstructions(nint engineHandle, long maxInstructions)
    {
        if (TryGetEngine(engineHandle, out var engine)) engine.MaxInstructions = maxInstructions;
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_set_max_call_depth", CallConvs = [typeof(CallConvCdecl)])]
    public static void EngineSetMaxCallDepth(nint engineHandle, int maxDepth)
    {
        if (TryGetEngine(engineHandle, out var engine)) engine.MaxCallDepth = maxDepth;
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_set_max_heap_units", CallConvs = [typeof(CallConvCdecl)])]
    public static void EngineSetMaxHeapUnits(nint engineHandle, long maxHeapUnits)
    {
        if (TryGetEngine(engineHandle, out var engine)) engine.MaxHeapUnits = maxHeapUnits;
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_set_timeout_ms", CallConvs = [typeof(CallConvCdecl)])]
    public static void EngineSetTimeoutMs(nint engineHandle, int timeoutMs)
    {
        if (TryGetEngine(engineHandle, out var engine)) engine.TimeoutMilliseconds = timeoutMs;
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_cancel", CallConvs = [typeof(CallConvCdecl)])]
    public static void EngineCancel(nint engineHandle)
    {
        if (TryGetEngine(engineHandle, out var engine)) engine.Cancel();
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_set_output_callback", CallConvs = [typeof(CallConvCdecl)])]
    public static void EngineSetOutputCallback(
        nint engineHandle,
        delegate* unmanaged[Cdecl]<byte*, int, nint, void> callback,
        nint userData)
    {
        if (!TryGetEngine(engineHandle, out var engine)) return;
        if (callback == null)
        {
            engine.OutputCallback = null;
            return;
        }
        engine.OutputCallback = text =>
        {
            var ptr = AllocateUtf8(text, out var len);
            try { callback(ptr, len, userData); }
            finally { Marshal.FreeHGlobal((nint)ptr); }
        };
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_set_param", CallConvs = [typeof(CallConvCdecl)])]
    public static int EngineSetParam(nint engineHandle, byte* nameUtf8, byte* valueUtf8, int valueLen)
    {
        if (!TryGetEngine(engineHandle, out var engine) || nameUtf8 == null) return 0;
        try
        {
            var name = ReadUtf8(nameUtf8, -1);
            var value = valueUtf8 == null ? "" : ReadUtf8(valueUtf8, valueLen);
            engine.SetParam(name, value);
            return 1;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_clear_params", CallConvs = [typeof(CallConvCdecl)])]
    public static void EngineClearParams(nint engineHandle)
    {
        if (TryGetEngine(engineHandle, out var engine)) engine.ClearParams();
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_register_module", CallConvs = [typeof(CallConvCdecl)])]
    public static int EngineRegisterModule(nint engineHandle, byte* moduleNameUtf8, byte* sourceUtf8, int sourceLen)
    {
        if (!TryGetEngine(engineHandle, out var engine) || moduleNameUtf8 == null || sourceUtf8 == null) return 0;
        try
        {
            var name = ReadUtf8(moduleNameUtf8, -1);
            var source = ReadUtf8(sourceUtf8, sourceLen);
            return engine.RegisterModule(name, source) ? 1 : 0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_register_function", CallConvs = [typeof(CallConvCdecl)])]
    public static int EngineRegisterFunction(
        nint engineHandle,
        byte* nameUtf8,
        int arity,
        delegate* unmanaged[Cdecl]<nint, nint, int> fn,
        nint userData)
    {
        if (!TryGetEngine(engineHandle, out var engine) || nameUtf8 == null || fn == null || arity < 0) return 0;
        try
        {
            var name = ReadUtf8(nameUtf8, -1);
            return engine.RegisterFunction(name, arity, call =>
            {
                using var holder = new NativeCallHolder(call);
                var handle = GCHandle.Alloc(holder);
                try
                {
                    var rc = fn(GCHandle.ToIntPtr(handle), userData);
                    return rc == 0;
                }
                finally
                {
                    handle.Free();
                }
            }) ? 1 : 0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_check", CallConvs = [typeof(CallConvCdecl)])]
    public static nint Check(nint engineHandle, byte* sourceUtf8, int sourceLen, byte* fileNameUtf8)
    {
        if (!TryGetEngine(engineHandle, out var engine) || sourceUtf8 == null)
            return WrapResult(MaxLingoResult.Invalid("Invalid engine handle or null source."));
        try
        {
            var source = ReadUtf8(sourceUtf8, sourceLen);
            var fileName = fileNameUtf8 == null ? "script.maxl" : ReadUtf8(fileNameUtf8, -1);
            return WrapResult(engine.Check(source, fileName));
        }
        catch (Exception ex) { return WrapResult(MaxLingoResult.Invalid(ex.Message)); }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_compile", CallConvs = [typeof(CallConvCdecl)])]
    public static nint Compile(nint engineHandle, byte* sourceUtf8, int sourceLen, byte* fileNameUtf8)
    {
        if (!TryGetEngine(engineHandle, out var engine) || sourceUtf8 == null)
            return WrapResult(MaxLingoResult.Invalid("Invalid engine handle or null source."));
        try
        {
            var source = ReadUtf8(sourceUtf8, sourceLen);
            var fileName = fileNameUtf8 == null ? "script.maxl" : ReadUtf8(fileNameUtf8, -1);
            return WrapResult(engine.Compile(source, fileName));
        }
        catch (Exception ex) { return WrapResult(MaxLingoResult.Invalid(ex.Message)); }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_run", CallConvs = [typeof(CallConvCdecl)])]
    public static nint Run(nint engineHandle, byte* sourceUtf8, int sourceLen, byte* fileNameUtf8)
    {
        if (!TryGetEngine(engineHandle, out var engine) || sourceUtf8 == null)
            return WrapResult(MaxLingoResult.Invalid("Invalid engine handle or null source."));
        try
        {
            var source = ReadUtf8(sourceUtf8, sourceLen);
            var fileName = fileNameUtf8 == null ? "script.maxl" : ReadUtf8(fileNameUtf8, -1);
            return WrapResult(engine.Run(source, fileName));
        }
        catch (Exception ex) { return WrapResult(MaxLingoResult.Invalid(ex.Message)); }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_run_bytecode", CallConvs = [typeof(CallConvCdecl)])]
    public static nint RunBytecode(nint engineHandle, byte* bytes, int byteLen)
    {
        if (!TryGetEngine(engineHandle, out var engine) || bytes == null || byteLen <= 0)
            return WrapResult(MaxLingoResult.Invalid("Invalid engine handle or bytecode buffer."));
        try
        {
            var copy = new byte[byteLen];
            new ReadOnlySpan<byte>(bytes, byteLen).CopyTo(copy);
            return WrapResult(engine.RunBytecode(copy));
        }
        catch (Exception ex) { return WrapResult(MaxLingoResult.Invalid(ex.Message)); }
    }

    // --- Retained functions and call argument builder ---

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_function_release", CallConvs = [typeof(CallConvCdecl)])]
    public static void FunctionRelease(nint fnHandle)
    {
        if (fnHandle == 0) return;
        try
        {
            var handle = GCHandle.FromIntPtr(fnHandle);
            if (handle.Target is MaxLingoFunction fn) fn.Dispose();
            handle.Free();
        }
        catch { }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_function_is_released", CallConvs = [typeof(CallConvCdecl)])]
    public static int FunctionIsReleased(nint fnHandle) =>
        TryGetFunction(fnHandle, out var fn) && !fn.IsReleased ? 0 : 1;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_function_equals", CallConvs = [typeof(CallConvCdecl)])]
    public static int FunctionEquals(nint aHandle, nint bHandle) =>
        TryGetFunction(aHandle, out var a) && TryGetFunction(bHandle, out var b) && a.Equals(b) ? 1 : 0;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_args_create", CallConvs = [typeof(CallConvCdecl)])]
    public static nint ArgsCreate()
    {
        try { return GCHandle.ToIntPtr(GCHandle.Alloc(new NativeArgsHolder())); }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_args_destroy", CallConvs = [typeof(CallConvCdecl)])]
    public static void ArgsDestroy(nint argsHandle)
    {
        if (argsHandle == 0) return;
        try { GCHandle.FromIntPtr(argsHandle).Free(); }
        catch { }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_args_clear", CallConvs = [typeof(CallConvCdecl)])]
    public static void ArgsClear(nint argsHandle)
    {
        if (TryGetArgs(argsHandle, out var holder)) holder.Clear();
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_args_push_null", CallConvs = [typeof(CallConvCdecl)])]
    public static void ArgsPushNull(nint argsHandle)
    {
        if (TryGetArgs(argsHandle, out var holder)) holder.Add(MaxLingoValue.Null);
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_args_push_bool", CallConvs = [typeof(CallConvCdecl)])]
    public static void ArgsPushBool(nint argsHandle, int value)
    {
        if (TryGetArgs(argsHandle, out var holder)) holder.Add(MaxLingoValue.FromBool(value != 0));
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_args_push_int64", CallConvs = [typeof(CallConvCdecl)])]
    public static void ArgsPushInt64(nint argsHandle, long value)
    {
        if (TryGetArgs(argsHandle, out var holder)) holder.Add(MaxLingoValue.FromInt64(value));
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_args_push_double", CallConvs = [typeof(CallConvCdecl)])]
    public static void ArgsPushDouble(nint argsHandle, double value)
    {
        if (TryGetArgs(argsHandle, out var holder)) holder.Add(MaxLingoValue.FromDouble(value));
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_args_push_string", CallConvs = [typeof(CallConvCdecl)])]
    public static int ArgsPushString(nint argsHandle, byte* utf8, int byteLen)
    {
        if (!TryGetArgs(argsHandle, out var holder)) return 0;
        try
        {
            var text = utf8 == null ? "" : ReadUtf8(utf8, byteLen);
            holder.Add(MaxLingoValue.FromString(text));
            return 1;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_args_push_json", CallConvs = [typeof(CallConvCdecl)])]
    public static int ArgsPushJson(nint argsHandle, byte* jsonUtf8, int byteLen)
    {
        if (!TryGetArgs(argsHandle, out var holder) || jsonUtf8 == null) return 0;
        try
        {
            var json = ReadUtf8(jsonUtf8, byteLen);
            holder.Add(MaxLingoValue.FromJson(json));
            return 1;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_args_push_function", CallConvs = [typeof(CallConvCdecl)])]
    public static int ArgsPushFunction(nint argsHandle, nint fnHandle)
    {
        if (!TryGetArgs(argsHandle, out var holder) || !TryGetFunction(fnHandle, out var fn)) return 0;
        try
        {
            holder.Add(MaxLingoValue.FromFunction(fn));
            return 1;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_engine_call", CallConvs = [typeof(CallConvCdecl)])]
    public static nint EngineCall(nint engineHandle, nint fnHandle, byte* nameUtf8, nint argsHandle)
    {
        if (!TryGetEngine(engineHandle, out var engine))
            return WrapResult(MaxLingoResult.Invalid("Invalid engine handle."));
        if (!TryGetFunction(fnHandle, out var fn))
            return WrapResult(MaxLingoResult.Invalid("Invalid function handle."));
        try
        {
            var name = nameUtf8 == null ? "<callback>" : ReadUtf8(nameUtf8, -1);
            MaxLingoValue[] args;
            if (argsHandle == 0)
            {
                args = [];
            }
            else if (TryGetArgs(argsHandle, out var argsHolder))
            {
                args = argsHolder.ToArray();
            }
            else
            {
                return WrapResult(MaxLingoResult.Invalid("Invalid arguments handle."));
            }
            return WrapResult(engine.Call(fn, name, args));
        }
        catch (Exception ex) { return WrapResult(MaxLingoResult.Invalid(ex.Message)); }
    }

    // --- Result inspection ---

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_destroy", CallConvs = [typeof(CallConvCdecl)])]
    public static void ResultDestroy(nint resultHandle)
    {
        if (resultHandle == 0) return;
        try
        {
            var handle = GCHandle.FromIntPtr(resultHandle);
            (handle.Target as NativeResultHolder)?.Dispose();
            handle.Free();
        }
        catch { }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_ok", CallConvs = [typeof(CallConvCdecl)])]
    public static int ResultOk(nint resultHandle) =>
        TryGetResult(resultHandle, out var holder) && holder.Result.Ok ? 1 : 0;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_status", CallConvs = [typeof(CallConvCdecl)])]
    public static int ResultStatus(nint resultHandle) =>
        TryGetResult(resultHandle, out var holder) ? (int)holder.Result.Status : (int)MaxLingoStatus.InvalidArgument;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_output", CallConvs = [typeof(CallConvCdecl)])]
    public static byte* ResultOutput(nint resultHandle, int* outLen)
    {
        if (TryGetResult(resultHandle, out var holder)) return holder.GetOutput(outLen);
        if (outLen != null) *outLen = 0;
        return GetEmptyUtf8();
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_error_text", CallConvs = [typeof(CallConvCdecl)])]
    public static byte* ResultErrorText(nint resultHandle, int* outLen)
    {
        if (TryGetResult(resultHandle, out var holder)) return holder.GetErrorText(outLen);
        if (outLen != null) *outLen = 0;
        return GetEmptyUtf8();
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_bytecode", CallConvs = [typeof(CallConvCdecl)])]
    public static byte* ResultBytecode(nint resultHandle, int* outLen)
    {
        if (TryGetResult(resultHandle, out var holder)) return holder.GetBytecode(outLen);
        if (outLen != null) *outLen = 0;
        return null;
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_diagnostic_count", CallConvs = [typeof(CallConvCdecl)])]
    public static int ResultDiagnosticCount(nint resultHandle) =>
        TryGetResult(resultHandle, out var holder) ? holder.Result.Diagnostics.Count : 0;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_diagnostic_code", CallConvs = [typeof(CallConvCdecl)])]
    public static byte* ResultDiagnosticCode(nint resultHandle, int index) =>
        TryGetResult(resultHandle, out var holder) ? holder.GetDiagnosticCode(index) : GetEmptyUtf8();

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_diagnostic_message", CallConvs = [typeof(CallConvCdecl)])]
    public static byte* ResultDiagnosticMessage(nint resultHandle, int index) =>
        TryGetResult(resultHandle, out var holder) ? holder.GetDiagnosticMessage(index) : GetEmptyUtf8();

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_diagnostic_line", CallConvs = [typeof(CallConvCdecl)])]
    public static int ResultDiagnosticLine(nint resultHandle, int index) =>
        TryGetResult(resultHandle, out var holder) && (uint)index < (uint)holder.Result.Diagnostics.Count
            ? holder.Result.Diagnostics[index].Line
            : 0;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_diagnostic_column", CallConvs = [typeof(CallConvCdecl)])]
    public static int ResultDiagnosticColumn(nint resultHandle, int index) =>
        TryGetResult(resultHandle, out var holder) && (uint)index < (uint)holder.Result.Diagnostics.Count
            ? holder.Result.Diagnostics[index].Column
            : 0;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_return_kind", CallConvs = [typeof(CallConvCdecl)])]
    public static int ResultReturnKind(nint resultHandle) =>
        TryGetResult(resultHandle, out var holder) ? (int)holder.Result.ReturnValue.Kind : (int)MaxLingoValueKind.Null;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_return_bool", CallConvs = [typeof(CallConvCdecl)])]
    public static int ResultReturnBool(nint resultHandle) =>
        TryGetResult(resultHandle, out var holder) && holder.Result.ReturnValue.BoolValue ? 1 : 0;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_return_int64", CallConvs = [typeof(CallConvCdecl)])]
    public static long ResultReturnInt64(nint resultHandle) =>
        TryGetResult(resultHandle, out var holder) ? holder.Result.ReturnValue.Int64Value : 0;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_return_double", CallConvs = [typeof(CallConvCdecl)])]
    public static double ResultReturnDouble(nint resultHandle) =>
        TryGetResult(resultHandle, out var holder) ? holder.Result.ReturnValue.DoubleValue : 0.0;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_return_string", CallConvs = [typeof(CallConvCdecl)])]
    public static byte* ResultReturnString(nint resultHandle, int* outLen)
    {
        if (TryGetResult(resultHandle, out var holder)) return holder.GetReturnString(outLen);
        if (outLen != null) *outLen = 0;
        return GetEmptyUtf8();
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_result_return_json", CallConvs = [typeof(CallConvCdecl)])]
    public static byte* ResultReturnJson(nint resultHandle, int* outLen)
    {
        if (TryGetResult(resultHandle, out var holder)) return holder.GetReturnJson(outLen);
        if (outLen != null) *outLen = 0;
        return GetEmptyUtf8();
    }

    // --- Host callback inspection & returns ---

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_arg_count", CallConvs = [typeof(CallConvCdecl)])]
    public static int CallArgCount(nint callHandle) =>
        TryGetCall(callHandle, out var holder) ? holder.Call.ArgCount : 0;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_arg_kind", CallConvs = [typeof(CallConvCdecl)])]
    public static int CallArgKind(nint callHandle, int index) =>
        TryGetCall(callHandle, out var holder) ? (int)holder.Call.GetArgKind(index) : (int)MaxLingoValueKind.Null;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_arg_bool", CallConvs = [typeof(CallConvCdecl)])]
    public static int CallArgBool(nint callHandle, int index) =>
        TryGetCall(callHandle, out var holder) && holder.Call.GetArgBool(index) ? 1 : 0;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_arg_int64", CallConvs = [typeof(CallConvCdecl)])]
    public static long CallArgInt64(nint callHandle, int index) =>
        TryGetCall(callHandle, out var holder) ? holder.Call.GetArgInt64(index) : 0;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_arg_double", CallConvs = [typeof(CallConvCdecl)])]
    public static double CallArgDouble(nint callHandle, int index) =>
        TryGetCall(callHandle, out var holder) ? holder.Call.GetArgDouble(index) : 0.0;

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_arg_string", CallConvs = [typeof(CallConvCdecl)])]
    public static byte* CallArgString(nint callHandle, int index, int* outLen)
    {
        if (TryGetCall(callHandle, out var holder))
        {
            var ptr = holder.AllocOwnedUtf8(holder.Call.GetArgString(index), out var len);
            if (outLen != null) *outLen = len;
            return ptr;
        }
        if (outLen != null) *outLen = 0;
        return GetEmptyUtf8();
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_arg_json", CallConvs = [typeof(CallConvCdecl)])]
    public static byte* CallArgJson(nint callHandle, int index, int* outLen)
    {
        if (TryGetCall(callHandle, out var holder))
        {
            var ptr = holder.AllocOwnedUtf8(holder.Call.GetArgJson(index), out var len);
            if (outLen != null) *outLen = len;
            return ptr;
        }
        if (outLen != null) *outLen = 0;
        return GetEmptyUtf8();
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_arg_function", CallConvs = [typeof(CallConvCdecl)])]
    public static nint CallArgFunction(nint callHandle, int index)
    {
        if (!TryGetCall(callHandle, out var holder)) return 0;
        try
        {
            var fn = holder.Call.GetArgFunction(index);
            return fn is null ? 0 : GCHandle.ToIntPtr(GCHandle.Alloc(fn));
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_return_null", CallConvs = [typeof(CallConvCdecl)])]
    public static void CallReturnNull(nint callHandle)
    {
        if (TryGetCall(callHandle, out var holder)) holder.Call.ReturnNull();
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_return_bool", CallConvs = [typeof(CallConvCdecl)])]
    public static void CallReturnBool(nint callHandle, int value)
    {
        if (TryGetCall(callHandle, out var holder)) holder.Call.ReturnBool(value != 0);
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_return_int64", CallConvs = [typeof(CallConvCdecl)])]
    public static void CallReturnInt64(nint callHandle, long value)
    {
        if (TryGetCall(callHandle, out var holder)) holder.Call.ReturnInt64(value);
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_return_double", CallConvs = [typeof(CallConvCdecl)])]
    public static void CallReturnDouble(nint callHandle, double value)
    {
        if (TryGetCall(callHandle, out var holder)) holder.Call.ReturnDouble(value);
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_return_string", CallConvs = [typeof(CallConvCdecl)])]
    public static int CallReturnString(nint callHandle, byte* utf8, int byteLen)
    {
        if (!TryGetCall(callHandle, out var holder)) return 0;
        try
        {
            var text = utf8 == null ? "" : ReadUtf8(utf8, byteLen);
            return holder.Call.ReturnString(text) ? 1 : 0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_return_json", CallConvs = [typeof(CallConvCdecl)])]
    public static int CallReturnJson(nint callHandle, byte* jsonUtf8, int byteLen)
    {
        if (!TryGetCall(callHandle, out var holder) || jsonUtf8 == null) return 0;
        try
        {
            var json = ReadUtf8(jsonUtf8, byteLen);
            return holder.Call.ReturnJson(json) ? 1 : 0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_return_function", CallConvs = [typeof(CallConvCdecl)])]
    public static int CallReturnFunction(nint callHandle, nint fnHandle)
    {
        if (!TryGetCall(callHandle, out var holder)) return 0;
        try
        {
            if (fnHandle == 0) return holder.Call.ReturnFunction(null) ? 1 : 0;
            if (!TryGetFunction(fnHandle, out var fn))
            {
                holder.Call.SetError("WL3001", "Invalid function handle.");
                return 0;
            }
            return holder.Call.ReturnFunction(fn) ? 1 : 0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "maxlingo_call_set_error", CallConvs = [typeof(CallConvCdecl)])]
    public static void CallSetError(nint callHandle, byte* codeUtf8, byte* messageUtf8)
    {
        if (!TryGetCall(callHandle, out var holder)) return;
        try
        {
            var code = codeUtf8 == null ? null : ReadUtf8(codeUtf8, -1);
            var msg = messageUtf8 == null ? null : ReadUtf8(messageUtf8, -1);
            holder.Call.SetError(code, msg);
        }
        catch { }
    }

    // --- Helpers ---

    private static nint WrapResult(MaxLingoResult result) =>
        GCHandle.ToIntPtr(GCHandle.Alloc(new NativeResultHolder(result)));

    private static bool TryGetEngine(nint handle, out MaxLingoEngine engine)
    {
        if (handle != 0 && GCHandle.FromIntPtr(handle).Target is MaxLingoEngine e)
        {
            engine = e;
            return true;
        }
        engine = null!;
        return false;
    }

    private static bool TryGetResult(nint handle, out NativeResultHolder holder)
    {
        if (handle != 0 && GCHandle.FromIntPtr(handle).Target is NativeResultHolder h)
        {
            holder = h;
            return true;
        }
        holder = null!;
        return false;
    }

    private static bool TryGetCall(nint handle, out NativeCallHolder holder)
    {
        if (handle != 0 && GCHandle.FromIntPtr(handle).Target is NativeCallHolder h)
        {
            holder = h;
            return true;
        }
        holder = null!;
        return false;
    }

    private static bool TryGetFunction(nint handle, out MaxLingoFunction fn)
    {
        if (handle != 0 && GCHandle.FromIntPtr(handle).Target is MaxLingoFunction f)
        {
            fn = f;
            return true;
        }
        fn = null!;
        return false;
    }

    private static bool TryGetArgs(nint handle, out NativeArgsHolder holder)
    {
        if (handle != 0 && GCHandle.FromIntPtr(handle).Target is NativeArgsHolder h)
        {
            holder = h;
            return true;
        }
        holder = null!;
        return false;
    }

    private static string ReadUtf8(byte* ptr, int byteLen)
    {
        if (ptr == null) return "";
        if (byteLen < 0)
        {
            int len = 0;
            while (ptr[len] != 0) len++;
            return len == 0 ? "" : Encoding.UTF8.GetString(ptr, len);
        }
        if (byteLen == 0) return "";
        return Encoding.UTF8.GetString(ptr, byteLen);
    }

    private static byte* AllocateStaticUtf8(string value) => AllocateUtf8(value, out _);

    private static byte* AllocateUtf8(string value, out int byteLen)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        byteLen = utf8.Length;
        var ptr = (byte*)Marshal.AllocHGlobal(byteLen + 1);
        if (byteLen > 0) Marshal.Copy(utf8, 0, (nint)ptr, byteLen);
        ptr[byteLen] = 0;
        return ptr;
    }
}
