using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using WebLingo.Bytecode;
using WebLingo.Core;
using WebLingo.Runtime;
namespace WebLingo.VM;

/// <summary>
/// The register VM (specification, sections 5.2 and 8.4, "VM"). It verifies a module before running it, links the
/// module's imports to the host's built-ins by name and arity, and runs it with a <c>switch</c> over the operations
/// (section 5.6), synchronously, on the calling thread, which stands for the context's owner worker. A call pushes a
/// frame onto a stack of the VM's own, not .NET's, so that deep recursion is bounded by the budget (WL3003), not by
/// the thread's stack. Each frame's registers, and its closure, are roots of the execution's heap. A runtime error
/// stops the execution and is returned with the source span of the instruction that raised it. Nothing a module or
/// a built-in does can crash the VM: a failure is a result.
/// With its context's <c>Suspends</c>, an execution that has nothing to run but waits returns, waiting, and
/// <see cref="Resume"/> goes on with it (section 6.6).
/// <para>
/// Its dispatch is tuned for speed (section 5.6): one loop runs every instruction, with the running frame's code,
/// registers and position in locals; the budget and the cancellation signal are looked at only when a count of
/// instructions comes due; integer and binary64 arithmetic and comparisons are done in the loop, and anything else
/// (strings, mixed operands, every error) by <see cref="WebLingoOperators"/>, so that the results and the messages are the
/// runtime's; and a call reuses the frame, and the registers, that the last call at its depth left.
/// </para>
/// </summary>
public sealed partial class WebLingoVirtualMachine : IWebLingoVirtualMachine
{
    /// <summary>How many instructions run between two looks at the cancellation signal.</summary>
    public const int CancellationInterval = WebLingoExecutionContext.CancellationInterval;

    private static readonly WebLingoBytecodeVerifier s_defaultVerifier = new();

    private readonly IWebLingoBytecodeVerifier _verifier;

    /// <summary>What finds and compiles a module a program imports while it runs (section 3.9); none, and it can import none.</summary>
    public IWebLingoModuleLoader? Loader { get; init; }

    /// <summary>
    /// What finds and compiles a component a program renders (section 13), which runs anew each time; none, and it can
    /// render none.
    /// </summary>
    public IWebLingoModuleLoader? Components { get; init; }

    public IWebLingoRegisterDebugger? Debugger { get; init; }

    public WebLingoVirtualMachine() : this(s_defaultVerifier) { }

    public WebLingoVirtualMachine(IWebLingoBytecodeVerifier verifier) => _verifier = verifier;

    public WebLingoExecutionResult Execute(WebLingoCompiledModule module, WebLingoExecutionContext context)
    {
        if (!TryPrepareExecution(module, context, out var execution, out var heap, out var failure))
        {
            return failure!;
        }
        return Run(execution!, heap!, resuming: false);
    }

    /// <summary>
    /// Executes <paramref name="module"/> and returns a live <see cref="WebLingoVmSession"/> keeping its execution
    /// and heap alive until the caller disposes it. <paramref name="onSessionCreated"/> (when supplied) is invoked
    /// before top-level code runs so host built-ins called during execution can retain script functions immediately.
    /// </summary>
    public WebLingoExecutionResult ExecuteSession(
        WebLingoCompiledModule module,
        WebLingoExecutionContext context,
        out WebLingoVmSession? session,
        Action<WebLingoVmSession>? onSessionCreated = null)
    {
        if (!TryPrepareExecution(module, context, out var execution, out var heap, out var failure))
        {
            session = null;
            return failure!;
        }
        var created = CreateSession(execution!, heap!);
        session = created;
        onSessionCreated?.Invoke(created);
        var result = execution!.Run(resuming: false);
        while (result.Succeeded && execution.GoesOn(result)) result = execution.Run(resuming: true);
        return result;
    }

    private static WebLingoVmSession CreateSession(Execution execution, WebLingoHeap heap) =>
        new(
            heap,
            execution.RetainHostValue,
            execution.ReleaseHostValue,
            execution.GetRetainedHostValue,
            execution.InvokeHostCallback,
            () =>
            {
                var framesToFree = execution.DetachFromHeap();
                heap.ReleaseAll();
                heap.Free();
                execution.FreeInternal(framesToFree);
                execution.Free();
            });

    private bool TryPrepareExecution(
        WebLingoCompiledModule module,
        WebLingoExecutionContext context,
        out Execution? preparedExecution,
        out WebLingoHeap? preparedHeap,
        out WebLingoExecutionResult? failure)
    {
        preparedExecution = null;
        preparedHeap = null;
        failure = null;

        var verification = _verifier.Verify(module);
        if (!verification.IsValid)
        {
            failure = Failure(WebLingoDiagnosticCodes.BytecodeVerificationFailure,
                $"The module failed verification: {verification.Error}", new WebLingoSourceSpan(0, 0));
            return false;
        }

        var largest = module.EntryPoint;
        foreach (var function in module.Functions)
        {
            if (function.RegisterCount > largest.RegisterCount) largest = function;
        }
        if (largest.RegisterCount > context.Resources.MaxRegisters)
        {
            failure = Failure(WebLingoDiagnosticCodes.BudgetExceeded,
                $"'{largest.Name}' needs {largest.RegisterCount} registers; this execution allows {context.Resources.MaxRegisters}.",
                new WebLingoSourceSpan(0, 0));
            return false;
        }

        var builtins = new IWebLingoBuiltinFunction[module.Imports.Count];
        for (var i = 0; i < builtins.Length; i++)
        {
            var import = module.Imports[i];
            if (!WebLingoIntrinsicBuiltins.TryResolve(context.Services, import.Name, out var builtin) || builtin.Arity != import.Arity)
            {
                failure = Failure(WebLingoDiagnosticCodes.UndefinedIdentifier,
                    $"This host has no built-in '{import.Name}' taking {import.Arity} arguments.", new WebLingoSourceSpan(0, 0));
                return false;
            }
            builtins[i] = builtin;
        }

        // The execution's own heap (worker-local, section 4.3), whose roots are the constants and the frames.
        var heap = new WebLingoHeap(context.Resources.MaxHeapUnits, context.RegexTimeoutMilliseconds);
        heap.FileSystem = context.FileSystem;
        heap.Network = context.Network;
        heap.Databases = context.Databases;
        heap.Mail = context.Mail;
        heap.Processes = context.Processes;
        heap.Workers = context.Workers;
        heap.Shared = context.Shared;
        heap.Allowed = context.Allowed;
        heap.Crypto = context.Crypto;
        heap.Environment = context.Environment;
        heap.Log = context.Log;
        heap.ConsoleInput = context.ConsoleInput;
        heap.ErrorOutput = context.ErrorOutput;
        heap.Console = context.Console;
        heap.WallClock = context.WallClock;
        heap.TimeZone = context.TimeZone;
        heap.SchedulerHost = context.SchedulerHost;
        var constants = new WebLingoValue[module.Constants.Count];
        var nameMembers = new WebLingoMember[module.Constants.Count];
        var nameTexts = new string[module.Constants.Count];
        var nameIds = new int[module.Constants.Count];
        heap.AddRoots(constants);
        for (var i = 0; i < constants.Length; i++)
        {
            var constant = module.Constants[i];
            if (constant.Kind == WebLingoConstantKind.String)
            {
                nameMembers[i] = WebLingoMembers.Find(constant.Text!);
                nameTexts[i] = constant.Text!;
                nameIds[i] = heap.InternNameId(constant.Text!);
                if (!heap.TryAllocateString(constant.Text!, out constants[i], out var error))
                {
                    heap.ReleaseAll();
                    heap.Free();
                    failure = Failure(error!.Code, error.Message, new WebLingoSourceSpan(0, 0));
                    return false;
                }
                heap.ScalarCount(constants[i]);
                continue;
            }
            if (constant.Kind == WebLingoConstantKind.Decimal)
            {
                if (!heap.TryAllocateDecimal(WebLingoValue.ParseDecimal(constant.Text!), out constants[i], out var decimalError))
                {
                    heap.ReleaseAll();
                    heap.Free();
                    failure = Failure(decimalError!.Code, decimalError.Message, new WebLingoSourceSpan(0, 0));
                    return false;
                }
                continue;
            }
            constants[i] = constant.Kind == WebLingoConstantKind.Int64
                ? WebLingoValue.FromInt64(constant.Bits)
                : WebLingoValue.FromBinary64Bits(constant.Bits);
        }

        // All module code packed into one contiguous array so calls switch by integer offset (zero array RC).
        var fuse = Debugger is null;
        var totalInstructions = module.EntryPoint.Code.Count;
        for (var i = 0; i < module.Functions.Count; i++) totalInstructions += module.Functions[i].Code.Count;
        var allCode = new WebLingoInstruction[totalInstructions];
        var entryLength = CopyCode(module.EntryPoint.Code, allCode, 0);
        if (fuse) FuseCode(allCode, 0, entryLength, module.EntryPoint.Handlers, constants, nameMembers);
        var funcOffsets = new int[module.Functions.Count];
        var funcLengths = new int[module.Functions.Count];
        var cursor = entryLength;
        for (var i = 0; i < module.Functions.Count; i++)
        {
            funcOffsets[i] = cursor;
            var fn = module.Functions[i];
            var len = CopyCode(fn.Code, allCode, cursor);
            if (fuse) FuseCode(allCode, cursor, len, fn.Handlers, constants, nameMembers);
            funcLengths[i] = len;
            cursor += len;
        }

        var execution = new Execution(module, allCode, entryLength, funcOffsets, funcLengths, constants, nameMembers, nameTexts, nameIds, builtins, context, heap)
        {
            Loader = Loader,
            Components = Components,
            Debugger = Debugger
        };
        Debugger?.ModuleLoaded(module);
        preparedExecution = execution;
        preparedHeap = heap;
        return true;
    }

    /// <summary>The execution that waits (<see cref="WebLingoExecutionResult.Waiting"/>), and its heap, until it is resumed.</summary>
    private (Execution Execution, WebLingoHeap Heap)? _waiting;

    /// <summary>
    /// Goes on with the execution that its last <see cref="Execute"/>, or <see cref="Resume"/>, left waiting, once its
    /// scheduler host has been posted work, or its next timer's time has come (section 6.6), on the same worker.
    /// </summary>
    public WebLingoExecutionResult Resume()
    {
        if (_waiting is not { } waiting) throw new InvalidOperationException("No execution of this VM waits.");
        _waiting = null;
        return Run(waiting.Execution, waiting.Heap, resuming: true);
    }

    /// <summary>Runs an execution, or goes on with one that waited, keeping it if it waits, and releasing its heap's host objects once it ends.</summary>
    private WebLingoExecutionResult Run(Execution execution, WebLingoHeap heap, bool resuming)
    {
        WebLingoExecutionResult? result = null;
        try
        {
            result = execution.Run(resuming);
            // A worker's execution goes on after its top level while its tasks have work (section 9, "M0.26 parts", part 2).
            while (result.Succeeded && execution.GoesOn(result)) result = execution.Run(resuming: true);
            return result;
        }
        finally
        {
            if (result is { Waiting: true })
            {
                _waiting = (execution, heap);
            }
            else
            {
                var framesToFree = execution.DetachFromHeap();
                heap.ReleaseAll();
                heap.Free();
                execution.FreeInternal(framesToFree);
                execution.Free();
            }
        }
    }

    // Internal load-time superinstruction opcodes (contiguous after WebLingoOpCode.SetField; never serialized to .wlb).
    private const WebLingoOpCode OpForStepLessConst = WebLingoOpCode.SetField + 1;
    private const WebLingoOpCode OpForStepLessArrayLen = WebLingoOpCode.SetField + 2;
    private const WebLingoOpCode OpEqualConstJumpIfFalse = WebLingoOpCode.SetField + 3;
    private const WebLingoOpCode OpLessConstJumpIfFalse = WebLingoOpCode.SetField + 4;
    private const WebLingoOpCode OpLessConstJumpIfTrue = WebLingoOpCode.SetField + 5;
    private const WebLingoOpCode OpRemConstEqZeroJumpIfFalse = WebLingoOpCode.SetField + 6;

    /// <summary>Precomputed unsigned magic multiplier for exact non-negative 64-bit constant remainder without hardware division.</summary>
    private struct FastDiv
    {
        public ulong Magic;
        public long Divisor;
        public byte Shift;
    }

    private static FastDiv[] BuildFastDivs(WebLingoValue[] constants)
    {
        var divs = new FastDiv[constants.Length];
        for (var i = 0; i < constants.Length; i++)
        {
            if (constants[i].Kind == WebLingoValueKind.Int64)
            {
                var d = constants[i].AsInt64;
                if (d > 0) divs[i] = ComputeFastDiv(d);
            }
        }
        return divs;
    }

    private static FastDiv ComputeFastDiv(long d)
    {
        var ud = (ulong)d;
        if ((ud & (ud - 1)) == 0) return new FastDiv { Divisor = d, Magic = 0, Shift = 0 };
        byte shift = 0;
        var t = ud;
        while (t > 1) { t >>= 1; shift++; }
        // Exact ceil(2^(64 + shift) / ud) via 64-step unsigned restoring long division.
        // For all 0 <= a < 2^63 and non-power-of-2 3 <= ud < 2^63, floor(a * magic / 2^(64 + shift)) == floor(a / ud).
        var rem = 1UL << shift;
        ulong quot = 0;
        for (var bit = 63; bit >= 0; bit--)
        {
            var carry = rem >> 63;
            rem <<= 1;
            if (carry != 0 || rem >= ud)
            {
                rem -= ud;
                quot |= 1UL << bit;
            }
        }
        return new FastDiv { Divisor = d, Magic = quot + 1, Shift = shift };
    }

    /// <summary>Copies a function's instructions into the flat module code buffer, returning the count copied.</summary>
    private static int CopyCode(IReadOnlyList<WebLingoInstruction> source, WebLingoInstruction[] destination, int offset)
    {
        var count = source.Count;
        for (var i = 0; i < count; i++) destination[offset + i] = source[i];
        return count;
    }

    /// <summary>
    /// Load-time superinstruction fusion over one function's code slice in <paramref name="code"/>. Leaves all
    /// following instructions intact so jump entries and runtime fallbacks execute exact original bytecode.
    /// </summary>
    private static void FuseCode(WebLingoInstruction[] code, int offset, int length,
        IReadOnlyList<WebLingoHandler> handlers, WebLingoValue[] constants, WebLingoMember[] nameMembers)
    {
        if (length < 2) return;
        var hasCandidate = false;
        for (var i = 0; i < length; i++)
        {
            var op = code[offset + i].OpCode;
            if (op is WebLingoOpCode.AddConstant or WebLingoOpCode.RemainderConstant
                or WebLingoOpCode.EqualConstant or WebLingoOpCode.LessConstant)
            {
                hasCandidate = true;
                break;
            }
        }
        if (!hasCandidate) return;

        var jumpTargets = new bool[length];
        var handlerBounds = handlers.Count > 0 ? new bool[length] : null;
        for (var i = 0; i < length; i++)
        {
            var ins = code[offset + i];
            int target = ins.OpCode switch
            {
                WebLingoOpCode.Jump or WebLingoOpCode.ForEachNext or WebLingoOpCode.ForEachStart or WebLingoOpCode.ForEachVisits => ins.A,
                WebLingoOpCode.JumpIfFalse or WebLingoOpCode.JumpIfTrue or WebLingoOpCode.JumpIfGiven => ins.B,
                _ => -1
            };
            if ((uint)target < (uint)length) jumpTargets[target] = true;
        }
        if (handlerBounds is not null)
        {
            for (var i = 0; i < handlers.Count; i++)
            {
                var h = handlers[i];
                if ((uint)h.Start < (uint)length) { jumpTargets[h.Start] = true; handlerBounds[h.Start] = true; }
                if ((uint)h.End < (uint)length) { jumpTargets[h.End] = true; handlerBounds[h.End] = true; }
                if ((uint)h.Target < (uint)length) { jumpTargets[h.Target] = true; handlerBounds[h.Target] = true; }
            }
        }

        for (var pc = 0; pc < length; pc++)
        {
            var ins0 = code[offset + pc];
            if (ins0.OpCode == WebLingoOpCode.AddConstant && ins0.A == ins0.B
                && (uint)ins0.C < (uint)constants.Length && constants[ins0.C].Kind == WebLingoValueKind.Int64)
            {
                // Pattern 1: AddConstant rIdx, rIdx, step + LessConstant rTmp, rIdx, lim + JumpIfTrue rTmp, target
                if (pc + 2 < length
                    && (handlerBounds is null || (!handlerBounds[pc + 1] && !handlerBounds[pc + 2]))
                    && !jumpTargets[pc + 2])
                {
                    var ins1 = code[offset + pc + 1];
                    var ins2 = code[offset + pc + 2];
                    if (ins1.OpCode == WebLingoOpCode.LessConstant && ins1.B == ins0.A && ins1.A != ins0.A
                        && (uint)ins1.C < (uint)constants.Length && constants[ins1.C].Kind == WebLingoValueKind.Int64
                        && ins2.OpCode == WebLingoOpCode.JumpIfTrue && ins2.A == ins1.A
                        && IsRegisterDeadAt(code, offset, length, handlers, ins2.B, ins1.A)
                        && IsRegisterDeadAt(code, offset, length, handlers, pc + 3, ins1.A))
                    {
                        code[offset + pc] = new WebLingoInstruction(OpForStepLessConst, ins0.A, ins0.C, ins1.C, ins2.B);
                        pc += 2;
                        continue;
                    }
                }
                // Pattern 2: AddConstant rIdx, rIdx, step + GetMember rTmp, rArr, "length" + Less rTmp, rIdx, rTmp + JumpIfTrue rTmp, target
                if (pc + 3 < length
                    && (handlerBounds is null || (!handlerBounds[pc + 1] && !handlerBounds[pc + 2] && !handlerBounds[pc + 3]))
                    && !jumpTargets[pc + 2] && !jumpTargets[pc + 3])
                {
                    var ins1 = code[offset + pc + 1];
                    var ins2 = code[offset + pc + 2];
                    var ins3 = code[offset + pc + 3];
                    if (ins1.OpCode == WebLingoOpCode.GetMember && ins1.D == 0
                        && (uint)ins1.C < (uint)nameMembers.Length && nameMembers[ins1.C] == WebLingoMember.Length
                        && ins1.A != ins0.A && ins1.A != ins1.B
                        && ins2.OpCode == WebLingoOpCode.Less && ins2.A == ins1.A && ins2.B == ins0.A && ins2.C == ins1.A
                        && ins3.OpCode == WebLingoOpCode.JumpIfTrue && ins3.A == ins1.A
                        && IsRegisterDeadAt(code, offset, length, handlers, ins3.B, ins1.A)
                        && IsRegisterDeadAt(code, offset, length, handlers, pc + 4, ins1.A))
                    {
                        code[offset + pc] = new WebLingoInstruction(OpForStepLessArrayLen, ins0.A, ins1.B, ins0.C, ins3.B);
                        pc += 3;
                        continue;
                    }
                }
            }
            else if (ins0.OpCode == WebLingoOpCode.RemainderConstant
                && (uint)ins0.C < (uint)constants.Length && constants[ins0.C].Kind == WebLingoValueKind.Int64
                && constants[ins0.C].AsInt64 > 0
                && pc + 2 < length && !jumpTargets[pc + 1] && !jumpTargets[pc + 2])
            {
                // Pattern 3: RemainderConstant rTmp, rLeft, constDiv + EqualConstant rTmp, rTmp, 0 + JumpIfFalse rTmp, target
                var ins1 = code[offset + pc + 1];
                var ins2 = code[offset + pc + 2];
                if (ins1.OpCode == WebLingoOpCode.EqualConstant && ins1.A == ins0.A && ins1.B == ins0.A
                    && (uint)ins1.C < (uint)constants.Length && constants[ins1.C].Kind == WebLingoValueKind.Int64
                    && constants[ins1.C].AsInt64 == 0
                    && ins2.OpCode == WebLingoOpCode.JumpIfFalse && ins2.A == ins0.A
                    && IsRegisterDeadAt(code, offset, length, handlers, ins2.B, ins0.A)
                    && IsRegisterDeadAt(code, offset, length, handlers, pc + 3, ins0.A))
                {
                    code[offset + pc] = new WebLingoInstruction(OpRemConstEqZeroJumpIfFalse, ins0.A, ins0.B, ins0.C, ins2.B);
                    pc += 2;
                    continue;
                }
            }
            else if (ins0.OpCode == WebLingoOpCode.EqualConstant
                && (uint)ins0.C < (uint)constants.Length && constants[ins0.C].Kind == WebLingoValueKind.Int64
                && pc + 1 < length && !jumpTargets[pc + 1])
            {
                var ins1 = code[offset + pc + 1];
                if (ins1.OpCode == WebLingoOpCode.JumpIfFalse && ins1.A == ins0.A
                    && IsRegisterDeadAt(code, offset, length, handlers, ins1.B, ins0.A)
                    && IsRegisterDeadAt(code, offset, length, handlers, pc + 2, ins0.A))
                {
                    code[offset + pc] = new WebLingoInstruction(OpEqualConstJumpIfFalse, ins0.A, ins0.B, ins0.C, ins1.B);
                    pc += 1;
                    continue;
                }
            }
            else if (ins0.OpCode == WebLingoOpCode.LessConstant
                && (uint)ins0.C < (uint)constants.Length && constants[ins0.C].Kind == WebLingoValueKind.Int64
                && pc + 1 < length && !jumpTargets[pc + 1])
            {
                var ins1 = code[offset + pc + 1];
                if (ins1.OpCode == WebLingoOpCode.JumpIfFalse && ins1.A == ins0.A
                    && IsRegisterDeadAt(code, offset, length, handlers, ins1.B, ins0.A)
                    && IsRegisterDeadAt(code, offset, length, handlers, pc + 2, ins0.A))
                {
                    code[offset + pc] = new WebLingoInstruction(OpLessConstJumpIfFalse, ins0.A, ins0.B, ins0.C, ins1.B);
                    pc += 1;
                    continue;
                }
                if (ins1.OpCode == WebLingoOpCode.JumpIfTrue && ins1.A == ins0.A
                    && IsRegisterDeadAt(code, offset, length, handlers, ins1.B, ins0.A)
                    && IsRegisterDeadAt(code, offset, length, handlers, pc + 2, ins0.A))
                {
                    code[offset + pc] = new WebLingoInstruction(OpLessConstJumpIfTrue, ins0.A, ins0.B, ins0.C, ins1.B);
                    pc += 1;
                    continue;
                }
            }
        }
    }

    /// <summary>Conservatively proves that <paramref name="reg"/> is overwritten (or function returns) before any read.</summary>
    private static bool IsRegisterDeadAt(WebLingoInstruction[] code, int offset, int length,
        IReadOnlyList<WebLingoHandler> handlers, int startPc, int reg)
    {
        var cur = startPc;
        for (var step = 0; step < 8; step++)
        {
            if ((uint)cur >= (uint)length) return false;
            if (handlers.Count > 0)
            {
                for (var h = 0; h < handlers.Count; h++)
                {
                    if (cur >= handlers[h].Start && cur < handlers[h].End) return false;
                }
            }
            var ins = code[offset + cur];
            switch (ins.OpCode)
            {
                case WebLingoOpCode.Return:
                    return true;
                case WebLingoOpCode.ReturnValue:
                    return ins.A != reg;
                case WebLingoOpCode.Jump:
                    cur = ins.A;
                    continue;
                case WebLingoOpCode.LoadConstant:
                case WebLingoOpCode.LoadNull:
                case WebLingoOpCode.LoadBoolean:
                case WebLingoOpCode.LoadBuiltin:
                case WebLingoOpCode.LoadCapture:
                case WebLingoOpCode.NewCell:
                    if (ins.A == reg) return true;
                    cur++;
                    continue;
                case WebLingoOpCode.Move:
                case WebLingoOpCode.Negate:
                case WebLingoOpCode.Plus:
                case WebLingoOpCode.Not:
                case WebLingoOpCode.LoadCell:
                case WebLingoOpCode.GetMember:
                case WebLingoOpCode.GetField:
                case WebLingoOpCode.ToText:
                case WebLingoOpCode.ToJson:
                case WebLingoOpCode.AddConstant:
                case WebLingoOpCode.SubtractConstant:
                case WebLingoOpCode.MultiplyConstant:
                case WebLingoOpCode.RemainderConstant:
                case WebLingoOpCode.EqualConstant:
                case WebLingoOpCode.NotEqualConstant:
                case WebLingoOpCode.LessConstant:
                case WebLingoOpCode.LessOrEqualConstant:
                case WebLingoOpCode.GreaterConstant:
                case WebLingoOpCode.GreaterOrEqualConstant:
                    if (ins.B == reg) return false;
                    if (ins.A == reg) return true;
                    cur++;
                    continue;
                case WebLingoOpCode.Add:
                case WebLingoOpCode.Subtract:
                case WebLingoOpCode.Multiply:
                case WebLingoOpCode.Divide:
                case WebLingoOpCode.Remainder:
                case WebLingoOpCode.IntegerDivide:
                case WebLingoOpCode.Equal:
                case WebLingoOpCode.NotEqual:
                case WebLingoOpCode.Less:
                case WebLingoOpCode.LessOrEqual:
                case WebLingoOpCode.Greater:
                case WebLingoOpCode.GreaterOrEqual:
                case WebLingoOpCode.GetIndex:
                case WebLingoOpCode.IsInstance:
                    if (ins.B == reg || ins.C == reg) return false;
                    if (ins.A == reg) return true;
                    cur++;
                    continue;
                default:
                    return false;
            }
        }
        return false;
    }

    /// <summary>
    /// A function running, at one depth of the VM's stack: its code slice in the flat module code buffer, its register
    /// window in the flat register stack, its four root slots (closure, disposed instance, held exception, async task),
    /// and where its caller goes on. No per-frame arrays are allocated on normal calls.
    /// </summary>
    private sealed class Frame
    {
        /// <summary>
        /// While a cancelled execution's cleanup runs (section 9, "A cancelled request's cleanup, parts", parts 2 and 3): the
        /// cleanup's code this frame runs, from <see cref="CleanupStart"/> to <see cref="CleanupEnd"/> − 1, the last its
        /// <c>Rethrow</c>; all of its code, <see cref="CleanupEnd"/> <see cref="int.MaxValue"/>, a disposal's frame or an
        /// async function a cleanup called; 0 for none.
        /// </summary>
        public int CleanupStart;
        public int CleanupEnd;
        /// <summary>
        /// Whether its cleanup's code is one on its way out with no exception, which the cancellation waits to leave:
        /// <see cref="CleanupEnd"/> − 1 the instruction after it, not a <c>Rethrow</c>.
        /// </summary>
        public bool WayOut;
        public WebLingoFunction Function = null!;
        public int CodeBase;
        public int CodeLength;
        public int RegBase;
        public int RegLength;
        /// <summary>
        /// The frame's roots: Closure0 is the closure it runs as; Closure1 is the instance disposed; Closure2 is an
        /// exception a disposal keeps while its next methods run (section 3.7); Closure3 is an <c>async</c> function's task (section 3.8).
        /// </summary>
        public WebLingoValue Closure0;
        public WebLingoValue Closure1;
        public WebLingoValue Closure2;
        public WebLingoValue Closure3;
        /// <summary>The next instruction, while the frame waits for a call it made to return.</summary>
        public int Pc;
        public long DebugActivation;
        /// <summary>The caller's register that the call's result goes to.</summary>
        public int ResultRegister;
        /// <summary>For a constructor run by <c>new</c>: the instance, which is the call's result (section 3.7).</summary>
        public WebLingoValue Constructed;
        /// <summary>
        /// For a disposal: the instance's dispose methods, which run on it in turn in this frame, and the next of them;
        /// the instance is the frame's second root (section 3.7).
        /// </summary>
        public WebLingoValue[]? DisposeChain;
        public int DisposeNext;
        /// <summary>Whether a disposal keeps an exception one of its methods threw, its runtime error if it is one, and where it was thrown.</summary>
        public bool Holds;
        public WebLingoRuntimeError? HeldError;
        public long HeldOrigin;
        /// <summary>
        /// For a native function's frame (section 3.9): where the program called it, set when its first run ends, at which an
        /// error it raises once the scheduler has resumed it, with no caller below it, is reported.
        /// </summary>
        public long CalledFrom = WebLingoExceptions.Nowhere;
        /// <summary>
        /// For a toString() that a text being built waits for, that text (section 3.7); for a call that a built-in's work
        /// waits for, that work (<see cref="WebLingoCalls"/>).
        /// </summary>
        public Waiter? Waiter;
        /// <summary>
        /// For an <c>async</c> function's frame: its task, its fourth root too; whether it still runs on its caller's stack,
        /// before its first <c>await</c>; and, while it waits, where its <c>await</c>'s value goes (section 3.8).
        /// </summary>
        public WebLingoValue Task;
        public bool FirstRun;
        /// <summary>Saved registers and roots while an async frame is suspended off the VM stack (section 3.8).</summary>
        public WebLingoValue[]? SuspendedRegisters;
        public WebLingoValue[]? SuspendedClosure;
        public WebLingoValue[][]? WaitingRoots;
        public int AwaitDestination; // -1 drops what it gives, as a using's await of its disposal does.
        public bool Collected;
    }

    /// <summary>
    /// A function as a call reads it: its code offset/length in the flat module code buffer, and what its call checks,
    /// as fields. Zero array fields so calls incur no NativeCore reference counting.
    /// </summary>
    private sealed class Callable(WebLingoFunction function, int codeOffset, int codeLength)
    {
        public readonly WebLingoFunction Function = function;
        public readonly int CodeOffset = codeOffset;
        public readonly int CodeLength = codeLength;
        public readonly int ParameterCount = function.ParameterCount;
        public readonly int OptionalCount = function.OptionalCount;
        public readonly int RegisterCount = function.RegisterCount;
        public readonly int NativeBuiltin = function.NativeBuiltin;
        public readonly bool HasThis = function.HasThis;
        public readonly bool IsAsync = function.IsAsync;
        public readonly int FastCallArity = !function.HasThis && !function.IsAsync && function.NativeBuiltin < 0 ? function.ParameterCount : -1;
        public readonly int FastMethodArity = function.HasThis && !function.IsAsync && function.NativeBuiltin < 0 ? function.ParameterCount - 1 : -1;
        public readonly bool NeedsZeroLocals = ComputeNeedsZeroLocals(function);

        private static bool ComputeNeedsZeroLocals(WebLingoFunction fn)
        {
            var cached = fn.MemberSites.NeedsZeroLocalsState;
            if (cached != 0) return cached == 2;
            var result = AnalyzeNeedsZeroLocals(fn);
            fn.MemberSites.NeedsZeroLocalsState = result ? 2 : 1;
            return result;
        }

        private static bool AnalyzeNeedsZeroLocals(WebLingoFunction fn)
        {
            var regCount = fn.RegisterCount;
            var paramCount = fn.ParameterCount;
            if (regCount <= paramCount) return false;
            if (regCount > 64 || fn.Handlers.Count > 0) return true;
            var code = fn.Code;
            var len = code.Count;
            if (len == 0) return false;
            var inMask = new ulong[len];
            for (var i = 1; i < len; i++) inMask[i] = ~0UL;
            inMask[0] = paramCount == 64 ? ~0UL : (1UL << paramCount) - 1;
            var reachable = new bool[len];
            reachable[0] = true;
            var changed = true;
            while (changed)
            {
                changed = false;
                for (var i = 0; i < len; i++)
                {
                    if (!reachable[i]) continue;
                    var ins = code[i];
                    var avail = inMask[i];
                    ulong read = 0;
                    ulong write = 0;
                    var next1 = i + 1;
                    var next2 = -1;
                    switch (ins.OpCode)
                    {
                        case WebLingoOpCode.LoadConstant:
                        case WebLingoOpCode.LoadNull:
                        case WebLingoOpCode.LoadBoolean:
                        case WebLingoOpCode.LoadCapture:
                        case WebLingoOpCode.LoadBuiltin:
                        case WebLingoOpCode.NewCell:
                        case WebLingoOpCode.TakeRest:
                            write = 1UL << ins.A;
                            break;
                        case WebLingoOpCode.Move:
                        case WebLingoOpCode.Negate:
                        case WebLingoOpCode.Plus:
                        case WebLingoOpCode.Not:
                        case WebLingoOpCode.LoadCell:
                        case WebLingoOpCode.GetMember:
                        case WebLingoOpCode.GetField:
                        case WebLingoOpCode.ToText:
                        case WebLingoOpCode.AddConstant:
                        case WebLingoOpCode.SubtractConstant:
                        case WebLingoOpCode.MultiplyConstant:
                        case WebLingoOpCode.RemainderConstant:
                        case WebLingoOpCode.EqualConstant:
                        case WebLingoOpCode.NotEqualConstant:
                        case WebLingoOpCode.LessConstant:
                        case WebLingoOpCode.LessOrEqualConstant:
                        case WebLingoOpCode.GreaterConstant:
                        case WebLingoOpCode.GreaterOrEqualConstant:
                            read = 1UL << ins.B;
                            write = 1UL << ins.A;
                            break;
                        case WebLingoOpCode.Add:
                        case WebLingoOpCode.Subtract:
                        case WebLingoOpCode.Multiply:
                        case WebLingoOpCode.Divide:
                        case WebLingoOpCode.Remainder:
                        case WebLingoOpCode.IntegerDivide:
                        case WebLingoOpCode.Equal:
                        case WebLingoOpCode.NotEqual:
                        case WebLingoOpCode.Less:
                        case WebLingoOpCode.LessOrEqual:
                        case WebLingoOpCode.Greater:
                        case WebLingoOpCode.GreaterOrEqual:
                        case WebLingoOpCode.GetIndex:
                        case WebLingoOpCode.IsInstance:
                        case WebLingoOpCode.ToJson:
                            read = (1UL << ins.B) | (1UL << ins.C);
                            write = 1UL << ins.A;
                            break;
                        case WebLingoOpCode.StoreCell:
                            read = (1UL << ins.A) | (1UL << ins.B);
                            break;
                        case WebLingoOpCode.StoreCapture:
                            read = 1UL << ins.B;
                            break;
                        case WebLingoOpCode.CheckBoolean:
                            read = 1UL << ins.A;
                            break;
                        case WebLingoOpCode.SetField:
                        case WebLingoOpCode.SetMember:
                            read = (1UL << ins.A) | (1UL << ins.C);
                            break;
                        case WebLingoOpCode.SetIndex:
                            read = (1UL << ins.A) | (1UL << ins.B) | (1UL << ins.C);
                            break;
                        case WebLingoOpCode.Jump:
                            next1 = ins.A;
                            break;
                        case WebLingoOpCode.JumpIfFalse:
                        case WebLingoOpCode.JumpIfTrue:
                            read = 1UL << ins.A;
                            next2 = ins.B;
                            break;
                        case WebLingoOpCode.Return:
                            next1 = -1;
                            break;
                        case WebLingoOpCode.ReturnValue:
                            read = 1UL << ins.A;
                            next1 = -1;
                            break;
                        case WebLingoOpCode.Call:
                        case WebLingoOpCode.New:
                            read = 1UL << ins.B;
                            for (var k = 0; k < ins.D; k++) read |= 1UL << (ins.C + k);
                            write = 1UL << ins.A;
                            break;
                        case WebLingoOpCode.CallMethod:
                            for (var k = 0; k <= ins.D; k++) read |= 1UL << (ins.C + k);
                            write = 1UL << ins.A;
                            break;
                        case WebLingoOpCode.CallBuiltin:
                            for (var k = 0; k < ins.D; k++) read |= 1UL << (ins.C + k);
                            write = 1UL << ins.A;
                            break;
                        case WebLingoOpCode.NewArray:
                        case WebLingoOpCode.NewSet:
                            for (var k = 0; k < ins.C; k++) read |= 1UL << (ins.B + k);
                            write = 1UL << ins.A;
                            break;
                        case WebLingoOpCode.NewMap:
                            for (var k = 0; k < ins.C * 2; k++) read |= 1UL << (ins.B + k);
                            write = 1UL << ins.A;
                            break;
                        default:
                            return true;
                    }
                    if ((read & ~avail) != 0) return true;
                    var outMask = avail | write;
                    if (next1 >= 0 && next1 < len)
                    {
                        var merged = reachable[next1] ? (inMask[next1] & outMask) : outMask;
                        if (!reachable[next1] || merged != inMask[next1])
                        {
                            reachable[next1] = true;
                            inMask[next1] = merged;
                            changed = true;
                        }
                    }
                    if (next2 >= 0 && next2 < len)
                    {
                        var merged = reachable[next2] ? (inMask[next2] & outMask) : outMask;
                        if (!reachable[next2] || merged != inMask[next2])
                        {
                            reachable[next2] = true;
                            inMask[next2] = merged;
                            changed = true;
                        }
                    }
                }
            }
            return false;
        }
    }

    /// <summary>Compact unmanaged call-frame entry for synchronous VM calls without heap-object chasing.</summary>
    private struct CallFrame
    {
        public int CodeBase;
        public int CodeLength;
        public int RegBase;
        public int RegLength;
        public int Pc;
        public int ResultRegister;
        public int FunctionIndex; // >= 0: _callables[FunctionIndex].Function; < 0: entry/cold frame in _frames[d]
        public byte Flags;        // 0 = normal sync frame; 1 = Constructed (New); 2 = Cold (entry/waiter/dispose/task/debugger)
        public WebLingoValue Closure0;
        public WebLingoValue Constructed;
    }

    /// <summary>What a frame's caller waits for it to give: a text being built, or a built-in's work.</summary>
    private abstract class Waiter
    {
        /// <summary>Lets go of the values it holds, as roots, where its frame ends with an exception, or is never pushed.</summary>
        public abstract void Unroot(WebLingoHeap heap);
    }

    /// <summary>
    /// A built-in's work that calls the program's functions (<see cref="WebLingoCalls"/>), its values roots from its
    /// beginning to its end, its result going to the register <see cref="Destination"/> of the frame that called it.
    /// </summary>
    /// <summary>Flat non-RC inline cache entry for field and method call sites indexed by <c>codeBase + pc</c>.</summary>
    private struct MemberSite
    {
        public int DefinitionId;
        public int Slot;
        public int Depth;
        public byte Kind; // 0 = empty, 1 = field, 2 = method
    }

    private sealed class CallsWaiting(WebLingoCalls work, int destination) : Waiter
    {
        public WebLingoCalls Work { get; } = work;
        public WebLingoSort? FastSort;
        public int Destination { get; } = destination;
        public override void Unroot(WebLingoHeap heap) => heap.RemoveLastRoots(Work.Values);
    }

    /// <summary>
    /// A text being built (section 3.7), and what it is for: a <c>ToText</c>'s result, or a built-in that writes it,
    /// whose result goes where <see cref="Destination"/> says; and whether its VM keeps its values as roots, as it
    /// does while a toString() it waits for runs.
    /// </summary>
    private sealed class TextCall(IWebLingoTextBuilder builder, IWebLingoBuiltinFunction? builtin, int destination) : Waiter
    {
        public override void Unroot(WebLingoHeap heap)
        {
            if (Rooted) heap.RemoveLastRoots(Builder.Roots);
        }

        public IWebLingoTextBuilder Builder { get; } = builder;
        public IWebLingoBuiltinFunction? Builtin { get; } = builtin;
        /// <summary>The register its result goes to.</summary>
        public int Destination { get; } = destination;
        public bool Rooted { get; set; }
    }

    private sealed partial class Execution(WebLingoCompiledModule module, WebLingoInstruction[] allCode, int entryCodeLength,
        int[] functionOffsets, int[] functionLengths, WebLingoValue[] constants, WebLingoMember[] nameMembers,
        string[] nameTexts, int[] nameIds, IWebLingoBuiltinFunction[] builtins, WebLingoExecutionContext context, WebLingoHeap heap)
        : IWebLingoValueRootSource, IWebLingoDebugScope
    {
        private WebLingoInstruction[] _allCode = allCode;
        private MemberSite[] _memberSites = new MemberSite[allCode.Length];
        private FastDiv[] _fastDivs = BuildFastDivs(constants);
#if NATIVE_CSHARP
        private WebLingoHeap _tHeap = null!;
#endif
        private WebLingoValue[] _regStack = new WebLingoValue[Math.Max(1024, module.EntryPoint.RegisterCount)];
        private CallFrame[] _callStack = [];
        private int _regHighWater;

        /// <summary>
        /// The module's functions, by their indices, as a call reads them (<see cref="Callable"/>); grown with the module
        /// when a module is joined to it.
        /// </summary>
        private Callable[] _callables = Callables(module.Functions, functionOffsets, functionLengths, 0, []);

        private static Callable[] Callables(IReadOnlyList<WebLingoFunction> functions, int[] offsets, int[] lengths, int first,
            Callable[] made)
        {
            var array = new Callable[functions.Count];
            Array.Copy(made, array, first);
            for (var i = first; i < array.Length; i++) array[i] = new Callable(functions[i], offsets[i], lengths[i]);
            return array;
        }

        /// <summary>
        /// The depth of the frame that runs, which <c>Run</c> writes where its own changes, and below which every frame of
        /// <see cref="_frames"/> runs, or waits for a call it made, or is null, its task holding it while it awaits.
        /// </summary>
        private int _depth;

        /// <summary>
        /// Copies all live register-stack values and frame roots into <paramref name="roots"/> for the heap's collector,
        /// clearing any dead register slots above the active top so normal returns do not need per-call register zeroing.
        /// </summary>
        public void CopyRoots(List<WebLingoValue> roots)
        {
            var callStack = _callStack;
            var frames = _frames;
            var maxTop = 0;
            for (var depth = 0; depth <= _depth && depth < callStack.Length; depth++)
            {
                ref var cf = ref callStack[depth];
                if (cf.Flags == 2)
                {
                    if (depth >= frames.Length || frames[depth] is not { } frame) continue;
                    if (frame.Closure0.Kind != WebLingoValueKind.Null) roots.Add(frame.Closure0);
                    if (frame.Closure1.Kind != WebLingoValueKind.Null) roots.Add(frame.Closure1);
                    if (frame.Closure2.Kind != WebLingoValueKind.Null) roots.Add(frame.Closure2);
                    if (frame.Closure3.Kind != WebLingoValueKind.Null) roots.Add(frame.Closure3);
                    if (frame.Constructed.Kind != WebLingoValueKind.Null) roots.Add(frame.Constructed);
                    var fEnd = frame.RegBase + frame.RegLength;
                    if (fEnd > maxTop) maxTop = fEnd;
                    continue;
                }
                if (cf.Closure0.Kind != WebLingoValueKind.Null) roots.Add(cf.Closure0);
                if (cf.Constructed.Kind != WebLingoValueKind.Null) roots.Add(cf.Constructed);
                var end = cf.RegBase + cf.RegLength;
                if (end > maxTop) maxTop = end;
            }
            var stack = _regStack;
            if (maxTop > stack.Length) maxTop = stack.Length;
            for (var i = 0; i < maxTop; i++)
            {
                var v = stack[i];
                if (v.Kind is not (WebLingoValueKind.Null or WebLingoValueKind.Boolean or WebLingoValueKind.Int64
                    or WebLingoValueKind.Binary64 or WebLingoValueKind.Missing or WebLingoValueKind.Builtin
                    or WebLingoValueKind.DateTime))
                {
                    roots.Add(v);
                }
            }
            if (_regHighWater > maxTop)
            {
                var clearEnd = Math.Min(_regHighWater, stack.Length);
                if (clearEnd > maxTop) Array.Clear(stack, maxTop, clearEnd - maxTop);
                _regHighWater = maxTop;
            }
            for (var i = 0; i < _hostRetained.Count; i++)
            {
                var v = _hostRetained[i];
                if (v.Kind != WebLingoValueKind.Null) roots.Add(v);
            }
        }

        private int _baseDepth;
        private bool _inRunLoop;
        private WebLingoValue _lastReturnValue;
        private readonly List<WebLingoValue> _hostRetained = [];
        private readonly List<int> _hostRetainedFree = [];
        private readonly List<int> _trampolineOffsets = [];
        private int _hostInvokeNesting;

        public int RetainHostValue(WebLingoValue value)
        {
            if (_hostRetainedFree.Count > 0)
            {
                var slot = _hostRetainedFree[^1];
                _hostRetainedFree.RemoveAt(_hostRetainedFree.Count - 1);
                _hostRetained[slot] = value;
                return slot;
            }
            var index = _hostRetained.Count;
            _hostRetained.Add(value);
            return index;
        }

        public WebLingoValue GetRetainedHostValue(int slot) =>
            (uint)slot < (uint)_hostRetained.Count ? _hostRetained[slot] : WebLingoValue.Null;

        public void ReleaseHostValue(int slot)
        {
            if ((uint)slot >= (uint)_hostRetained.Count) return;
            if (_hostRetained[slot].Kind == WebLingoValueKind.Null) return;
            _hostRetained[slot] = WebLingoValue.Null;
            _hostRetainedFree.Add(slot);
        }

        private bool IsAsyncCallee(WebLingoValue callee)
        {
            while (true)
            {
                if (callee.Kind == WebLingoValueKind.BoundMethod)
                {
                    (_, callee) = heap.GetBoundMethod(callee);
                    continue;
                }
                if (callee.Kind == WebLingoValueKind.Instance && heap.IsCallable(callee))
                {
                    callee = heap.Held(callee);
                    continue;
                }
                if (callee.Kind == WebLingoValueKind.Function)
                {
                    return _callables[heap.GetClosureFunctionFast(callee)].IsAsync;
                }
                return false;
            }
        }

        private int GetOrCreateTrampoline(int nesting)
        {
            while (_trampolineOffsets.Count <= nesting)
            {
                var offset = _allCode.Length;
                Array.Resize(ref _allCode, offset + 3);
                Array.Resize(ref _memberSites, _allCode.Length);
                _trampolineOffsets.Add(offset);
            }
            return _trampolineOffsets[nesting];
        }

        public WebLingoExecutionResult InvokeHostCallback(
            WebLingoValue callee,
            ReadOnlySpan<WebLingoValue> arguments,
            WebLingoExecutionContext callContext,
            string callName,
            out WebLingoValue returnValue)
        {
            returnValue = WebLingoValue.Null;
            var isCallable = callee.Kind is WebLingoValueKind.Function or WebLingoValueKind.BoundMethod or WebLingoValueKind.Builtin
                || (callee.Kind == WebLingoValueKind.Instance && heap.IsCallable(callee));
            if (!isCallable)
            {
                var err = NotAFunctionError(callee);
                return Failure(err.Code, err.Message, new WebLingoSourceSpan(0, 0));
            }

            var reentrant = _inRunLoop;
            var savedBaseDepth = _baseDepth;
            var savedDepth = _depth;
            var savedResuming = _resuming;
            var savedHasDebugger = _hasDebugger;
            var savedMaxCallDepth = _maxCallDepth;
            var savedPendingAction = _pendingAction;
            var savedSavedRemaining = _savedRemaining;
            var savedPendingReturnValue = _pendingReturnValue;
            var savedChunkEnd = _chunkEnd;
            var savedBudget = _budget;
            var savedNextCancelAt = _nextCancelAt;
            var savedExecuted = _executed;
            var savedThrown = _thrown;
            var savedThrownError = _thrownError;
            var savedOrigin = _origin;
            var savedReturned = _returned;
            var savedLastReturnValue = _lastReturnValue;
            var savedEnded = _ended;
            var savedWaits = _waits;
            var savedDrains = _drains;
            var savedStopDepth = _stopDepth;
            var savedLeft = _left;
            var savedCancelling = _cancelling;
            var savedGraceBudget = _graceBudget;
            var savedCleanupDeadline = _graceTime;
            var savedMain = _main[0];
            var savedContext = context;
            var savedOutput = heap.Output;
            var savedErrorOutput = heap.ErrorOutput;
            var savedScheduler = _scheduler;

            var baseDepth = reentrant ? savedDepth + 1 : 0;
            if (baseDepth >= callContext.Resources.MaxCallDepth)
            {
                var err = MaxCallDepthError(callContext.Resources.MaxCallDepth);
                return Failure(err.Code, err.Message, new WebLingoSourceSpan(0, 0));
            }

            var regCount = 2 + arguments.Length;
            if (regCount > callContext.Resources.MaxRegisters)
            {
                return Failure(WebLingoDiagnosticCodes.BudgetExceeded,
                    $"'{callName}' needs {regCount} registers; this execution allows {callContext.Resources.MaxRegisters}.",
                    new WebLingoSourceSpan(0, 0));
            }

            var regBase = reentrant ? _callStack[savedDepth].RegBase + _callStack[savedDepth].RegLength : 0;
            var neededRegs = regBase + regCount;
            if (_regStack.Length < neededRegs) GrowRegisters(neededRegs);
            if (_frames.Length <= baseDepth)
            {
                var nextLen = Math.Max(32, _frames.Length);
                while (nextLen <= baseDepth) nextLen *= 2;
                Array.Resize(ref _frames, nextLen);
                if (_callStack.Length < nextLen) Array.Resize(ref _callStack, nextLen);
            }

            var nesting = _hostInvokeNesting++;
            var trampOffset = GetOrCreateTrampoline(nesting);
            var isAsyncTopLevel = !reentrant && IsAsyncCallee(callee);
            var trampLen = isAsyncTopLevel ? 3 : 2;
            _allCode[trampOffset] = new WebLingoInstruction(WebLingoOpCode.Call, 0, 1, 2, arguments.Length);
            if (isAsyncTopLevel)
            {
                _allCode[trampOffset + 1] = new WebLingoInstruction(WebLingoOpCode.Await, 0, 0, 0);
                _allCode[trampOffset + 2] = new WebLingoInstruction(WebLingoOpCode.ReturnValue, 0, 0, 0);
            }
            else
            {
                _allCode[trampOffset + 1] = new WebLingoInstruction(WebLingoOpCode.ReturnValue, 0, 0, 0);
            }

            var savedBaseFrame = _frames[baseDepth];
            var savedBaseCallFrame = _callStack.Length > baseDepth ? _callStack[baseDepth] : default;

            try
            {
                context = callContext;
                heap.Output = callContext.Output;
                heap.ErrorOutput = callContext.ErrorOutput;
                if (!reentrant)
                {
                    if (_scheduler is not null)
                    {
                        _scheduler.FreeInternal();
                        _scheduler.Free();
                    }
                    _scheduler = new WebLingoScheduler(heap, callContext.Clock) { Suspends = callContext.Suspends };
                    heap.Scheduler = _scheduler;
                    savedScheduler = _scheduler;
                }

                _executed = 0;
                _cancelling = false;
                _graceBudget = 0;
                _graceTime = 0;
                _ended = null;
                _waits = false;
                _drains = false;
                _stopDepth = -1;
                _left = null;
                _thrown = WebLingoValue.Null;
                _thrownError = null;
                _origin = 0;
                _returned = WebLingoValue.Null;
                _lastReturnValue = WebLingoValue.Null;
                if (!reentrant) _main[0] = WebLingoValue.Null;

                var trampFunc = new WebLingoFunction(callName, regCount, 0, []);
                var trampFrame = new Frame
                {
                    Function = trampFunc,
                    CodeBase = trampOffset,
                    CodeLength = trampLen,
                    RegBase = regBase,
                    RegLength = regCount,
                    Pc = 0
                };
                _frames[baseDepth] = trampFrame;

                _regStack[regBase] = WebLingoValue.Null;
                _regStack[regBase + 1] = callee;
                for (var i = 0; i < arguments.Length; i++) _regStack[regBase + 2 + i] = arguments[i];
                if (neededRegs > _regHighWater) _regHighWater = neededRegs;

                if (isAsyncTopLevel && !TryStartMain(trampFrame))
                {
                    return _ended!;
                }
                WriteCallFrame(baseDepth, trampFrame, flags: 2);

                _baseDepth = baseDepth;
                _depth = baseDepth;
                _resuming = false;
                _inRunLoop = true;

                var result = RunLoop(baseDepth);
                if (!reentrant)
                {
                    while (result.Succeeded && GoesOn(result))
                    {
                        _resuming = true;
                        result = Run(resuming: true);
                    }
                }
                if (result.Succeeded)
                {
                    if (isAsyncTopLevel && _main[0].Kind == WebLingoValueKind.Task
                        && heap.GetTask(_main[0]) is { State: WebLingoTaskState.Done } doneTask)
                    {
                        returnValue = doneTask.Result;
                    }
                    else
                    {
                        returnValue = _lastReturnValue;
                    }
                }
                return result;
            }
            finally
            {
                _hostInvokeNesting--;
                var clearEnd = Math.Min(_regHighWater, _regStack.Length);
                if (clearEnd > regBase) Array.Clear(_regStack, regBase, clearEnd - regBase);
                _regHighWater = regBase;

                if (_frames.Length > baseDepth) _frames[baseDepth] = savedBaseFrame;
                if (_callStack.Length > baseDepth) _callStack[baseDepth] = savedBaseCallFrame;

                _inRunLoop = reentrant;
                _baseDepth = savedBaseDepth;
                _depth = savedDepth;
                _resuming = savedResuming;
                _hasDebugger = savedHasDebugger;
                _maxCallDepth = savedMaxCallDepth;
                _pendingAction = savedPendingAction;
                _savedRemaining = savedSavedRemaining;
                _pendingReturnValue = savedPendingReturnValue;
                _chunkEnd = savedChunkEnd;
                _budget = savedBudget;
                _nextCancelAt = savedNextCancelAt;
                _executed = savedExecuted;
                _thrown = savedThrown;
                _thrownError = savedThrownError;
                _origin = savedOrigin;
                _returned = savedReturned;
                _lastReturnValue = savedLastReturnValue;
                _ended = savedEnded;
                _waits = savedWaits;
                _drains = savedDrains;
                _stopDepth = savedStopDepth;
                _left = savedLeft;
                _cancelling = savedCancelling;
                _graceBudget = savedGraceBudget;
                _graceTime = savedCleanupDeadline;
                _main[0] = savedMain;
                context = savedContext;
                heap.Output = savedOutput;
                heap.ErrorOutput = savedErrorOutput;
                _scheduler = savedScheduler;
                heap.Scheduler = savedScheduler;
            }
        }

        /// <summary>The frames and parallel call-stack, twice as many, which <see cref="_frames"/> and <see cref="_callStack"/> then hold.</summary>
        private Frame[] Deeper(Frame[] frames)
        {
            var nextLen = frames.Length * 2;
            Array.Resize(ref frames, nextLen);
            if (_callStack.Length < nextLen) Array.Resize(ref _callStack, nextLen);
            return _frames = frames;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private Frame SyncFrames(int maxDepth)
        {
            if (_frames.Length <= maxDepth)
            {
                var nextLen = Math.Max(64, _frames.Length);
                while (nextLen <= maxDepth) nextLen *= 2;
                Array.Resize(ref _frames, nextLen);
                if (_callStack.Length < nextLen) Array.Resize(ref _callStack, nextLen);
            }
            for (var d = 0; d <= maxDepth; d++)
            {
                ref var cf = ref _callStack[d];
                var f = _frames[d] ??= new Frame();
                f.Pc = cf.Pc;
                if (cf.Flags == 2) continue;
                if (cf.FunctionIndex >= 0) f.Function = _callables[cf.FunctionIndex].Function;
                f.CodeBase = cf.CodeBase;
                f.CodeLength = cf.CodeLength;
                f.RegBase = cf.RegBase;
                f.RegLength = cf.RegLength;
                f.Pc = cf.Pc;
                f.ResultRegister = cf.ResultRegister;
                f.Closure0 = cf.Closure0;
                f.Constructed = cf.Constructed;
            }
            return _frames[maxDepth];
        }

        private void WriteCallFrame(int d, Frame f, byte flags, int funcIndex = -1)
        {
            if (_callStack.Length <= d)
            {
                var nextLen = Math.Max(64, _callStack.Length);
                while (nextLen <= d) nextLen *= 2;
                Array.Resize(ref _callStack, nextLen);
            }
            ref var cf = ref _callStack[d];
            cf.CodeBase = f.CodeBase;
            cf.CodeLength = f.CodeLength;
            cf.RegBase = f.RegBase;
            cf.RegLength = f.RegLength;
            cf.Pc = f.Pc;
            cf.ResultRegister = f.ResultRegister;
            cf.FunctionIndex = funcIndex;
            cf.Flags = flags;
            cf.Closure0 = f.Closure0;
            cf.Constructed = f.Constructed;
        }

        private WebLingoFunction CurrentFunction(int d)
        {
            var fi = _callStack[d].FunctionIndex;
            return fi >= 0 ? _callables[fi].Function : _frames[d].Function;
        }

        /// <summary>Grows the contiguous register stack to hold at least <paramref name="needed"/> slots.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private WebLingoValue[] GrowRegisters(int needed)
        {
            var size = _regStack.Length;
            while (size < needed) size *= 2;
            Array.Resize(ref _regStack, size);
            return _regStack;
        }

        /// <summary>
        /// Whether <c>Run</c> resumes a task the scheduler holds, which its loop's first look at its budget sees: a field,
        /// not a local, so that the loop keeps no register for what it reads once (implementation.md, "A VM's
        /// Dispatch Method Is Sensitive to Its Locals").
        /// </summary>
        private bool _resuming;
        private bool _hasDebugger;
        private int _maxCallDepth;
        private int _pendingAction;
        private int _savedRemaining;
        private WebLingoValue _pendingReturnValue;
        private long _chunkEnd;
        private long _budget;
        private long _nextCancelAt;
        private int _allCodeLen;
        private int _stackLen;
        private int _callStackLen;

        public WebLingoExecutionResult Run(bool resuming)
        {
            var depth = 0;
            Frame frame;
            if (resuming)
            {
                if (_stopDepth < 0)
                {
                    // It waited with nothing on the VM's stack: it goes on where the scheduler resumes a task (section 6.6).
                    frame = _resumeFrame ??= new Frame();
                    WriteCallFrame(0, frame, flags: 2);
                }
                else
                {
                    // Stopped by its debugger as at an await: it goes on where it stopped, once the debugger lets it.
                    if ((depth = GoesOn(_executed)) < 0) return _left!;
                    frame = _frames[depth];
                    for (var d = 0; d <= depth; d++)
                    {
                        if (_frames[d] is { } fd)
                        {
                            WriteCallFrame(d, fd, flags: 2);
                            var end = fd.RegBase + fd.RegLength;
                            if (end > _regHighWater) _regHighWater = end;
                        }
                    }
                    resuming = false;
                }
            }
            else
            {
                _frames = new Frame[32];
                _callStack = new CallFrame[32];
                frame = _frames[0] = new Frame
                {
                    Function = module.EntryPoint,
                    CodeBase = 0,
                    CodeLength = entryCodeLength,
                    RegBase = 0,
                    RegLength = module.EntryPoint.RegisterCount
                };
                WriteCallFrame(0, frame, flags: 2);
                _regHighWater = module.EntryPoint.RegisterCount;
                heap.AddRoots(_errorClass);
                heap.AddRoots(_objectClass);
                heap.AddRoots(_valueClasses);
                heap.AddRoots(_errorClasses);
                heap.AddRoots(_main);
                heap.AddRoots(_rest);
                heap.AddRoots(_made);
                heap.AddRoots(_operands); // A pending call's arguments, a module's values among them, until its frame holds them.
                _modules = new WebLingoModuleTable(module.Units.Count, heap);
                for (var i = 0; i < module.Units.Count; i++) _unitClosures.Add(WebLingoValue.Null);
                heap.AddRoots(_unitClosures);
                heap.AddRoots(_linked);
                _depth = 0;
                heap.ValueFrames = this;
                _scheduler = new WebLingoScheduler(heap, context.Clock) { Suspends = context.Suspends };
                heap.Scheduler = _scheduler;
                heap.Output = context.Output;
                heap.ValueClasses = _valueClasses;
                if (module.Parameters.Count > 0 && !TryGiveParameters(_regStack)) return _ended!;
                if (module.EntryPoint.IsAsync)
                {
                    if (!TryStartMain(frame)) return _ended!;
                    WriteCallFrame(0, frame, flags: 2);
                }
            }

            _resuming = resuming;
            _inRunLoop = true;
            try
            {
                return RunLoop(depth);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                                                  or IndexOutOfRangeException)
            {
                var failedFrame = SyncFrames(_depth);
                return Failure(WebLingoDiagnosticCodes.BytecodeVerificationFailure,
                    $"The bytecode is invalid: {exception.Message}", failedFrame.Function, failedFrame.Pc)
                    with { Instructions = _executed };
            }
            finally
            {
                _inRunLoop = false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private WebLingoRuntimeError NotAFunctionError(WebLingoValue value)
        {
            var what = Capitalized(WebLingoValueFormatter.Describe(value, heap));
            return new WebLingoRuntimeError(WebLingoDiagnosticCodes.NotAFunction, value.Kind == WebLingoValueKind.Class
                ? $"{what} is not a function: make an instance with 'new'."
                : $"{what} is not a function, and cannot be called.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private WebLingoRuntimeError NotAClassError(WebLingoValue value) =>
            new(WebLingoDiagnosticCodes.NotAFunction,
                $"{Capitalized(WebLingoValueFormatter.Describe(value, heap))} is not a class, and cannot be made with 'new'.");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private WebLingoRuntimeError UnknownOpcodeError(WebLingoOpCode op) =>
            new(WebLingoDiagnosticCodes.BytecodeVerificationFailure, $"The operation {(int)op} is unknown.");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private WebLingoRuntimeError MaxCallDepthError(int maxCallDepth) =>
            new(WebLingoDiagnosticCodes.BudgetExceeded,
                $"The calls nest more than {maxCallDepth} deep, which this execution allows.");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int CheckCancellationSlow(int depth, int pc, long executedNow)
        {
            var cancellation = context.Cancellation;
            if (cancellation is null || !cancellation.IsCancellationRequested)
                return 0;
            _callStack[depth].Pc = pc;
            var frame = SyncFrames(depth);
            return Cleans(_frames, frame, depth, pc, executedNow);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool DebugInstructionSlow(int depth, int pc, long executedNow)
        {
            _callStack[depth].Pc = pc;
            var frame = SyncFrames(depth);
            return DebugInstruction(Debugger!, _frames, frame, depth, pc, executedNow);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int CallBuiltinValueSlow(WebLingoValue callee, int argSource, int firstArgument, int argumentCount,
            WebLingoValue arg0, WebLingoValue arg1, WebLingoCalls? activeWork, int resultRegister,
            out WebLingoValue builtinResult, out WebLingoRuntimeError? error)
        {
            builtinResult = WebLingoValue.Null;
            var builtin = builtins[callee.Handle];
            if (builtin.Arity != argumentCount)
            {
                error = WrongArgumentCount(builtin.Name, builtin.Arity, argumentCount);
                return -1;
            }
            if (argSource == 2)
            {
                _operands[0] = arg0;
                _operands[1] = arg1;
            }
            var bArgs = argSource == 0 ? _regStack : argSource == 3 ? activeWork!.Values : _operands;
            var bFirst = argSource is 0 or 3 ? firstArgument : 0;
            if (heap.ToStringGiven && _texts[callee.Handle] && argumentCount == 1 && NeedsText(bArgs[bFirst]))
            {
                _text = new TextCall(new WebLingoTextBuilder(heap, bArgs[bFirst], false), builtin, resultRegister);
                error = null;
                return 1;
            }
            error = CallBuiltin(builtin, bArgs, bFirst, argumentCount, out builtinResult);
            return error is null ? 0 : -1;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryGatherRestSlow(WebLingoFunction function, int withThis, int argSource, int firstArgument,
            ref int argumentCount, WebLingoValue arg0, WebLingoValue arg1, WebLingoCalls? activeWork,
            out WebLingoRuntimeError? error)
        {
            if (!function.HasRest || argumentCount + withThis < function.ParameterCount)
            {
                error = WrongArgumentCountOf(function.Name, function.ParameterCount - withThis, function.OptionalCount,
                    function.HasRest, argumentCount);
                return false;
            }
            if (argSource == 2)
            {
                _operands[0] = arg0;
                _operands[1] = arg1;
            }
            var rArgs = argSource == 0 ? _regStack : argSource == 3 ? activeWork!.Values : _operands;
            var rFirst = argSource is 0 or 3 ? firstArgument : 0;
            if (!TryGatherRest(function, withThis, rArgs, rFirst, argumentCount, out error)) return false;
            argumentCount = function.ParameterCount - withThis;
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryCallNativeSlow(WebLingoFunction function, WebLingoValue self, int withThis, int argSource,
            int firstArgument, int argumentCount, WebLingoValue arg0, WebLingoValue arg1, WebLingoCalls? activeWork,
            int destIndex, WebLingoValue constructed, int depth, out WebLingoRuntimeError? error)
        {
            SyncFrames(depth);
            if (argSource == 2)
            {
                _operands[0] = arg0;
                _operands[1] = arg1;
            }
            var nArgs = argSource == 0 ? _regStack : argSource == 3 ? activeWork!.Values : _operands;
            var nFirst = argSource is 0 or 3 ? firstArgument : 0;
            return TryCallNative(function, self, withThis, nArgs, nFirst, argumentCount,
                _regStack, destIndex, constructed, _frames, depth, out error);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int BeginDisposeSlow(WebLingoValue resource, int argumentCount, WebLingoFunction? fn, int depth,
            out WebLingoValue firstCallee, out WebLingoRuntimeError? error)
        {
            SyncFrames(depth);
            firstCallee = WebLingoValue.Null;
            error = BeginDisposal(resource, argumentCount, fn, out var chain);
            if (error is not null) return -1;
            if (chain is null) return 0;
            if (_asyncDisposal && !heap.TryAllocateTask(out _newTask, out error)) return -1;
            if (depth + 1 == _frames.Length) Deeper(_frames);
            Disposing(_frames, depth + 1, chain, resource);
            firstCallee = chain[0];
            return 1;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int TryFindHandlerSlow(Frame frame, int depth, int pc, out int valReg, out int originReg, out int targetPc)
        {
            valReg = originReg = targetPc = 0;
            var handlers = frame.Function.Handlers;
            var found = _cancelling ? CleanupHandler(_frames, frame, depth, pc) : FindHandler(handlers, pc);
            if (found >= 0)
            {
                var handler = handlers[found];
                valReg = handler.Value;
                originReg = handler.Origin;
                targetPc = handler.Target;
            }
            return found;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private unsafe WebLingoExecutionResult RunLoop(int depth)
        {
            ref var initCf = ref _callStack[depth];
            var codeBase = initCf.CodeBase;
            var codeLength = initCf.CodeLength;
            var regBase = initCf.RegBase;
            var currentClosure = initCf.Closure0;
            var pc = initCf.Pc; // 0 but where its debugger stopped it.
            _hasDebugger = Debugger is not null;
            _maxCallDepth = context.Resources.MaxCallDepth;
            _chunkEnd = _executed;
            var remaining = 0;
            _nextCancelAt = _chunkEnd;
            _budget = WithQuantum(context.InstructionBudget, _chunkEnd);
            _pendingAction = 0; // 0 = loop, 1 = failed, 2 = throwing
            _savedRemaining = 0;
            _pendingReturnValue = WebLingoValue.Null;
            WebLingoRuntimeError? error = null;
            var callee = WebLingoValue.Null;
            var self = WebLingoValue.Null;
            var argSource = 0;
            var firstArgument = 0;
            var argumentCount = 0;
            var arg0 = WebLingoValue.Null;
            var arg1 = WebLingoValue.Null;
            WebLingoCalls? activeWork = null;
            var resultRegister = 0;
            var constructed = WebLingoValue.Null;
            var cmpFlag = false;
        repin:
            _allCodeLen = _allCode.Length;
            _stackLen = _regStack.Length;
            _callStackLen = _callStack.Length;
#if NATIVE_CSHARP
            var tExactBudget = _budget < long.MaxValue;
            _tHeap = heap;
            void** tTable = stackalloc void*[OpTableSize];
            InitThreadedTable(tTable);
#endif
            fixed (WebLingoInstruction* allCodePtr = _allCode)
            fixed (WebLingoValue* stackPtr = _regStack)
            fixed (WebLingoValue* constPtr = constants)
            fixed (MemberSite* sitesPtr = _memberSites)
            fixed (CallFrame* callPtr = _callStack)
#if NATIVE_CSHARP
            fixed (FastDiv* fastDivsPtr = _fastDivs)
            fixed (WebLingoMember* nameMembersPtr = nameMembers)
            fixed (int* nameIdsPtr = nameIds)
#endif
            {
                var codePtr = allCodePtr + codeBase;
                var regPtr = stackPtr + regBase;
                while (true)
                {
                    if (remaining <= 0)
                    {
                        if (_pendingAction != 0)
                        {
                            var action = _pendingAction;
                            _pendingAction = 0;
                            remaining = _savedRemaining;
                            if (action == 1) goto failed;
                            goto throwing;
                        }
                        var executedNow = _chunkEnd - remaining;
                        if (_resuming)
                        {
                            _resuming = false;
                            goto schedule;
                        }
                        if (executedNow >= _budget) return BudgetPassed(pc, executedNow);
                        if (executedNow >= _nextCancelAt)
                        {
                            _nextCancelAt = (executedNow / CancellationInterval + 1) * CancellationInterval;
                            var cleans = CheckCancellationSlow(depth, pc, executedNow);
                            if (cleans < 0) return _left!;
                            if (cleans > 0)
                            {
                                _budget = _graceBudget;
                                goto throwing;
                            }
                        }
                        if (_hasDebugger)
                        {
                            if (DebugInstructionSlow(depth, pc, executedNow)) return _left!;
                            _chunkEnd = executedNow + 1;
                            remaining = 1;
                        }
                        else
                        {
                            var toBudget = _budget - executedNow;
                            var toCancel = _nextCancelAt - executedNow;
                            var slice = (int)(toBudget < toCancel ? toBudget : toCancel);
                            _chunkEnd = executedNow + slice;
                            remaining = slice;
                        }
                    }
#if NATIVE_CSHARP
                    if (!_hasDebugger && (!tExactBudget || remaining > codeLength))
                    {
                        _tAllCodePtr = allCodePtr;
                        _tStackPtr = stackPtr;
                        _tSitesPtr = sitesPtr;
                        _tCallPtr = callPtr;
                        _tFastDivsPtr = fastDivsPtr;
                        _tNameMembersPtr = nameMembersPtr;
                        _tNameIdsPtr = nameIdsPtr;
                        _tCodeBase = codeBase;
                        _tCodeLength = codeLength;
                        _tRegBase = regBase;
                        _tClosure = currentClosure;
                        _tExactBudget = tExactBudget;
                        _tMinRem = tExactBudget ? codeLength : 0;
                        EnterThreaded(this, codePtr, regPtr, constPtr, pc, remaining, tTable);
                        pc = _tPc;
                        remaining = _tRemaining;
                        depth = _depth;
                        codeBase = _tCodeBase;
                        codeLength = _tCodeLength;
                        regBase = _tRegBase;
                        currentClosure = _tClosure;
                        codePtr = allCodePtr + codeBase;
                        regPtr = stackPtr + regBase;
                        if (remaining <= 0) continue;
                    }
#endif
                    remaining--;

                    ref readonly var ins = ref codePtr[pc];
                    switch (ins.OpCode)
                        {
                            case WebLingoOpCode.LoadConstant:
                                regPtr[ins.A] = constPtr[ins.B];
                                pc++;
                                continue;
                            case WebLingoOpCode.Move:
                                regPtr[ins.A] = regPtr[ins.B];
                                pc++;
                                continue;
                            case WebLingoOpCode.Negate:
                            {
                                if (!WebLingoOperators.TryNegate(regPtr[ins.B], heap, out var negated, out error)) break;
                                regPtr[ins.A] = negated;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.Plus:
                            {
                                if (!WebLingoOperators.TryPlus(regPtr[ins.B], heap, out var same, out error)) break;
                                regPtr[ins.A] = same;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.Add:
                            {
                                var left = regPtr[ins.B];
                                var right = regPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    var a = left.AsInt64;
                                    var b = right.AsInt64;
                                    var sum = unchecked(a + b);
                                    if (((a ^ sum) & (b ^ sum)) >= 0)
                                    {
                                        regPtr[ins.A] = WebLingoValue.FromInt64(sum);
                                        pc++;
                                        continue;
                                    }
                                }
                                else if (left.Kind == WebLingoValueKind.String && right.Kind == WebLingoValueKind.String)
                                {
                                    if (!heap.TryAllocateStringConcat(left, right, out var concatRes, out error)) break;
                                    regPtr[ins.A] = concatRes;
                                    pc++;
                                    continue;
                                }
                                if (!Arithmetic(WebLingoOpCode.Add, _regStack, regBase, ins, right, out error)) break;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.Subtract:
                            {
                                var left = regPtr[ins.B];
                                var right = regPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    var a = left.AsInt64;
                                    var b = right.AsInt64;
                                    var diff = unchecked(a - b);
                                    if (((a ^ b) & (a ^ diff)) >= 0)
                                    {
                                        regPtr[ins.A] = WebLingoValue.FromInt64(diff);
                                        pc++;
                                        continue;
                                    }
                                }
                                if (!Arithmetic(WebLingoOpCode.Subtract, _regStack, regBase, ins, right, out error)) break;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.Multiply:
                            {
                                var left = regPtr[ins.B];
                                var right = regPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    var high = Math.BigMul(left.AsInt64, right.AsInt64, out var low);
                                    if (high == low >> 63)
                                    {
                                        regPtr[ins.A] = WebLingoValue.FromInt64(low);
                                        pc++;
                                        continue;
                                    }
                                }
                                if (!Arithmetic(WebLingoOpCode.Multiply, _regStack, regBase, ins, right, out error)) break;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.Divide:
                                if (!Arithmetic(WebLingoOpCode.Divide, _regStack, regBase, ins, regPtr[ins.C], out error)) break;
                                pc++;
                                continue;
                            case WebLingoOpCode.Remainder:
                            {
                                var left = regPtr[ins.B];
                                var right = regPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    var b = right.AsInt64;
                                    if (b is not (0 or -1))
                                    {
                                        regPtr[ins.A] = WebLingoValue.FromInt64(left.AsInt64 % b);
                                        pc++;
                                        continue;
                                    }
                                }
                                if (!Arithmetic(WebLingoOpCode.Remainder, _regStack, regBase, ins, right, out error)) break;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.IntegerDivide:
                                if (!IntegerDivide(_regStack, regBase, ins, out error)) break;
                                pc++;
                                continue;
                            case WebLingoOpCode.Equal:
                            {
                                var left = regPtr[ins.B];
                                var right = regPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    cmpFlag = left.AsInt64 == right.AsInt64;
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(cmpFlag);
                                    goto compared;
                                }
                                if (!Compare(WebLingoOpCode.Equal, _regStack, regBase, ins, right, out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.NotEqual:
                            {
                                var left = regPtr[ins.B];
                                var right = regPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    cmpFlag = left.AsInt64 != right.AsInt64;
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(cmpFlag);
                                    goto compared;
                                }
                                if (!Compare(WebLingoOpCode.NotEqual, _regStack, regBase, ins, right, out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.Less:
                            {
                                var left = regPtr[ins.B];
                                var right = regPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    cmpFlag = left.AsInt64 < right.AsInt64;
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(cmpFlag);
                                    goto compared;
                                }
                                if (!Compare(WebLingoOpCode.Less, _regStack, regBase, ins, right, out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.LessOrEqual:
                            {
                                var left = regPtr[ins.B];
                                var right = regPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    cmpFlag = left.AsInt64 <= right.AsInt64;
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(cmpFlag);
                                    goto compared;
                                }
                                if (!Compare(WebLingoOpCode.LessOrEqual, _regStack, regBase, ins, right, out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.Greater:
                            {
                                var left = regPtr[ins.B];
                                var right = regPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    cmpFlag = left.AsInt64 > right.AsInt64;
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(cmpFlag);
                                    goto compared;
                                }
                                if (!Compare(WebLingoOpCode.Greater, _regStack, regBase, ins, right, out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.GreaterOrEqual:
                            {
                                var left = regPtr[ins.B];
                                var right = regPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    cmpFlag = left.AsInt64 >= right.AsInt64;
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(cmpFlag);
                                    goto compared;
                                }
                                if (!Compare(WebLingoOpCode.GreaterOrEqual, _regStack, regBase, ins, right, out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.AddConstant:
                            {
                                var left = regPtr[ins.B];
                                var right = constPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    var a = left.AsInt64;
                                    var b = right.AsInt64;
                                    var sum = unchecked(a + b);
                                    if (((a ^ sum) & (b ^ sum)) >= 0)
                                    {
                                        regPtr[ins.A] = WebLingoValue.FromInt64(sum);
                                        pc++;
                                        continue;
                                    }
                                }
                                else if (left.Kind == WebLingoValueKind.String && right.Kind == WebLingoValueKind.String)
                                {
                                    if (!heap.TryAllocateStringConcat(left, right, out var concatRes, out error)) break;
                                    regPtr[ins.A] = concatRes;
                                    pc++;
                                    continue;
                                }
                                if (!Arithmetic(WebLingoOpCode.Add, _regStack, regBase, ins, right, out error)) break;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.SubtractConstant:
                            {
                                var left = regPtr[ins.B];
                                var right = constPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    var a = left.AsInt64;
                                    var b = right.AsInt64;
                                    var diff = unchecked(a - b);
                                    if (((a ^ b) & (a ^ diff)) >= 0)
                                    {
                                        regPtr[ins.A] = WebLingoValue.FromInt64(diff);
                                        pc++;
                                        continue;
                                    }
                                }
                                if (!Arithmetic(WebLingoOpCode.Subtract, _regStack, regBase, ins, right, out error)) break;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.MultiplyConstant:
                            {
                                var left = regPtr[ins.B];
                                var right = constPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    var high = Math.BigMul(left.AsInt64, right.AsInt64, out var low);
                                    if (high == low >> 63)
                                    {
                                        regPtr[ins.A] = WebLingoValue.FromInt64(low);
                                        pc++;
                                        continue;
                                    }
                                }
                                if (!Arithmetic(WebLingoOpCode.Multiply, _regStack, regBase, ins, right, out error)) break;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.RemainderConstant:
                            {
                                var left = regPtr[ins.B];
                                if (left.Kind == WebLingoValueKind.Int64)
                                {
                                    var a = left.AsInt64;
                                    if (a >= 0)
                                    {
                                        var fd = _fastDivs[ins.C];
                                        if (fd.Divisor > 0)
                                        {
                                            long rem;
                                            if (fd.Magic == 0)
                                            {
                                                rem = a & (fd.Divisor - 1);
                                            }
                                            else
                                            {
                                                var q = Math.BigMul((ulong)a, fd.Magic, out _) >> fd.Shift;
                                                rem = a - (long)q * fd.Divisor;
                                            }
                                            regPtr[ins.A] = WebLingoValue.FromInt64(rem);
                                            pc++;
                                            continue;
                                        }
                                    }
                                    var rightInt = constPtr[ins.C];
                                    if (rightInt.Kind == WebLingoValueKind.Int64)
                                    {
                                        var b = rightInt.AsInt64;
                                        if (b is not (0 or -1))
                                        {
                                            regPtr[ins.A] = WebLingoValue.FromInt64(a % b);
                                            pc++;
                                            continue;
                                        }
                                    }
                                }
                                if (!Arithmetic(WebLingoOpCode.Remainder, _regStack, regBase, ins, constPtr[ins.C], out error)) break;
                                pc++;
                                continue;
                            }
                            case OpForStepLessConst:
                            {
                                var idx = regPtr[ins.A];
                                if (idx.Kind == WebLingoValueKind.Int64 && remaining >= 2)
                                {
                                    var a = idx.AsInt64;
                                    var step = constPtr[ins.B].AsInt64;
                                    var next = unchecked(a + step);
                                    if (((a ^ next) & (step ^ next)) >= 0)
                                    {
                                        regPtr[ins.A] = WebLingoValue.FromInt64(next);
                                        remaining -= 2;
                                        pc = next < constPtr[ins.C].AsInt64 ? ins.D : pc + 3;
                                        continue;
                                    }
                                }
                                var origAdd = new WebLingoInstruction(WebLingoOpCode.AddConstant, ins.A, ins.A, ins.B);
                                if (!Arithmetic(WebLingoOpCode.Add, _regStack, regBase, origAdd, constPtr[ins.B], out error)) break;
                                pc++;
                                continue;
                            }
                            case OpForStepLessArrayLen:
                            {
                                var idx = regPtr[ins.A];
                                var arr = regPtr[ins.B];
                                if (idx.Kind == WebLingoValueKind.Int64 && arr.Kind == WebLingoValueKind.Array
                                    && !arr.HasClass && !heap.Extended && remaining >= 3)
                                {
                                    var a = idx.AsInt64;
                                    var step = constPtr[ins.C].AsInt64;
                                    var next = unchecked(a + step);
                                    if (((a ^ next) & (step ^ next)) >= 0)
                                    {
                                        regPtr[ins.A] = WebLingoValue.FromInt64(next);
                                        remaining -= 3;
                                        pc = next < heap.ArrayCountFast(arr) ? ins.D : pc + 4;
                                        continue;
                                    }
                                }
                                var origAdd = new WebLingoInstruction(WebLingoOpCode.AddConstant, ins.A, ins.A, ins.C);
                                if (!Arithmetic(WebLingoOpCode.Add, _regStack, regBase, origAdd, constPtr[ins.C], out error)) break;
                                pc++;
                                continue;
                            }
                            case OpRemConstEqZeroJumpIfFalse:
                            {
                                var left = regPtr[ins.B];
                                if (left.Kind == WebLingoValueKind.Int64 && remaining >= 2)
                                {
                                    var a = left.AsInt64;
                                    if (a >= 0)
                                    {
                                        var fd = _fastDivs[ins.C];
                                        if (fd.Divisor > 0)
                                        {
                                            long rem;
                                            if (fd.Magic == 0)
                                            {
                                                rem = a & (fd.Divisor - 1);
                                            }
                                            else
                                            {
                                                var q = Math.BigMul((ulong)a, fd.Magic, out _) >> fd.Shift;
                                                rem = a - (long)q * fd.Divisor;
                                            }
                                            remaining -= 2;
                                            pc = rem == 0 ? pc + 3 : ins.D;
                                            continue;
                                        }
                                    }
                                }
                                var origRem = new WebLingoInstruction(WebLingoOpCode.RemainderConstant, ins.A, ins.B, ins.C);
                                if (!Arithmetic(WebLingoOpCode.Remainder, _regStack, regBase, origRem, constPtr[ins.C], out error)) break;
                                pc++;
                                continue;
                            }
                            case OpEqualConstJumpIfFalse:
                            {
                                var left = regPtr[ins.B];
                                if (left.Kind == WebLingoValueKind.Int64 && remaining >= 1)
                                {
                                    remaining--;
                                    pc = left.AsInt64 == constPtr[ins.C].AsInt64 ? pc + 2 : ins.D;
                                    continue;
                                }
                                if (!Compare(WebLingoOpCode.Equal, _regStack, regBase, ins, constPtr[ins.C], out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case OpLessConstJumpIfFalse:
                            {
                                var left = regPtr[ins.B];
                                if (left.Kind == WebLingoValueKind.Int64 && remaining >= 1)
                                {
                                    remaining--;
                                    pc = left.AsInt64 < constPtr[ins.C].AsInt64 ? pc + 2 : ins.D;
                                    continue;
                                }
                                if (!Compare(WebLingoOpCode.Less, _regStack, regBase, ins, constPtr[ins.C], out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case OpLessConstJumpIfTrue:
                            {
                                var left = regPtr[ins.B];
                                if (left.Kind == WebLingoValueKind.Int64 && remaining >= 1)
                                {
                                    remaining--;
                                    pc = left.AsInt64 < constPtr[ins.C].AsInt64 ? ins.D : pc + 2;
                                    continue;
                                }
                                if (!Compare(WebLingoOpCode.Less, _regStack, regBase, ins, constPtr[ins.C], out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.EqualConstant:
                            {
                                var left = regPtr[ins.B];
                                var right = constPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    cmpFlag = left.AsInt64 == right.AsInt64;
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(cmpFlag);
                                    goto compared;
                                }
                                if (!Compare(WebLingoOpCode.Equal, _regStack, regBase, ins, right, out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.NotEqualConstant:
                            {
                                var left = regPtr[ins.B];
                                var right = constPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    cmpFlag = left.AsInt64 != right.AsInt64;
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(cmpFlag);
                                    goto compared;
                                }
                                if (!Compare(WebLingoOpCode.NotEqual, _regStack, regBase, ins, right, out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.LessConstant:
                            {
                                var left = regPtr[ins.B];
                                var right = constPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    cmpFlag = left.AsInt64 < right.AsInt64;
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(cmpFlag);
                                    goto compared;
                                }
                                if (!Compare(WebLingoOpCode.Less, _regStack, regBase, ins, right, out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.LessOrEqualConstant:
                            {
                                var left = regPtr[ins.B];
                                var right = constPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    cmpFlag = left.AsInt64 <= right.AsInt64;
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(cmpFlag);
                                    goto compared;
                                }
                                if (!Compare(WebLingoOpCode.LessOrEqual, _regStack, regBase, ins, right, out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.GreaterConstant:
                            {
                                var left = regPtr[ins.B];
                                var right = constPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    cmpFlag = left.AsInt64 > right.AsInt64;
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(cmpFlag);
                                    goto compared;
                                }
                                if (!Compare(WebLingoOpCode.Greater, _regStack, regBase, ins, right, out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.GreaterOrEqualConstant:
                            {
                                var left = regPtr[ins.B];
                                var right = constPtr[ins.C];
                                if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
                                {
                                    cmpFlag = left.AsInt64 >= right.AsInt64;
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(cmpFlag);
                                    goto compared;
                                }
                                if (!Compare(WebLingoOpCode.GreaterOrEqual, _regStack, regBase, ins, right, out error)) break;
                                cmpFlag = regPtr[ins.A].AsBoolean;
                                goto compared;
                            }
                            case WebLingoOpCode.LoadNull:
                                regPtr[ins.A] = WebLingoValue.Null;
                                pc++;
                                continue;
                            case WebLingoOpCode.LoadBoolean:
                                regPtr[ins.A] = WebLingoValue.FromBoolean(ins.B != 0);
                                pc++;
                                continue;
                            case WebLingoOpCode.Not:
                            {
                                if (!WebLingoOperators.TryNot(heap.Held(regPtr[ins.B]), out var not, out error)) break;
                                regPtr[ins.A] = not;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.JumpIfFalse:
                            {
                                var condition = regPtr[ins.A];
                                if (condition.Kind != WebLingoValueKind.Boolean)
                                {
                                    condition = heap.Held(condition);
                                    if (condition.Kind != WebLingoValueKind.Boolean)
                                    {
                                        error = WebLingoOperators.CheckBoolean(condition, "A condition");
                                        break;
                                    }
                                }
                                pc = condition.AsBoolean ? pc + 1 : ins.B;
                                continue;
                            }
                            case WebLingoOpCode.JumpIfGiven:
                            {
                                var parameter = regPtr[ins.A];
                                if (parameter.Kind == WebLingoValueKind.Cell) heap.TryReadCell(parameter, out parameter);
                                pc = parameter.Kind == WebLingoValueKind.Missing ? pc + 1 : ins.B;
                                continue;
                            }
                            case WebLingoOpCode.JumpIfTrue:
                            {
                                var condition = regPtr[ins.A];
                                if (condition.Kind != WebLingoValueKind.Boolean)
                                {
                                    condition = heap.Held(condition);
                                    if (condition.Kind != WebLingoValueKind.Boolean)
                                    {
                                        error = WebLingoOperators.CheckBoolean(condition, "A condition");
                                        break;
                                    }
                                }
                                pc = condition.AsBoolean ? ins.B : pc + 1;
                                continue;
                            }
                            case WebLingoOpCode.CheckBoolean:
                                if (regPtr[ins.A].Kind != WebLingoValueKind.Boolean && heap.Held(regPtr[ins.A]).Kind != WebLingoValueKind.Boolean)
                                {
                                    error = WebLingoOperators.CheckBoolean(heap.Held(regPtr[ins.A]), "'&&' and '||' need Booleans:");
                                    break;
                                }
                                pc++;
                                continue;
                            case WebLingoOpCode.Jump:
                                pc = ins.A;
                                continue;
                            case WebLingoOpCode.NewCell:
                            {
                                if (!heap.TryAllocateCell(WebLingoValue.Null, false, out var newCell, out error)) break;
                                regPtr[ins.A] = newCell;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.TakeRest:
                            {
                                if (!TryTakeRest(out var restArr, out error)) break;
                                regPtr[ins.A] = restArr;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.BoxRegister:
                            {
                                if (!heap.TryAllocateCell(regPtr[ins.A], true, out var boxed, out error)) break;
                                regPtr[ins.A] = boxed;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.CopyCell:
                            {
                                var hasValue = heap.TryReadCell(regPtr[ins.A], out var held);
                                if (!heap.TryAllocateCell(held, hasValue, out var copy, out error)) break;
                                regPtr[ins.A] = copy;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.LoadCell:
                            {
                                error = ReadCell(regPtr[ins.B], CurrentFunction(depth), ins.B, out var cellVal);
                                if (error is not null) break;
                                regPtr[ins.A] = cellVal;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.StoreCell:
                                heap.WriteCell(regPtr[ins.A], regPtr[ins.B]);
                                pc++;
                                continue;
                            case WebLingoOpCode.LoadCapture:
                            {
                                if (!heap.TryReadClosureCellFast(currentClosure, ins.B, out var capVal))
                                {
                                    error = ReadBeforeInitializationError(null, ins.B);
                                    break;
                                }
                                regPtr[ins.A] = capVal;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.StoreCapture:
                                heap.WriteClosureCellFast(currentClosure, ins.A, regPtr[ins.B]);
                                pc++;
                                continue;
                            case WebLingoOpCode.MakeClosure:
                            {
                                if (!TryMakeClosure(ins.B, _regStack, regBase, currentClosure, out var closure, out error)) break;
                                regPtr[ins.A] = closure;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.LoadBuiltin:
                                regPtr[ins.A] = WebLingoValue.FromHandle(WebLingoValueKind.Builtin, ins.B);
                                pc++;
                                continue;
                            case WebLingoOpCode.CallBuiltin:
                                if (heap.ToStringGiven && _texts[ins.B] && ins.D == 1 && NeedsText(regPtr[ins.C]))
                                {
                                    _text = new TextCall(new WebLingoTextBuilder(heap, regPtr[ins.C], false), builtins[ins.B], ins.A);
                                    goto text;
                                }
                                error = CallBuiltin(builtins[ins.B], _regStack, regBase, ins);
                                if (_regStack.Length != _stackLen || _callStack.Length != _callStackLen || _allCode.Length != _allCodeLen)
                                {
                                    if (error is not null)
                                    {
                                        _pendingAction = 1;
                                        _savedRemaining = remaining;
                                        remaining = 0;
                                    }
                                    else pc++;
                                    goto repin;
                                }
                                if (error is not null) break;
                                pc++;
                                continue;
                            case WebLingoOpCode.CallSpread:
                            {
                                var spFrame = SyncFrames(depth);
                                if (!TrySpread(spFrame, in ins, out error))
                                {
                                    if (error is null)
                                    {
                                        _callStack[depth].RegLength = spFrame.RegLength;
                                        if (regBase + spFrame.RegLength > _regHighWater) _regHighWater = regBase + spFrame.RegLength;
                                        remaining++;
                                        goto repin;
                                    }
                                    break;
                                }
                                _callStack[depth].RegLength = spFrame.RegLength;
                                if (regBase + spFrame.RegLength > _regHighWater) _regHighWater = regBase + spFrame.RegLength;
                                ins = ref _spread[0];
                                goto case WebLingoOpCode.Call;
                            }
                            case WebLingoOpCode.NewSpread:
                            {
                                var spFrame = SyncFrames(depth);
                                if (!TrySpread(spFrame, in ins, out error))
                                {
                                    if (error is null)
                                    {
                                        _callStack[depth].RegLength = spFrame.RegLength;
                                        if (regBase + spFrame.RegLength > _regHighWater) _regHighWater = regBase + spFrame.RegLength;
                                        remaining++;
                                        goto repin;
                                    }
                                    break;
                                }
                                _callStack[depth].RegLength = spFrame.RegLength;
                                if (regBase + spFrame.RegLength > _regHighWater) _regHighWater = regBase + spFrame.RegLength;
                                ins = ref _spread[0];
                                goto case WebLingoOpCode.New;
                            }
                            case WebLingoOpCode.CallMethodSpread:
                            {
                                var spFrame = SyncFrames(depth);
                                if (!TrySpread(spFrame, in ins, out error))
                                {
                                    if (error is null)
                                    {
                                        _callStack[depth].RegLength = spFrame.RegLength;
                                        if (regBase + spFrame.RegLength > _regHighWater) _regHighWater = regBase + spFrame.RegLength;
                                        remaining++;
                                        goto repin;
                                    }
                                    break;
                                }
                                _callStack[depth].RegLength = spFrame.RegLength;
                                if (regBase + spFrame.RegLength > _regHighWater) _regHighWater = regBase + spFrame.RegLength;
                                ins = ref _spread[0];
                                goto case WebLingoOpCode.CallMethod;
                            }
                            case WebLingoOpCode.Call:
                            {
                                callee = regPtr[ins.B];
                                if (!_hasDebugger && callee.Kind == WebLingoValueKind.Function)
                                {
                                    var funcIndex = heap.GetClosureFunctionFast(callee);
                                    var callable = _callables[funcIndex];
                                    if (callable.FastCallArity == ins.D)
                                    {
                                        var nextDepth = depth + 1;
                                        var nextBase = regBase + callPtr[depth].RegLength;
                                        var nextEnd = nextBase + callable.RegisterCount;
                                        if (nextDepth < _callStackLen && nextDepth < _maxCallDepth && nextEnd <= _stackLen)
                                        {
                                            callPtr[depth].Pc = pc + 1;
                                            _depth = depth = nextDepth;
                                            var cf = callPtr + nextDepth;
                                            cf->CodeBase = codeBase = callable.CodeOffset;
                                            cf->CodeLength = codeLength = callable.CodeLength;
                                            cf->RegBase = regBase = nextBase;
                                            cf->RegLength = callable.RegisterCount;
                                            cf->ResultRegister = ins.A;
                                            cf->FunctionIndex = funcIndex;
                                            cf->Flags = 0;
                                            cf->Closure0 = currentClosure = callee;
                                            cf->Constructed = WebLingoValue.Null;
                                            if (nextEnd > _regHighWater) _regHighWater = nextEnd;
                                            var dstPtr = stackPtr + nextBase;
                                            var srcPtr = regPtr + ins.C;
                                            for (var i = 0; i < ins.D; i++) dstPtr[i] = srcPtr[i];
                                            if (callable.NeedsZeroLocals)
                                            {
                                                for (var i = ins.D; i < callable.RegisterCount; i++) dstPtr[i] = default;
                                            }
                                            codePtr = allCodePtr + codeBase;
                                            regPtr = dstPtr;
                                            pc = 0;
                                            continue;
                                        }
                                    }
                                }
                                self = WebLingoValue.Missing;
                                argSource = 0;
                                firstArgument = regBase + ins.C;
                                argumentCount = ins.D;
                                resultRegister = ins.A;
                                constructed = WebLingoValue.Null;
                                goto call;
                            }
                            case WebLingoOpCode.GetMember:
                            {
                                var target = regPtr[ins.B];
                                if (target.Kind == WebLingoValueKind.Instance)
                                {
                                    var siteIdx = codeBase + pc;
                                    ref readonly var site = ref sitesPtr[siteIdx];
                                    if (site.Kind == 1 && heap.TryGetPlaceOfById(target, site.DefinitionId, site.Slot, out var cachedField))
                                    {
                                        regPtr[ins.A] = cachedField;
                                        pc++;
                                        continue;
                                    }
                                    if (!TryGetInstanceMemberMiss(CurrentFunction(depth), pc, siteIdx, target, ins.C, ins.D != 0, out var instMember, out error))
                                    {
                                        PendAccessor(error, instMember, target, default, ins.A);
                                        break;
                                    }
                                    regPtr[ins.A] = instMember;
                                    pc++;
                                    continue;
                                }
                                var memberId = nameMembers[ins.C];
                                if (memberId == WebLingoMember.Length && !heap.Extended && !target.HasClass)
                                {
                                    if (target.Kind == WebLingoValueKind.String)
                                    {
                                        regPtr[ins.A] = WebLingoValue.FromInt64(heap.ScalarCountFast(target));
                                        pc++;
                                        continue;
                                    }
                                    if (target.Kind == WebLingoValueKind.Array)
                                    {
                                        regPtr[ins.A] = WebLingoValue.FromInt64(heap.ArrayCountFast(target));
                                        pc++;
                                        continue;
                                    }
                                    if (target.Kind == WebLingoValueKind.Map)
                                    {
                                        regPtr[ins.A] = WebLingoValue.FromInt64(heap.MapCountFast(target));
                                        pc++;
                                        continue;
                                    }
                                }
                                if (!WebLingoMembers.TryGet(target, memberId, nameTexts[ins.C], heap, ins.D != 0, out var member, out error))
                                {
                                    PendAccessor(error, member, target, default, ins.A);
                                    break;
                                }
                                regPtr[ins.A] = member;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.SetMember:
                            {
                                var target = regPtr[ins.A];
                                if (target.Kind == WebLingoValueKind.Instance)
                                {
                                    var siteIdx = codeBase + pc;
                                    ref readonly var site = ref sitesPtr[siteIdx];
                                    if (site.Kind == 1 && heap.TrySetPlaceOfById(target, site.DefinitionId, site.Slot, regPtr[ins.C]))
                                    {
                                        pc++;
                                        continue;
                                    }
                                    if (!TrySetInstanceMemberMiss(CurrentFunction(depth), pc, siteIdx, target, ins.B, regPtr[ins.C], out error, out callee))
                                    {
                                        PendAccessor(error, callee, target, regPtr[ins.C], ins.C);
                                        break;
                                    }
                                    pc++;
                                    continue;
                                }
                                if (!WebLingoMembers.TrySet(target, nameTexts[ins.B], regPtr[ins.C], heap, out error, out callee))
                                {
                                    PendAccessor(error, callee, target, regPtr[ins.C], ins.C);
                                    break;
                                }
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.CallMethod:
                            {
                                var target = regPtr[ins.C];
                                if (target.Kind == WebLingoValueKind.Instance)
                                {
                                    var siteIdx = codeBase + pc;
                                    ref readonly var site = ref sitesPtr[siteIdx];
                                    bool isMethod;
                                    if (site.Kind == 2 && heap.TryGetDeclaredMethodById(target, site.DefinitionId, site.Depth, site.Slot, out callee))
                                    {
                                        if (!_hasDebugger && nameMembers[ins.B] != WebLingoMember.Dispose && callee.Kind == WebLingoValueKind.Function)
                                        {
                                            var funcIndex = heap.GetClosureFunctionFast(callee);
                                            var callable = _callables[funcIndex];
                                            if (callable.FastMethodArity == ins.D)
                                            {
                                                var nextDepth = depth + 1;
                                                var nextBase = regBase + callPtr[depth].RegLength;
                                                var nextEnd = nextBase + callable.RegisterCount;
                                                if (nextDepth < _callStackLen && nextDepth < _maxCallDepth && nextEnd <= _stackLen)
                                                {
                                                    callPtr[depth].Pc = pc + 1;
                                                    _depth = depth = nextDepth;
                                                    var cf = callPtr + nextDepth;
                                                    cf->CodeBase = codeBase = callable.CodeOffset;
                                                    cf->CodeLength = codeLength = callable.CodeLength;
                                                    cf->RegBase = regBase = nextBase;
                                                    cf->RegLength = callable.RegisterCount;
                                                    cf->ResultRegister = ins.A;
                                                    cf->FunctionIndex = funcIndex;
                                                    cf->Flags = 0;
                                                    cf->Closure0 = currentClosure = callee;
                                                    cf->Constructed = WebLingoValue.Null;
                                                    if (nextEnd > _regHighWater) _regHighWater = nextEnd;
                                                    var dstPtr = stackPtr + nextBase;
                                                    dstPtr[0] = target;
                                                    var srcPtr = regPtr + ins.C + 1;
                                                    for (var i = 0; i < ins.D; i++) dstPtr[1 + i] = srcPtr[i];
                                                    if (callable.NeedsZeroLocals)
                                                    {
                                                        for (var i = 1 + ins.D; i < callable.RegisterCount; i++) dstPtr[i] = default;
                                                    }
                                                    codePtr = allCodePtr + codeBase;
                                                    regPtr = dstPtr;
                                                    pc = 0;
                                                    continue;
                                                }
                                            }
                                        }
                                        isMethod = true;
                                    }
                                    else
                                    {
                                        if (!WebLingoMembers.TryFindCallee(target, nameTexts[ins.B], heap, out callee, out isMethod, out error))
                                        {
                                            if (ReferenceEquals(error, WebLingoMembers.Fallback)) goto memberFallback;
                                            break;
                                        }
                                        if (isMethod) RememberMethodAt(CurrentFunction(depth), pc, siteIdx, ins.B, target, callee);
                                    }
                                    self = isMethod ? target : WebLingoValue.Missing;
                                    argSource = 0;
                                    firstArgument = regBase + ins.C + 1;
                                    argumentCount = ins.D;
                                    resultRegister = ins.A;
                                    constructed = WebLingoValue.Null;
                                    if (isMethod && nameMembers[ins.B] == WebLingoMember.Dispose) goto dispose;
                                    goto call;
                                }
                                var memberId = nameMembers[ins.B];
                                if (target.Kind == WebLingoValueKind.Int64 && memberId == WebLingoMember.ToString && ins.D == 0 && !heap.ToStringGiven)
                                {
                                    if (!heap.TryAllocateInt64String(target.AsInt64, out var intStr, out error)) break;
                                    regPtr[ins.A] = intStr;
                                    pc++;
                                    continue;
                                }
                                if (target.Kind == WebLingoValueKind.Array && !target.HasClass && memberId == WebLingoMember.Push && ins.D == 1 && !heap.Extended)
                                {
                                    if (!heap.TryPushArray(target, regPtr[ins.C + 1], out error)) break;
                                    regPtr[ins.A] = WebLingoValue.Null;
                                    pc++;
                                    continue;
                                }
                                if (target.Kind == WebLingoValueKind.String && memberId == WebLingoMember.Contains && ins.D == 1 && !heap.Extended
                                    && regPtr[ins.C + 1].Kind == WebLingoValueKind.String)
                                {
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(heap.StringContains(target, regPtr[ins.C + 1]));
                                    pc++;
                                    continue;
                                }
                                if (target.Kind == WebLingoValueKind.Map && !target.HasClass && memberId == WebLingoMember.Has && ins.D == 1 && !heap.Extended
                                    && regPtr[ins.C + 1].Kind == WebLingoValueKind.String)
                                {
                                    regPtr[ins.A] = WebLingoValue.FromBoolean(heap.MapHasString(target, regPtr[ins.C + 1]));
                                    pc++;
                                    continue;
                                }
                                if (target.HasClass && target.Kind is WebLingoValueKind.Array or WebLingoValueKind.Map or WebLingoValueKind.Set
                                    && WebLingoMembers.TryFindCollectionCallee(target, nameTexts[ins.B], heap, out callee, out self))
                                {
                                    argSource = 0;
                                    firstArgument = regBase + ins.C + 1;
                                    argumentCount = ins.D;
                                    resultRegister = ins.A;
                                    constructed = WebLingoValue.Null;
                                    goto call;
                                }
                                if (target.Kind is WebLingoValueKind.Class or WebLingoValueKind.Module)
                                {
                                    if (WebLingoMembers.TryGetStaticCallee(target, memberId, nameTexts[ins.B], heap, out callee, out error))
                                    {
                                        self = WebLingoValue.Missing;
                                        argSource = 0;
                                        firstArgument = regBase + ins.C + 1;
                                        argumentCount = ins.D;
                                        resultRegister = ins.A;
                                        constructed = WebLingoValue.Null;
                                        goto call;
                                    }
                                    if (!WebLingoMembers.IsClassMethod(target, memberId, heap)) break;
                                }
                                if (TryValueToString(target, memberId, ins.D, heap, _regStack, regBase + ins.A, out error))
                                {
                                    if (error is not null) break;
                                    pc++;
                                    continue;
                                }
                                if (WebLingoMembers.TryGetValueMethod(target, memberId, nameTexts[ins.B], heap, out var objectMethod))
                                {
                                    callee = objectMethod;
                                    self = target;
                                    argSource = 0;
                                    firstArgument = regBase + ins.C + 1;
                                    argumentCount = ins.D;
                                    resultRegister = ins.A;
                                    constructed = WebLingoValue.Null;
                                    goto call;
                                }
                                memberFallback:
                                if (!WebLingoMembers.TryCall(target, nameMembers[ins.B], nameTexts[ins.B], _regStack, regBase + ins.C + 1, ins.D, heap,
                                        out var result, out error))
                                {
                                    break;
                                }
                                regPtr[ins.A] = result;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.MakeClass:
                            {
                                var baseClass = ins.D == 1 ? regPtr[ins.C] : WebLingoValue.Null;
                                if (!TryMakeClass(module.Classes[ins.B], baseClass, _regStack, regBase, currentClosure, out var made, out error)) break;
                                regPtr[ins.A] = made;
                                if (_builtin[ins.B]) Remember(ins.B, made);
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.RegisterUnit:
                                if (_unitClosures[ins.A].Kind == WebLingoValueKind.Null) _unitClosures[ins.A] = regPtr[ins.B];
                                pc++;
                                continue;
                            case WebLingoOpCode.MakeModule:
                            {
                                if (!TryMakeModule(ins.B, _regStack, regBase + ins.C, ins.D, out var madeMod, out error)) break;
                                regPtr[ins.A] = madeMod;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.ImportDynamic:
                            {
                                var importedVal = ImportedWhileRunning(regPtr[ins.B],
                                    (ins.D & 1) == 1 ? regPtr[ins.C] : WebLingoValue.Null, ins.D >= 2, ins.A, CurrentFunction(depth), out error);
                                regPtr[ins.A] = importedVal;
                                if (_allCode.Length != _allCodeLen)
                                {
                                    if (importedVal.Kind == WebLingoValueKind.Task)
                                    {
                                        pc++;
                                        goto repin;
                                    }
                                    _savedRemaining = remaining;
                                    remaining = 0;
                                    _pendingAction = 1;
                                    goto repin;
                                }
                                if (importedVal.Kind == WebLingoValueKind.Task)
                                {
                                    pc++;
                                    continue;
                                }
                                break;
                            }
                            case WebLingoOpCode.Import:
                                regPtr[ins.A] = Imported(ins.B, ins.D == 1 ? regPtr[ins.C] : WebLingoValue.Null, ins.A, out error);
                                if (regPtr[ins.A].Kind == WebLingoValueKind.Module)
                                {
                                    pc++;
                                    continue;
                                }
                                break;
                            case WebLingoOpCode.Hold:
                                if (!heap.TrySetHeld(regPtr[ins.B], regPtr[ins.C], out error)) break;
                                regPtr[ins.A] = WebLingoValue.Null;
                                pc++;
                                continue;
                            case WebLingoOpCode.Extend:
                                if (!TryExtendClass(module.Classes[ins.B], regPtr[ins.A], _regStack, regBase, currentClosure, out error)) break;
                                pc++;
                                continue;
                            case WebLingoOpCode.GetSuper:
                            {
                                if (!WebLingoMembers.TryGetSuper(regPtr[ins.B], regPtr[ins.C], nameTexts[ins.D], heap, out var bound,
                                        out error))
                                {
                                    PendAccessor(error, bound, regPtr[ins.C], default, ins.A);
                                    break;
                                }
                                regPtr[ins.A] = bound;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.New:
                            {
                                var classValue = regPtr[ins.B];
                                if (classValue.Kind != WebLingoValueKind.Class)
                                {
                                    error = NotAClassError(classValue);
                                    break;
                                }
                                if (!heap.TryAllocateClassInstance(classValue, ins.D, out var instance, out callee, out var isPlainValue, out error)) break;
                                if (isPlainValue)
                                {
                                    if (!TryMakeValue(classValue, _regStack, regBase + ins.C, ins.D, regBase + ins.A, CurrentFunction(depth), pc, out error)) break;
                                    pc++;
                                    continue;
                                }
                                if (callee.Kind == WebLingoValueKind.Null)
                                {
                                    if (ins.D != 0)
                                    {
                                        error = WrongArgumentCount(heap.ClassName(classValue), 0, ins.D);
                                        break;
                                    }
                                    regPtr[ins.A] = instance;
                                    pc++;
                                    continue;
                                }
                                if (!_hasDebugger && callee.Kind == WebLingoValueKind.Function)
                                {
                                    var funcIndex = heap.GetClosureFunctionFast(callee);
                                    var callable = _callables[funcIndex];
                                    if (callable.FastMethodArity == ins.D)
                                    {
                                        var nextDepth = depth + 1;
                                        var nextBase = regBase + callPtr[depth].RegLength;
                                        var nextEnd = nextBase + callable.RegisterCount;
                                        if (nextDepth < _callStackLen && nextDepth < _maxCallDepth && nextEnd <= _stackLen)
                                        {
                                            callPtr[depth].Pc = pc + 1;
                                            _depth = depth = nextDepth;
                                            var cf = callPtr + nextDepth;
                                            cf->CodeBase = codeBase = callable.CodeOffset;
                                            cf->CodeLength = codeLength = callable.CodeLength;
                                            cf->RegBase = regBase = nextBase;
                                            cf->RegLength = callable.RegisterCount;
                                            cf->ResultRegister = ins.A;
                                            cf->FunctionIndex = funcIndex;
                                            cf->Flags = 1;
                                            cf->Closure0 = currentClosure = callee;
                                            cf->Constructed = instance;
                                            if (nextEnd > _regHighWater) _regHighWater = nextEnd;
                                            var dstPtr = stackPtr + nextBase;
                                            dstPtr[0] = instance;
                                            var srcPtr = regPtr + ins.C;
                                            for (var i = 0; i < ins.D; i++) dstPtr[1 + i] = srcPtr[i];
                                            if (callable.NeedsZeroLocals)
                                            {
                                                for (var i = 1 + ins.D; i < callable.RegisterCount; i++) dstPtr[i] = default;
                                            }
                                            codePtr = allCodePtr + codeBase;
                                            regPtr = dstPtr;
                                            pc = 0;
                                            continue;
                                        }
                                    }
                                }
                                self = _made[0] = instance;
                                constructed = instance;
                                argSource = 0;
                                firstArgument = regBase + ins.C;
                                argumentCount = ins.D;
                                resultRegister = ins.A;
                                goto call;
                            }
                            case WebLingoOpCode.NewArray:
                            {
                                if (!heap.TryAllocateArray(_regStack, regBase + ins.B, ins.C, out var array, out error)) break;
                                regPtr[ins.A] = array;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.NewSet:
                            {
                                if (!heap.TryAllocateSet(_regStack, regBase + ins.B, ins.C, out var set, out error)) break;
                                regPtr[ins.A] = set;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.NewMap:
                            {
                                if (!heap.TryAllocateMap(_regStack, regBase + ins.B, ins.C, out var map, out error)) break;
                                regPtr[ins.A] = map;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.ForEachNext:
                            {
                                if (!WebLingoMembers.TryNext(regPtr[ins.B], regPtr[ins.B + 1], ins.C, _regStack, regBase + ins.B + 2, heap,
                                        out var next, out var done, out error))
                                {
                                    break;
                                }
                                regPtr[ins.B + 1] = next;
                                pc = done ? ins.A : pc + 1;
                                continue;
                            }
                            case WebLingoOpCode.ForEachStart:
                            case WebLingoOpCode.ForEachVisits:
                            {
                                if (!WebLingoMembers.TryVisit(regPtr[ins.B], ins.OpCode == WebLingoOpCode.ForEachStart, heap, out var own,
                                        out error))
                                {
                                    break;
                                }
                                pc = own ? ins.A : pc + 1;
                                continue;
                            }
                            case WebLingoOpCode.GetIndex:
                            {
                                var target = regPtr[ins.B];
                                var key = regPtr[ins.C];
                                if (!target.HasClass)
                                {
                                    if (target.Kind == WebLingoValueKind.Array && key.Kind == WebLingoValueKind.Int64
                                        && heap.TryGetArrayIndex(target, key.AsInt64, out var arrElem))
                                    {
                                        regPtr[ins.A] = arrElem;
                                        pc++;
                                        continue;
                                    }
                                    if (target.Kind == WebLingoValueKind.Map && key.Kind == WebLingoValueKind.String
                                        && heap.TryGetMapString(target, key, out var mapVal))
                                    {
                                        regPtr[ins.A] = mapVal;
                                        pc++;
                                        continue;
                                    }
                                }
                                if (!WebLingoMembers.TryGetIndex(target, key, heap, ins.D != 0, out var element, out error))
                                {
                                    PendIndexer(error, element, target, key, default, ins.A);
                                    break;
                                }
                                regPtr[ins.A] = element;
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.SetIndex:
                            {
                                var target = regPtr[ins.A];
                                var key = regPtr[ins.B];
                                var val = regPtr[ins.C];
                                if (!target.HasClass)
                                {
                                    if (target.Kind == WebLingoValueKind.Array && key.Kind == WebLingoValueKind.Int64
                                        && heap.TrySetArrayIndex(target, key.AsInt64, val))
                                    {
                                        pc++;
                                        continue;
                                    }
                                    if (target.Kind == WebLingoValueKind.Map && key.Kind == WebLingoValueKind.String)
                                    {
                                        if (!heap.TrySetMapString(target, key, val, out error)) break;
                                        pc++;
                                        continue;
                                    }
                                }
                                if (!WebLingoMembers.TrySetIndex(target, key, val, heap, out error, out callee))
                                {
                                    PendIndexer(error, callee, target, key, val, ins.C);
                                    break;
                                }
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.Dispose:
                            {
                                var resource = regPtr[ins.A];
                                if (resource.Kind == WebLingoValueKind.Null)
                                {
                                    pc++;
                                    continue;
                                }
                                var dispState = BeginDisposeSlow(resource, 0, CurrentFunction(depth), depth, out callee, out error);
                                if (dispState < 0) break;
                                if (dispState == 0)
                                {
                                    pc++;
                                    continue;
                                }
                                self = resource;
                                argSource = 0;
                                firstArgument = 0;
                                argumentCount = 0;
                                resultRegister = -1;
                                constructed = WebLingoValue.Null;
                                goto call;
                            }
                            case WebLingoOpCode.IsInstance:
                            {
                                var type = regPtr[ins.C];
                                if (type.Kind != WebLingoValueKind.Class && TryGetEqual(type, out var equalMethod))
                                {
                                    callee = equalMethod;
                                    self = type;
                                    argSource = 0;
                                    firstArgument = regBase + ins.B;
                                    argumentCount = 1;
                                    resultRegister = ins.A;
                                    constructed = WebLingoValue.Null;
                                    goto call;
                                }
                                regPtr[ins.A] = WebLingoValue.FromBoolean(WebLingoMembers.IsInstance(regPtr[ins.B], type, heap, _valueClasses));
                                pc++;
                                continue;
                            }
                            case WebLingoOpCode.ToText:
                                if (TryPlainText(regPtr[ins.B], heap, _regStack, regBase + ins.A, out error))
                                {
                                    if (error is not null) break;
                                    pc++;
                                    continue;
                                }
                                _text = new TextCall(new WebLingoTextBuilder(heap, regPtr[ins.B], ins.C != 1), null, ins.A);
                                goto text;
                            case WebLingoOpCode.ToJson:
                                _text = new TextCall(new WebLingoJsonBuilder(heap, regPtr[ins.B], regPtr[ins.C]), null, ins.A);
                                goto text;
                            case WebLingoOpCode.Await:
                            {
                                _awaited = regPtr[ins.B];
                                _callStack[depth].Pc = pc + 1;
                                var awaitFrame = SyncFrames(depth);
                                awaitFrame.AwaitDestination = ins.A;
                                awaitFrame.Pc = pc + 1;
                                goto awaiting;
                            }
                            case WebLingoOpCode.Throw:
                                _thrown = regPtr[ins.A];
                                _thrownError = null;
                                _callStack[depth].Pc = pc;
                                SyncFrames(depth);
                                _origin = Thrown(_frames, depth, pc);
                                goto throwing;
                            case WebLingoOpCode.Rethrow:
                                _thrown = regPtr[ins.A];
                                _thrownError = null;
                                _origin = regPtr[ins.B].Kind == WebLingoValueKind.Int64 ? regPtr[ins.B].AsInt64 : OriginOf(CurrentFunction(depth), pc);
                                goto throwing;
                            case WebLingoOpCode.Return:
                            {
                                var cf = callPtr + depth;
                                if (depth > 0 && cf->Flags <= 1)
                                {
                                    var result = cf->Constructed;
                                    var returnTo = cf->ResultRegister;
                                    _depth = --depth;
                                    cf--;
                                    codeBase = cf->CodeBase;
                                    codeLength = cf->CodeLength;
                                    regBase = cf->RegBase;
                                    currentClosure = cf->Closure0;
                                    codePtr = allCodePtr + codeBase;
                                    regPtr = stackPtr + regBase;
                                    pc = cf->Pc;
                                    regPtr[returnTo] = result;
                                    continue;
                                }
                                _pendingReturnValue = WebLingoValue.Null;
                                goto returnSlow;
                            }
                            case WebLingoOpCode.ReturnValue:
                            {
                                var result = regPtr[ins.A];
                                var cf = callPtr + depth;
                                if (depth > 0 && cf->Flags == 0)
                                {
                                    var returnTo = cf->ResultRegister;
                                    _depth = --depth;
                                    cf--;
                                    codeBase = cf->CodeBase;
                                    codeLength = cf->CodeLength;
                                    regBase = cf->RegBase;
                                    currentClosure = cf->Closure0;
                                    codePtr = allCodePtr + codeBase;
                                    regPtr = stackPtr + regBase;
                                    pc = cf->Pc;
                                    regPtr[returnTo] = result;
                                    continue;
                                }
                                _pendingReturnValue = result;
                                goto returnSlow;
                            }
                            case WebLingoOpCode.GetField:
                            {
                                var target = regPtr[ins.B];
                                if (target.Kind == WebLingoValueKind.Instance && heap.TryGetPlaceById(target, ins.D, nameIds[ins.C], out var fieldVal))
                                {
                                    regPtr[ins.A] = fieldVal;
                                    pc++;
                                    continue;
                                }
                                ins = ref ByName(_allCode, codeBase, pc);
                                goto case WebLingoOpCode.GetMember;
                            }
                            case WebLingoOpCode.SetField:
                            {
                                var target = regPtr[ins.A];
                                if (target.Kind == WebLingoValueKind.Instance && heap.TrySetPlaceById(target, ins.D, nameIds[ins.B], regPtr[ins.C]))
                                {
                                    pc++;
                                    continue;
                                }
                                ins = ref ByName(_allCode, codeBase, pc);
                                goto case WebLingoOpCode.SetMember;
                            }
                            default:
                                error = UnknownOpcodeError(ins.OpCode);
                                break;
                        }
                        goto failed;

                    returnSlow:
                        {
                            var result = _pendingReturnValue;
                            var cf = callPtr + depth;
                            if (cf->Flags == 1)
                            {
                                result = cf->Constructed;
                                var returnToFast = cf->ResultRegister;
                                _depth = --depth;
                                cf--;
                                codeBase = cf->CodeBase;
                                codeLength = cf->CodeLength;
                                regBase = cf->RegBase;
                                currentClosure = cf->Closure0;
                                codePtr = allCodePtr + codeBase;
                                regPtr = stackPtr + regBase;
                                pc = cf->Pc;
                                regPtr[returnToFast] = result;
                                continue;
                            }
                            var frame = _frames[depth];
                            if (depth == _baseDepth && frame.Task.Kind != WebLingoValueKind.Task)
                            {
                                _lastReturnValue = result;
                                return _baseDepth == 0
                                    ? Finish(_chunkEnd - remaining)
                                    : WebLingoExecutionResult.Success with { Instructions = _chunkEnd - remaining };
                            }
                            if (frame.Waiter is not null && frame.Waiter is CallsWaiting { FastSort: { } fastSort }
                                && fastSort.TryStepFast(result, out var nx, out var ny))
                            {
                                regPtr[0] = nx;
                                regPtr[1] = ny;
                                pc = 0;
                                continue;
                            }
                            if (frame.DisposeChain is not null) goto disposed;
                            if (frame.Task.Kind == WebLingoValueKind.Task)
                            {
                                _returned = result;
                                goto asyncReturned;
                            }
                            if (frame.Waiter is not null)
                            {
                                _returned = result;
                                goto texted;
                            }
                            frame.Closure0 = WebLingoValue.Null;
                            if (frame.Constructed.Kind != WebLingoValueKind.Null) result = frame.Constructed;
                            frame.Constructed = WebLingoValue.Null;
                            var returnTo = frame.ResultRegister;

                            _depth = --depth;
                            cf--;
                            codeBase = cf->CodeBase;
                            codeLength = cf->CodeLength;
                            regBase = cf->RegBase;
                            currentClosure = cf->Closure0;
                            codePtr = allCodePtr + codeBase;
                            regPtr = stackPtr + regBase;
                            pc = cf->Pc;
                            regPtr[returnTo] = result;
                            continue;
                        }

                    compared:
                        if (pc + 1 < codeLength)
                        {
                            var nextOp = codePtr[pc + 1].OpCode;
                            if (nextOp == WebLingoOpCode.JumpIfFalse && codePtr[pc + 1].A == ins.A)
                            {
                                pc = cmpFlag ? pc + 2 : codePtr[pc + 1].B;
                                continue;
                            }
                            if (nextOp == WebLingoOpCode.JumpIfTrue && codePtr[pc + 1].A == ins.A)
                            {
                                pc = cmpFlag ? codePtr[pc + 1].B : pc + 2;
                                continue;
                            }
                        }
                        pc++;
                        continue;

                    call:
                        if (callee.Kind == WebLingoValueKind.BoundMethod)
                        {
                            if (heap.IsDisposal(callee))
                            {
                                self = heap.GetBoundMethod(callee).Instance;
                                goto dispose;
                            }
                            (self, callee) = heap.GetBoundMethod(callee);
                        }
                        if (callee.Kind == WebLingoValueKind.Builtin)
                        {
                            var bState = CallBuiltinValueSlow(callee, argSource, firstArgument, argumentCount, arg0, arg1,
                                activeWork, resultRegister, out var builtinResult, out error);
                            if (bState < 0)
                            {
                                if (_regStack.Length != _stackLen || _callStack.Length != _callStackLen || _allCode.Length != _allCodeLen)
                                {
                                    _pendingAction = 1;
                                    _savedRemaining = remaining;
                                    remaining = 0;
                                    goto repin;
                                }
                                goto failed;
                            }
                            if (bState > 0) goto text;
                            if (_regStack.Length != _stackLen || _callStack.Length != _callStackLen || _allCode.Length != _allCodeLen)
                            {
                                _regStack[regBase + resultRegister] = builtinResult;
                                pc++;
                                goto repin;
                            }
                            regPtr[resultRegister] = builtinResult;
                            pc++;
                            continue;
                        }
                        if (callee.Kind != WebLingoValueKind.Function)
                        {
                            if (callee.Kind == WebLingoValueKind.Instance && heap.IsCallable(callee))
                            {
                                callee = heap.Held(callee);
                                goto call;
                            }
                            error = NotAFunctionError(callee);
                            goto failed;
                        }
                        {
                            var index = heap.GetClosureFunctionFast(callee);
                            var callable = _callables[index];
                            var function = callable.Function;
                            var withThis = callable.HasThis && self.Kind != WebLingoValueKind.Missing ? 1 : 0;
                            if (callable.ParameterCount != argumentCount + withThis
                                && (argumentCount + withThis > callable.ParameterCount
                                    || argumentCount + withThis < callable.ParameterCount - callable.OptionalCount))
                            {
                                if (!TryGatherRestSlow(function, withThis, argSource, firstArgument, ref argumentCount,
                                        arg0, arg1, activeWork, out error))
                                {
                                    goto failed;
                                }
                            }
                            if (callable.NativeBuiltin >= 0)
                            {
                                if (TryCallNativeSlow(function, self, withThis, argSource, firstArgument, argumentCount,
                                        arg0, arg1, activeWork, regBase + resultRegister, constructed, depth, out error))
                                {
                                    if (_regStack.Length != _stackLen || _callStack.Length != _callStackLen || _allCode.Length != _allCodeLen)
                                    {
                                        if (error is not null)
                                        {
                                            _pendingAction = 1;
                                            _savedRemaining = remaining;
                                            remaining = 0;
                                        }
                                        else pc++;
                                        goto repin;
                                    }
                                    if (error is not null) goto failed;
                                    pc++;
                                    continue;
                                }
                            }
                            if (depth + 1 >= _maxCallDepth)
                            {
                                error = MaxCallDepthError(_maxCallDepth);
                                goto failed;
                            }

                            if (callable.IsAsync)
                            {
                                _callStack[depth].Pc = pc + 1;
                                SyncFrames(depth);
                                if (!TryMakeTask(_frames, depth, out error)) goto failed;
                            }
                            _callStack[depth].Pc = pc + 1;
                            if (_callStack[depth].Flags == 2 && depth < _frames.Length && _frames[depth] is { } callerFrame)
                                callerFrame.Pc = pc + 1;
                            var nextBase = regBase + _callStack[depth].RegLength;
                            var needed = nextBase + callable.RegisterCount;
                            if ((_depth = ++depth) == _frames.Length) Deeper(_frames);
                            var called = _frames[depth] ??= new Frame();
                            if (called.Waiter is not null && called.Waiter is CallsWaiting cw)
                            {
                                cw.FastSort = !_hasDebugger && cw.Work is WebLingoSort { HasCompare: true } fs
                                    && callable.ParameterCount == 2 && !callable.HasThis && !callable.IsAsync
                                    && callable.NativeBuiltin < 0 && !callable.NeedsZeroLocals
                                    ? fs : null;
                            }
                            called.Function = function;
                            called.CodeBase = callable.CodeOffset;
                            called.CodeLength = callable.CodeLength;
                            called.RegBase = nextBase;
                            called.RegLength = callable.RegisterCount;
                            if (_hasDebugger) called.DebugActivation = 0;
                            called.Closure0 = callee;
                            called.ResultRegister = resultRegister;
                            called.Constructed = constructed;
                            if (callable.IsAsync) Started(called);
                            var calledFlags = (byte)((called.Waiter is not null || called.DisposeChain is not null
                                || called.Task.Kind == WebLingoValueKind.Task || _hasDebugger) ? 2
                                : constructed.Kind != WebLingoValueKind.Null ? 1 : 0);
                            WriteCallFrame(depth, called, calledFlags, index);
                            if (needed > _regHighWater) _regHighWater = needed;

                            if (needed > _stackLen || _callStack.Length != _callStackLen)
                            {
                                if (needed > _stackLen) GrowRegisters(needed);
                                if (withThis == 1) _regStack[nextBase] = self;
                                if (argSource == 0)
                                {
                                    for (var i = 0; i < argumentCount; i++) _regStack[nextBase + withThis + i] = _regStack[firstArgument + i];
                                }
                                else if (argSource == 2)
                                {
                                    if (argumentCount >= 1) _regStack[nextBase + withThis] = arg0;
                                    if (argumentCount >= 2) _regStack[nextBase + withThis + 1] = arg1;
                                }
                                else if (argSource == 1)
                                {
                                    for (var i = 0; i < argumentCount; i++) _regStack[nextBase + withThis + i] = _operands[i];
                                }
                                else
                                {
                                    for (var i = 0; i < argumentCount; i++) _regStack[nextBase + withThis + i] = activeWork!.Values[firstArgument + i];
                                }
                                for (var i = withThis + argumentCount; i < callable.ParameterCount; i++) _regStack[nextBase + i] = WebLingoValue.Missing;
                                for (var i = callable.ParameterCount; i < callable.RegisterCount; i++) _regStack[nextBase + i] = default;
                                codeBase = callable.CodeOffset;
                                codeLength = callable.CodeLength;
                                regBase = nextBase;
                                currentClosure = callee;
                                pc = 0;
                                goto repin;
                            }

                            var dstPtr = stackPtr + nextBase;
                            if (withThis == 1) dstPtr[0] = self;
                            if (argSource == 0)
                            {
                                var srcPtr = stackPtr + firstArgument;
                                for (var i = 0; i < argumentCount; i++) dstPtr[withThis + i] = srcPtr[i];
                            }
                            else if (argSource == 2)
                            {
                                if (argumentCount >= 1) dstPtr[withThis] = arg0;
                                if (argumentCount >= 2) dstPtr[withThis + 1] = arg1;
                            }
                            else if (argSource == 1)
                            {
                                for (var i = 0; i < argumentCount; i++) dstPtr[withThis + i] = _operands[i];
                            }
                            else
                            {
                                for (var i = 0; i < argumentCount; i++) dstPtr[withThis + i] = activeWork!.Values[firstArgument + i];
                            }
                            for (var i = withThis + argumentCount; i < callable.ParameterCount; i++) dstPtr[i] = WebLingoValue.Missing;
                            if (callable.NeedsZeroLocals)
                            {
                                for (var i = callable.ParameterCount; i < callable.RegisterCount; i++) dstPtr[i] = default;
                            }

                            codeBase = callable.CodeOffset;
                            codeLength = callable.CodeLength;
                            regBase = nextBase;
                            currentClosure = callee;
                            codePtr = allCodePtr + codeBase;
                            regPtr = dstPtr;
                            pc = 0;
                            continue;
                        }

                    dispose:
                        {
                            var dispState = BeginDisposeSlow(self, argumentCount, null, depth, out callee, out error);
                            if (dispState < 0) goto failed;
                            if (dispState == 0)
                            {
                                regPtr[resultRegister] = WebLingoValue.Null;
                                pc++;
                                continue;
                            }
                            goto call;
                        }

                    disposed:
                        {
                            var dispFrame = _frames[depth];
                            if (dispFrame.DisposeNext < dispFrame.DisposeChain!.Length) goto nextDisposal;
                            dispFrame.DisposeChain = null;
                            dispFrame.CleanupEnd = 0;
                            dispFrame.Closure0 = WebLingoValue.Null;
                            dispFrame.Closure1 = WebLingoValue.Null;
                            if (dispFrame.Task.Kind == WebLingoValueKind.Task) goto asyncDisposed;
                            var disposedTo = dispFrame.ResultRegister;
                            var held = dispFrame.Holds;
                            if (held) TakeHeld(dispFrame);
                            _depth = --depth;
                            ref var prevCf = ref _callStack[depth];
                            codeBase = prevCf.CodeBase;
                            codeLength = prevCf.CodeLength;
                            regBase = prevCf.RegBase;
                            currentClosure = prevCf.Closure0;
                            codePtr = allCodePtr + codeBase;
                            regPtr = stackPtr + regBase;
                            if (held)
                            {
                                pc = prevCf.Pc - 1;
                                goto throwing;
                            }
                            pc = prevCf.Pc;
                            if (disposedTo >= 0) regPtr[disposedTo] = WebLingoValue.Null;
                            continue;
                        }

                    nextDisposal:
                        {
                            var dispFrame = _frames[depth];
                            var next = dispFrame.DisposeChain![dispFrame.DisposeNext++];
                            var nextIndex = heap.GetClosureFunctionFast(next);
                            var nextCallable = _callables[nextIndex];
                            var nextFunction = nextCallable.Function;
                            dispFrame.RegLength = nextCallable.RegisterCount;
                            dispFrame.Function = nextFunction;
                            if (_hasDebugger) dispFrame.DebugActivation = 0;
                            dispFrame.CodeBase = codeBase = nextCallable.CodeOffset;
                            dispFrame.CodeLength = codeLength = nextCallable.CodeLength;
                            dispFrame.Closure0 = currentClosure = next;
                            WriteCallFrame(depth, dispFrame, flags: 2, nextIndex);
                            pc = 0;
                            var nextDispEnd = regBase + nextCallable.RegisterCount;
                            if (nextDispEnd > _regHighWater) _regHighWater = nextDispEnd;
                            if (nextDispEnd > _stackLen)
                            {
                                GrowRegisters(nextDispEnd);
                                _regStack[regBase] = dispFrame.Closure1;
                                for (var i = 1; i < nextCallable.RegisterCount; i++) _regStack[regBase + i] = default;
                                goto repin;
                            }
                            regPtr[0] = dispFrame.Closure1;
                            for (var i = 1; i < nextCallable.RegisterCount; i++) regPtr[i] = default;
                            codePtr = allCodePtr + codeBase;
                            continue;
                        }

                    text:
                        {
                            var building = _text!;
                            _text = null;
                            if (!building.Builder.TryBuild(out var instance, out var method))
                            {
                                error = building.Builder.Error;
                                if (error is not null)
                                {
                                    if (building.Rooted) heap.RemoveLastRoots(building.Builder.Roots);
                                    goto failed;
                                }
                                if (!building.Rooted)
                                {
                                    heap.AddRoots(building.Builder.Roots);
                                    building.Rooted = true;
                                }
                                if (depth + 1 == _frames.Length) Deeper(_frames);
                                (_frames[depth + 1] ??= new Frame()).Waiter = building;
                                callee = method;
                                self = instance;
                                argSource = 0;
                                firstArgument = 0;
                                argumentCount = 0;
                                resultRegister = 0;
                                constructed = WebLingoValue.Null;
                                goto call;
                            }
                            if (building.Rooted) heap.RemoveLastRoots(building.Builder.Roots);
                            if (!heap.TryAllocateString(building.Builder.Text, out var written, out error)) goto failed;
                            if (building.Builtin is { } writer)
                            {
                                _operands[0] = written;
                                error = CallBuiltin(writer, _operands, 0, 1, out written);
                                if (error is not null) goto failed;
                            }
                            regPtr[building.Destination] = written;
                            pc++;
                            continue;
                        }

                    texted:
                        {
                            var wFrame = _frames[depth];
                            if (wFrame.Waiter is CallsWaiting) goto called;
                            _text = (TextCall)wFrame.Waiter!;
                            wFrame.Waiter = null;
                            wFrame.Closure0 = WebLingoValue.Null;
                            _depth = --depth;
                            ref var prevCf = ref _callStack[depth];
                            codeBase = prevCf.CodeBase;
                            codeLength = prevCf.CodeLength;
                            regBase = prevCf.RegBase;
                            currentClosure = prevCf.Closure0;
                            codePtr = allCodePtr + codeBase;
                            regPtr = stackPtr + regBase;
                        }

                    textGiven:
                        {
                            var building = _text!;
                            _text = null;
                            pc = _callStack[depth].Pc - 1;
                            error = building.Builder.Supply(_returned);
                            _returned = WebLingoValue.Null;
                            if (error is not null)
                            {
                                if (building.Rooted) heap.RemoveLastRoots(building.Builder.Roots);
                                goto failed;
                            }
                            _text = building;
                            goto text;
                        }

                    called:
                        {
                            var cFrame = _frames[depth];
                            _calls = (CallsWaiting)cFrame.Waiter!;
                            cFrame.Waiter = null;
                            cFrame.Closure0 = WebLingoValue.Null;
                            _depth = --depth;
                            ref var prevCf = ref _callStack[depth];
                            codeBase = prevCf.CodeBase;
                            codeLength = prevCf.CodeLength;
                            regBase = prevCf.RegBase;
                            currentClosure = prevCf.Closure0;
                            codePtr = allCodePtr + codeBase;
                            regPtr = stackPtr + regBase;
                        }

                    callGiven:
                        pc = _callStack[depth].Pc - 1;
                        _calls!.Work.Supply(_returned);
                        _returned = WebLingoValue.Null;

                    calls:
                        if (!GoOn(_regStack, regBase, out error)) goto failed;
                        if (_calls is null)
                        {
                            pc++;
                            continue;
                        }
                        if (depth + 1 == _frames.Length) Deeper(_frames);
                        (_frames[depth + 1] ??= new Frame()).Waiter = _calls;
                        activeWork = _calls.Work;
                        callee = activeWork.Callee;
                        self = activeWork.Self;
                        argumentCount = activeWork.ArgumentCount;
                        if (activeWork.HasInlineArgs)
                        {
                            argSource = 2;
                            arg0 = activeWork.Arg0;
                            arg1 = activeWork.Arg1;
                        }
                        else
                        {
                            argSource = 3;
                            firstArgument = activeWork.FirstArgument;
                        }
                        resultRegister = 0;
                        constructed = WebLingoValue.Null;
                        _calls = null;
                        goto call;

                    asyncDisposed:
                        {
                            var aFrame = SyncFrames(depth);
                            DisposalEnded(aFrame);
                            if (!aFrame.FirstRun) goto schedule;
                            goto asyncGave;
                        }

                    asyncReturned:
                        {
                            var aFrame = SyncFrames(depth);
                            Completed(aFrame);
                            if (!aFrame.FirstRun) goto schedule;
                            goto asyncGave;
                        }

                    faulted:
                        {
                            var aFrame = SyncFrames(depth);
                            Faulted(aFrame);
                            if (!aFrame.FirstRun) goto schedule;
                            goto asyncGave;
                        }

                    awaiting:
                        {
                            var aFrame = SyncFrames(depth);
                            Suspend(aFrame, _frames, depth);
                            _frames[depth] = null!;
                            _callStack[depth].Closure0 = WebLingoValue.Null;
                            _callStack[depth].Constructed = WebLingoValue.Null;
                            if (!aFrame.FirstRun) goto schedule;
                            Gave(aFrame, _frames, depth);
                            _depth = --depth;
                            ref var prevCf = ref _callStack[depth];
                            codeBase = prevCf.CodeBase;
                            codeLength = prevCf.CodeLength;
                            regBase = prevCf.RegBase;
                            currentClosure = prevCf.Closure0;
                            codePtr = allCodePtr + codeBase;
                            regPtr = stackPtr + regBase;
                            if (_text is not null) goto textGiven;
                            if (_calls is not null) goto callGiven;
                            if (_usingAwaits)
                            {
                                _usingAwaits = false;
                                SyncFrames(depth).AwaitDestination = -1;
                                goto awaiting;
                            }
                            pc = prevCf.Pc;
                            continue;
                        }

                    asyncGave:
                        {
                            var aFrame = _frames[depth];
                            Gave(aFrame, _frames, depth);
                            _depth = --depth;
                            ref var prevCf = ref _callStack[depth];
                            codeBase = prevCf.CodeBase;
                            codeLength = prevCf.CodeLength;
                            regBase = prevCf.RegBase;
                            currentClosure = prevCf.Closure0;
                            codePtr = allCodePtr + codeBase;
                            regPtr = stackPtr + regBase;
                            if (_text is not null) goto textGiven;
                            if (_calls is not null) goto callGiven;
                            if (_usingAwaits)
                            {
                                _usingAwaits = false;
                                SyncFrames(depth).AwaitDestination = -1;
                                goto awaiting;
                            }
                            pc = prevCf.Pc;
                            continue;
                        }

                    schedule:
                        if (!TryResume(_frames, context.Cancellation, _chunkEnd - remaining))
                        {
                            if (!_waits) return _ended!;
                            _waits = false;
                            var executedSoFar = _chunkEnd - remaining;
                            _executed = executedSoFar;
                            return WebLingoExecutionResult.Waits(WaitFor()) with { Instructions = executedSoFar };
                        }
                        depth = _depth = 0;
                        {
                            var rFrame = _frames[0];
                            WriteCallFrame(0, rFrame, flags: 2);
                            codeBase = rFrame.CodeBase;
                            codeLength = rFrame.CodeLength;
                            regBase = rFrame.RegBase;
                            currentClosure = rFrame.Closure0;
                            if (_regStack.Length != _stackLen || _callStack.Length != _callStackLen)
                            {
                                if (_resumedThrowing)
                                {
                                    pc = rFrame.Pc - 1;
                                    _savedRemaining = remaining;
                                    remaining = 0;
                                    _pendingAction = 2;
                                }
                                else
                                {
                                    pc = rFrame.Pc;
                                }
                                goto repin;
                            }
                            codePtr = allCodePtr + codeBase;
                            regPtr = stackPtr + regBase;
                            if (_resumedThrowing)
                            {
                                pc = rFrame.Pc - 1;
                                goto throwing;
                            }
                            pc = rFrame.Pc;
                            continue;
                        }

                    failed:
                        if (_operator.Kind == WebLingoValueKind.Function)
                        {
                            callee = _operator;
                            _operator = WebLingoValue.Null;
                            self = _pendingSelf;
                            _pendingSelf = WebLingoValue.Null;
                            argSource = 1;
                            firstArgument = 0;
                            argumentCount = _operatorCount;
                            resultRegister = _operatorResult;
                            constructed = WebLingoValue.Null;
                            goto call;
                        }
                        if (ReferenceEquals(error, CallsBegun)) goto calls;
                        if (depth + 1 < _frames.Length && _frames[depth + 1] is { } unpushed)
                        {
                            unpushed.DisposeChain = null;
                            unpushed.Task = WebLingoValue.Null;
                            unpushed.Closure3 = WebLingoValue.Null;
                            unpushed.FirstRun = false;
                            unpushed.Waiter?.Unroot(heap);
                            unpushed.Waiter = null;
                        }
                        if (depth + 1 < _callStack.Length) _callStack[depth + 1].Flags = 0;
                        _callStack[depth].Pc = pc;
                        {
                            var fFrame = SyncFrames(depth);
                            if (!WebLingoExceptions.IsCatchable(error!.Code))
                            {
                                return Failure(error.Code, error.Message, fFrame.Function, pc) with { Instructions = _chunkEnd - remaining };
                            }
                            _thrown = WebLingoValue.Null;
                            _thrownError = error;
                            _origin = Raised(_frames, depth, pc);
                        }

                    throwing:
                        {
                            var tFrame = SyncFrames(depth);
                            var found = TryFindHandlerSlow(tFrame, depth, pc, out var hVal, out var hOrigin, out var hTarget);
                            if (found >= 0)
                            {
                                if (!TryTakeException(out var exception)) return Uncaught(_chunkEnd - remaining);
                                regPtr[hVal] = exception;
                                regPtr[hOrigin] = WebLingoValue.FromInt64(_origin);
                                pc = hTarget;
                                continue;
                            }
                            if (WebLingoExceptions.DisposalGoesOn && tFrame.DisposeChain is not null && tFrame.DisposeNext < tFrame.DisposeChain.Length)
                            {
                                Hold(tFrame);
                                Array.Clear(_regStack, regBase, _callStack[depth].RegLength);
                                goto nextDisposal;
                            }
                            if (tFrame.Task.Kind == WebLingoValueKind.Task && found != Unwinds) goto faulted;
                            if (depth == _baseDepth)
                            {
                                if (found != Unwinds || _baseDepth > 0) return Uncaught(_chunkEnd - remaining);
                                Array.Clear(_regStack, regBase, _callStack[depth].RegLength);
                                tFrame.Waiter?.Unroot(heap);
                                Release(tFrame);
                                goto schedule;
                            }
                            Array.Clear(_regStack, regBase, _callStack[depth].RegLength);
                            tFrame.Waiter?.Unroot(heap);
                            Release(tFrame);
                            _depth = --depth;
                            ref var prevCf = ref _callStack[depth];
                            codeBase = prevCf.CodeBase;
                            codeLength = prevCf.CodeLength;
                            regBase = prevCf.RegBase;
                            currentClosure = prevCf.Closure0;
                            codePtr = allCodePtr + codeBase;
                            regPtr = stackPtr + regBase;
                            pc = prevCf.Pc - 1;
                            goto throwing;
                        }
                }
            }
        }

        private long _debugActivation;
        public IWebLingoRegisterDebugger? Debugger { get; init; }

        /// <summary>
        /// The depth of the frame its debugger stopped it in, where it waits as at an await (section 5.7, "Debugging WASP
        /// pages, parts", part 2), that frame's <c>Pc</c> the instruction it stopped at; -1 where it is not so stopped.
        /// </summary>
        private int _stopDepth = -1;

        /// <summary>Whether it has just gone on from such a stop, which the point it stopped at is not stopped at again.</summary>
        private bool _wentOn;

        /// <summary>Whether the budget <c>Run</c> runs to is its quantum's, at which it yields its worker, not its own.</summary>
        private bool _yields;

        /// <summary>
        /// The budget <c>Run</c> runs to passed, before the instruction at <paramref name="pc"/>: its quantum's, where
        /// <see cref="_yields"/>, at which it yields; else its own, at which it is stopped (WL3003), its frame the one at the
        /// depth <c>Run</c> keeps current. A helper not inlined, so that <c>Run</c> holds neither path's code.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private WebLingoExecutionResult BudgetPassed(int pc, long executed)
        {
            _callStack[_depth].Pc = pc;
            var current = SyncFrames(_depth);
            return _yields ? Yield(pc, executed)
                : _cancelling ? CleanupStopped(current.Function, pc, executed)
                : Failure(WebLingoDiagnosticCodes.BudgetExceeded, $"The program ran {executed} instructions, its whole budget, and was stopped.",
                    current.Function, pc) with { Instructions = executed };
        }

        /// <summary>
        /// The budget <c>Run</c> runs to from <paramref name="executed"/>: its quantum's end, a suspending execution's, where
        /// that comes before <paramref name="budget"/>, the execution's own, <see cref="_yields"/> then true; else the budget.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private long WithQuantum(long budget, long executed)
        {
            if (_cancelling)
            {
                // A cancelled execution's cleanup runs to its grace, yielding nothing.
                _yields = false;
                return Math.Min(budget, _graceBudget);
            }
            var quantum = context.Suspends ? context.Quantum : 0;
            _yields = quantum > 0 && budget - executed > quantum;
            return _yields ? executed + quantum : budget;
        }

        /// <summary>Whether its stop at <see cref="_stopDepth"/> is a yield of its quantum's, not its debugger's.</summary>
        private bool _yielded;

        /// <summary>
        /// Its quantum passed (section 9, "M0.24 parts", part 2): it waits where it is, before the instruction at
        /// <paramref name="pc"/>, its frames on the VM's stack, as its debugger's stop leaves it, for no time, so that its
        /// host runs the other requests' ready work, then resumes it there. Its frames and its depth are the fields
        /// <c>Run</c> keeps current, so that its call passes nothing more.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private WebLingoExecutionResult Yield(int pc, long executed)
        {
            _frames[_depth].Pc = pc;
            (_executed, _stopDepth, _yielded) = (executed, _depth, true);
            return WebLingoExecutionResult.Waits(0) with { Instructions = executed };
        }

        /// <summary>What <c>Run</c> returns where a debugger's stop leaves it: waiting, or cancelled.</summary>
        private WebLingoExecutionResult? _left;

        /// <summary>
        /// At a point of the debugger's, a statement's first instruction: whether it stops there, its frames given to it, and
        /// leaves <c>Run</c>, with <see cref="_left"/>: cancelled while the debugger held it, or waiting, as at an await, where
        /// the debugger lets it wait (<see cref="IWebLingoRegisterDebugger.Stopped"/>).
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool DebugInstruction(IWebLingoRegisterDebugger debugger, Frame[] frames, Frame frame, int depth, int pc, long executed)
        {
            if (_wentOn)
            {
                _wentOn = false; // The point it stopped at, gone on from.
                return false;
            }
            if (frame.Function.DebugInfo is not { } info || !info.Points.TryGetValue(pc, out var span)) return false;
            if (frame.DebugActivation == 0) frame.DebugActivation = ++_debugActivation;
            (_scopeFrame, _scopeInfo, _scopeOffset) = (frame, info, span.Start);
            var stops = debugger.ShouldStop(new(info.Source, span, depth, frame.DebugActivation, pc), this);
            (_scopeFrame, _scopeInfo) = (null, null);
            if (!stops) return false;

            var stack = new List<WebLingoDebugFrame>();
            for (var level = depth; level >= 0; level--)
            {
                var current = frames[level];
                if (current.Function.DebugInfo is not { } source) continue;
                var callerPc = current.Pc - 1;
                var position = level == depth ? span : SpanOf(current.Function, callerPc);
                var visibility = level == depth ? span.Start : StatementStart(source, callerPc, position.Start);
                stack.Add(new(current.Function.Name, source.Source, position, Inspect(current, source, visibility)));
            }
            if (debugger.Stopped(stack))
            {
                if (context.Cancellation is not { IsCancellationRequested: true }) return false;
                _left = Failure(WebLingoDiagnosticCodes.Cancelled, "The program was cancelled.", frame.Function, pc) with { Instructions = executed };
                return true;
            }
            // It waits where it stopped, its frames on the VM's stack, until its host resumes it and its debugger lets it go on.
            frame.Pc = pc;
            (_frames, _executed, _depth, _stopDepth) = (frames, executed, depth, depth);
            _left = WebLingoExecutionResult.Waits(-1) with { Instructions = executed };
            return true;
        }

        /// <summary>
        /// Resumed while its debugger stopped it: the depth it goes on at, or -1, with <see cref="_left"/>, where it is
        /// cancelled, or waits still.
        /// </summary>
        private int GoesOn(long executed)
        {
            var frame = _frames[_stopDepth];
            // A yield's frames are the running ones, which go on, the loop's next look at the cancellation beginning their
            // cleanup (section 9, "A cancelled request's cleanup, parts", part 2); a debugger's stop ends there.
            if (context.Cancellation is { IsCancellationRequested: true } && !_yielded)
            {
                _stopDepth = -1;
                _left = Failure(WebLingoDiagnosticCodes.Cancelled, "The program was cancelled.", frame.Function, frame.Pc)
                    with { Instructions = executed };
                return -1;
            }
            if (_yielded)
            {
                // A yield, gone on from at once, before the instruction it waited at, which no debugger has seen yet.
                _yielded = false;
                var resumed = _depth = _stopDepth;
                _stopDepth = -1;
                return resumed;
            }
            if (Debugger!.Waits)
            {
                _left = WebLingoExecutionResult.Waits(-1) with { Instructions = executed };
                return -1;
            }
            var depth = _depth = _stopDepth;
            _stopDepth = -1;
            _wentOn = true;
            return depth;
        }

        private static int StatementStart(WebLingoFunctionDebugInfo info, int pc, int offset)
        {
            var best = -1;
            var start = offset;
            foreach (var (instruction, span) in info.Points)
            {
                if (instruction <= pc && instruction > best && span.Start <= offset && offset - span.Start < span.Length)
                    (best, start) = (instruction, span.Start);
            }
            return start;
        }

        private IReadOnlyList<WebLingoDebugVariable> Inspect(Frame frame, WebLingoFunctionDebugInfo info, int offset)
        {
            var variables = new List<WebLingoDebugVariable>();
            foreach (var (name, value) in Visible(frame, info, offset)) variables.Add(DescribeVariable(name, value, expand: true));
            return variables;
        }

        /// <summary>The variables a frame's code sees at an offset, its captures and its locals, a named import as its export.</summary>
        private Dictionary<string, WebLingoValue> Visible(Frame frame, WebLingoFunctionDebugInfo info, int offset)
        {
            var visible = new Dictionary<string, WebLingoValue>(StringComparer.Ordinal);
            if (info.Captures.Count > 0 && frame.Closure0.Kind == WebLingoValueKind.Function)
            {
                var (_, frameCells) = heap.GetClosure(frame.Closure0);
                for (var i = 0; i < info.Captures.Count && i < frameCells.Length; i++)
                {
                    if (info.Captures[i].Length > 0) visible[info.Captures[i]] = frameCells[i];
                }
            }
            var regBase = frame.RegBase;
            foreach (var local in info.Locals)
            {
                if (offset >= local.VisibleFrom && offset < local.VisibleUntil && (uint)local.Register < (uint)frame.Function.LocalCount)
                    visible[local.Name] = DebugLocalValue(_regStack[regBase + local.Register], local.ExportName);
            }
            return visible;
        }

        /// <summary>The frame, and the offset in it, a debugger's <see cref="TryTest"/> reads its variables in, while it decides whether to stop.</summary>
        private Frame? _scopeFrame;
        private WebLingoFunctionDebugInfo? _scopeInfo;
        private int _scopeOffset;

        /// <summary>
        /// A breakpoint's condition, evaluated in the scope of the frame a debugger decides whether to stop in, without running
        /// the program's code (section 5.7, "Debugging WASP pages, parts", part 3): true, with whether it holds, where it gives
        /// a Boolean; false, with why, where it fails, or gives anything else. What it makes is kept from the collector while it
        /// is evaluated.
        /// </summary>
        public bool TryTest(WebLingoDebugExpression condition, out bool holds, out string? why)
        {
            holds = false;
            if (_scopeFrame is not { } frame || _scopeInfo is not { } info)
            {
                why = "There is no frame to evaluate the condition in.";
                return false;
            }
            var kept = new List<WebLingoValue>();
            heap.AddRoots(kept);
            try
            {
                if (!TryEvaluate(condition, Visible(frame, info, _scopeOffset), kept, out var value, out why)) return false;
                value = heap.Held(value);
                if (value.Kind != WebLingoValueKind.Boolean)
                {
                    why = $"The condition gives {WebLingoValueFormatter.Describe(value, heap)}, not a Boolean.";
                    return false;
                }
                holds = value.AsBoolean;
                return true;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
            {
                why = "The condition cannot be evaluated: " + exception.Message;
                return false;
            }
            finally
            {
                heap.RemoveLastRoots(kept);
            }
        }

        private const string RunsCode = "a condition does not run the program's code";

        /// <summary>One expression of a condition, its value kept in <paramref name="kept"/>; false, with why, where it fails.</summary>
        private bool TryEvaluate(WebLingoDebugExpression expression, Dictionary<string, WebLingoValue> visible, List<WebLingoValue> kept,
            out WebLingoValue value, out string? why)
        {
            value = WebLingoValue.Null;
            why = null;
            WebLingoRuntimeError? error = null;
            switch (expression)
            {
                case WebLingoDebugExpression.Literal literal:
                    switch (literal.Value)
                    {
                        case null: break;
                        case bool flag: value = WebLingoValue.FromBoolean(flag); break;
                        case long integer: value = WebLingoValue.FromInt64(integer); break;
                        case double number: value = WebLingoValue.FromBinary64Bits(BitConverter.DoubleToInt64Bits(number)); break;
                        case decimal exact:
                            if (!heap.TryAllocateDecimal(exact, out value, out error)) return Failed(error, out why);
                            break;
                        case string text:
                            if (!heap.TryAllocateString(text, out value, out error)) return Failed(error, out why);
                            break;
                    }
                    break;
                case WebLingoDebugExpression.Name name:
                    if (!visible.TryGetValue(name.Identifier, out value))
                    {
                        why = $"'{name.Identifier}' is not in scope here.";
                        return false;
                    }
                    if (value.Kind == WebLingoValueKind.Cell && !heap.TryReadCell(value, out value))
                    {
                        why = $"'{name.Identifier}' is read before it is set.";
                        return false;
                    }
                    if (value.Kind == WebLingoValueKind.Missing)
                    {
                        why = $"'{name.Identifier}' has no value here.";
                        return false;
                    }
                    break;
                case WebLingoDebugExpression.Member member:
                {
                    if (!TryEvaluate(member.Target, visible, kept, out var target, out why)) return false;
                    if (WebLingoMembers.TryGet(target, WebLingoMembers.Find(member.Identifier), member.Identifier, heap, member.Optional, out value, out error)) break;
                    if (!ReferenceEquals(error, WebLingoMembers.Getter)) return Failed(error, out why);
                    // A property's getter: a native class's, called, its built-in; one written in WebLingo, refused.
                    if (!TryNative(value, out var getter))
                    {
                        why = $"'{member.Identifier}' of {WebLingoValueFormatter.Describe(target, heap)} is a property written in WebLingo, and {RunsCode}.";
                        return false;
                    }
                    if (!TryInvoke(getter, [target], out value, out why)) return false;
                    break;
                }
                case WebLingoDebugExpression.Index index:
                {
                    if (!TryEvaluate(index.Target, visible, kept, out var target, out why)) return false;
                    if (!TryEvaluate(index.Key, visible, kept, out var key, out why)) return false;
                    if (WebLingoMembers.TryGetIndex(target, key, heap, index.Optional, out value, out error)) break;
                    if (!ReferenceEquals(error, WebLingoMembers.Getter)) return Failed(error, out why);
                    if (!TryNative(value, out var getter))
                    {
                        why = $"The indexer of {WebLingoValueFormatter.Describe(target, heap)} is written in WebLingo, and {RunsCode}.";
                        return false;
                    }
                    if (!TryInvoke(getter, [target, key], out value, out why)) return false;
                    break;
                }
                case WebLingoDebugExpression.Call call:
                {
                    if (!TryEvaluate(call.Target, visible, kept, out var target, out why)) return false;
                    if (call.Optional && target.Kind == WebLingoValueKind.Null) break;
                    var member = WebLingoMembers.Find(call.Method);
                    if (target.HasClass || !WebLingoDebugExpression.ReadsOnly(target.Kind, call.Method)
                        || WebLingoMembers.TryGetValueMethod(target, member, call.Method, heap, out _))
                    {
                        why = $"'{call.Method}' of {WebLingoValueFormatter.Describe(target, heap)} is not a method of the built-in classes that only "
                              + $"reads, a string's, an array's, a map's or a set's, and {RunsCode}.";
                        return false;
                    }
                    var arguments = new WebLingoValue[call.Arguments.Count];
                    for (var i = 0; i < arguments.Length; i++)
                    {
                        if (!TryEvaluate(call.Arguments[i], visible, kept, out arguments[i], out why)) return false;
                        if (arguments[i].Kind is WebLingoValueKind.Function or WebLingoValueKind.Class)
                        {
                            why = $"'{call.Method}' is given {WebLingoValueFormatter.Describe(arguments[i], heap)}, which it would call, and {RunsCode}.";
                            return false;
                        }
                    }
                    if (!WebLingoMembers.TryCall(target, member, call.Method, arguments, 0, arguments.Length, heap, out value, out error)) return Failed(error, out why);
                    break;
                }
                case WebLingoDebugExpression.Unary unary:
                {
                    if (!TryEvaluate(unary.Operand, visible, kept, out var operand, out why)) return false;
                    var done = unary.Operator switch
                    {
                        WebLingoDebugOperator.Not => WebLingoOperators.TryNot(heap.Held(operand), out value, out error),
                        WebLingoDebugOperator.Negate => WebLingoOperators.TryNegate(operand, heap, out value, out error),
                        _ => WebLingoOperators.TryPlus(operand, heap, out value, out error)
                    };
                    if (!done) return Failed(error, out why);
                    break;
                }
                case WebLingoDebugExpression.Binary { Operator: WebLingoDebugOperator.And or WebLingoDebugOperator.Or } logic:
                {
                    if (!TryEvaluate(logic.Left, visible, kept, out var left, out why) || !TryBoolean(left, logic.Operator, out var first, out why)) return false;
                    if (first == (logic.Operator == WebLingoDebugOperator.Or))
                    {
                        value = WebLingoValue.FromBoolean(first);
                        break;
                    }
                    if (!TryEvaluate(logic.Right, visible, kept, out var right, out why) || !TryBoolean(right, logic.Operator, out var second, out why)) return false;
                    value = WebLingoValue.FromBoolean(second);
                    break;
                }
                case WebLingoDebugExpression.Binary { Operator: WebLingoDebugOperator.Coalesce } coalesce:
                    if (!TryEvaluate(coalesce.Left, visible, kept, out value, out why)) return false;
                    if (value.Kind == WebLingoValueKind.Null && !TryEvaluate(coalesce.Right, visible, kept, out value, out why)) return false;
                    break;
                case WebLingoDebugExpression.Binary binary:
                {
                    if (!TryEvaluate(binary.Left, visible, kept, out var left, out why) || !TryEvaluate(binary.Right, visible, kept, out var right, out why)) return false;
                    if (OperatorNameOf(binary.Operator) is { } operatorName && WebLingoMembers.TryFindOperator(operatorName, left, right, heap, out _))
                    {
                        why = $"'{operatorName["operator".Length..]}' on {WebLingoValueFormatter.Describe(left, heap)} and {WebLingoValueFormatter.Describe(right, heap)} "
                              + $"is a class's operator, written in WebLingo, and {RunsCode}.";
                        return false;
                    }
                    var done = binary.Operator switch
                    {
                        WebLingoDebugOperator.Add => WebLingoOperators.TryBinary(WebLingoArithmeticOperator.Add, heap.Held(left), heap.Held(right), heap, out value, out error),
                        WebLingoDebugOperator.Subtract => WebLingoOperators.TryBinary(WebLingoArithmeticOperator.Subtract, heap.Held(left), heap.Held(right), heap, out value, out error),
                        WebLingoDebugOperator.Multiply => WebLingoOperators.TryBinary(WebLingoArithmeticOperator.Multiply, heap.Held(left), heap.Held(right), heap, out value, out error),
                        WebLingoDebugOperator.Divide => WebLingoOperators.TryBinary(WebLingoArithmeticOperator.Divide, heap.Held(left), heap.Held(right), heap, out value, out error),
                        WebLingoDebugOperator.Remainder => WebLingoOperators.TryBinary(WebLingoArithmeticOperator.Remainder, heap.Held(left), heap.Held(right), heap, out value, out error),
                        WebLingoDebugOperator.IntegerDivide => WebLingoOperators.TryBinary(WebLingoArithmeticOperator.IntegerDivide, heap.Held(left), heap.Held(right), heap, out value, out error),
                        WebLingoDebugOperator.Equal => WebLingoOperators.TryCompare(WebLingoComparisonOperator.Equal, left, right, heap, out value, out error),
                        WebLingoDebugOperator.NotEqual => WebLingoOperators.TryCompare(WebLingoComparisonOperator.NotEqual, left, right, heap, out value, out error),
                        WebLingoDebugOperator.Less => WebLingoOperators.TryCompare(WebLingoComparisonOperator.Less, left, right, heap, out value, out error),
                        WebLingoDebugOperator.LessOrEqual => WebLingoOperators.TryCompare(WebLingoComparisonOperator.LessOrEqual, left, right, heap, out value, out error),
                        WebLingoDebugOperator.Greater => WebLingoOperators.TryCompare(WebLingoComparisonOperator.Greater, left, right, heap, out value, out error),
                        _ => WebLingoOperators.TryCompare(WebLingoComparisonOperator.GreaterOrEqual, left, right, heap, out value, out error)
                    };
                    if (!done) return Failed(error, out why);
                    break;
                }
                case WebLingoDebugExpression.Conditional conditional:
                {
                    if (!TryEvaluate(conditional.Test, visible, kept, out var test, out why)) return false;
                    test = heap.Held(test);
                    if (test.Kind != WebLingoValueKind.Boolean)
                    {
                        why = $"'?' chooses by a Boolean, not {WebLingoValueFormatter.Describe(test, heap)}.";
                        return false;
                    }
                    if (!TryEvaluate(test.AsBoolean ? conditional.WhenTrue : conditional.WhenFalse, visible, kept, out value, out why)) return false;
                    break;
                }
                default:
                    why = $"The condition holds what a condition cannot: {RunsCode}.";
                    return false;
            }
            kept.Add(value);
            return true;
        }

        private static bool Failed(WebLingoRuntimeError? error, out string? why)
        {
            why = error is null ? "The condition cannot be evaluated." : $"{error.Message} ({error.Code})";
            return false;
        }

        private bool TryBoolean(WebLingoValue value, WebLingoDebugOperator logic, out bool flag, out string? why)
        {
            value = heap.Held(value);
            (flag, why) = (value.Kind == WebLingoValueKind.Boolean && value.AsBoolean, null);
            if (value.Kind == WebLingoValueKind.Boolean) return true;
            why = $"'{(logic == WebLingoDebugOperator.And ? "&&" : "||")}' takes Booleans, not {WebLingoValueFormatter.Describe(value, heap)}.";
            return false;
        }

        /// <summary>The name a class's operator for an arithmetic operator or an ordering has; null for equality, which has none.</summary>
        private static string? OperatorNameOf(WebLingoDebugOperator op) => op switch
        {
            WebLingoDebugOperator.Add => "operator+",
            WebLingoDebugOperator.Subtract => "operator-",
            WebLingoDebugOperator.Multiply => "operator*",
            WebLingoDebugOperator.Divide => "operator/",
            WebLingoDebugOperator.Remainder => "operator%",
            WebLingoDebugOperator.IntegerDivide => "operator\\",
            WebLingoDebugOperator.Less => "operator<",
            WebLingoDebugOperator.LessOrEqual => "operator<=",
            WebLingoDebugOperator.Greater => "operator>",
            WebLingoDebugOperator.GreaterOrEqual => "operator>=",
            _ => null
        };

        /// <summary>Whether a function is a native member that only calls its built-in, that built-in; false for one written in WebLingo.</summary>
        private bool TryNative(WebLingoValue function, out IWebLingoBuiltinFunction builtin)
        {
            builtin = null!;
            if (function.Kind != WebLingoValueKind.Function) return false;
            var called = module.Functions[heap.GetClosure(function).Function];
            if (called.NativeBuiltin < 0 || called.NativeResult != WebLingoNativeResult.Result) return false;
            builtin = builtins[called.NativeBuiltin];
            return true;
        }

        private bool TryInvoke(IWebLingoBuiltinFunction builtin, WebLingoValue[] arguments, out WebLingoValue value, out string? why)
        {
            why = null;
            try
            {
                if (builtin.TryInvoke(arguments, heap, out value, out var error)) return true;
                return Failed(error, out why);
            }
            catch (Exception exception)
            {
                value = WebLingoValue.Null;
                why = $"'{builtin.Name}' failed: {exception.Message}";
                return false;
            }
        }

        private WebLingoValue DebugLocalValue(WebLingoValue value, string? exportName)
        {
            if (exportName is null) return value;
            // A function using this import captures the module in a cell. Inspect the live export without running script code.
            if (value.Kind == WebLingoValueKind.Cell)
            {
                if (!heap.TryReadCell(value, out var module)) return value;
                value = module;
            }
            return value.Kind == WebLingoValueKind.Module && heap.TryGetExport(value, exportName, out var export)
                ? export : WebLingoValue.Missing;
        }

        private WebLingoDebugVariable DescribeVariable(string name, WebLingoValue value, bool expand)
        {
            if (value.Kind == WebLingoValueKind.Cell && !heap.TryReadCell(value, out value))
                return new(name, "<uninitialized>", "");
            if (value.Kind == WebLingoValueKind.Missing) return new(name, "<missing>", "");

            var held = heap.Held(value);
            var kind = held.Kind;
            var count = kind switch
            {
                WebLingoValueKind.Array => heap.GetArray(held).Count,
                WebLingoValueKind.Map => heap.MapCount(held),
                WebLingoValueKind.Set => heap.SetCount(held),
                WebLingoValueKind.Instance => heap.FieldCount(held),
                WebLingoValueKind.Bytes => heap.GetBytes(held).Length,
                WebLingoValueKind.BytesBuilder => heap.BuilderBytes(held).Length,
                _ => -1
            };
            var type = value.Kind == WebLingoValueKind.Instance ? heap.ClassName(heap.ClassOf(value)) : kind.ToString();
            var preview = count >= 0 ? $"{type} ({count})" : kind switch
            {
                WebLingoValueKind.String => WebLingoValueFormatter.Quote(Abbreviate(heap.GetString(held))),
                WebLingoValueKind.Regex => "/" + Abbreviate(heap.GetRegex(held).Pattern) + "/",
                _ => Abbreviate(WebLingoValueFormatter.Format(held, heap))
            };

            List<WebLingoDebugVariable> children = [];
            if (expand && kind is WebLingoValueKind.Array or WebLingoValueKind.Map or WebLingoValueKind.Instance or WebLingoValueKind.Set)
            {
                for (var i = 0; i < Math.Min(count, 32); i++)
                {
                    var (label, child) = kind switch
                    {
                        WebLingoValueKind.Map => MapItem(held, i),
                        WebLingoValueKind.Instance => heap.FieldAt(held, i),
                        WebLingoValueKind.Set => ($"[{i}]", heap.SetValueAt(held, i)),
                        _ => ($"[{i}]", heap.GetArray(held)[i])
                    };
                    children.Add(DescribeVariable(label, child, expand: false));
                }
                if (count > 32) children.Add(new("…", $"{count - 32} more", ""));
            }
            return new(name, preview, type) { Children = children };
        }

        private (string Name, WebLingoValue Value) MapItem(WebLingoValue map, int index)
        {
            var (key, value) = heap.MapEntryAt(map, index);
            return (DescribeVariable("", key, expand: false).Value, value);
        }

        private static string Abbreviate(string value) =>
            value.Length <= 160 ? value : value[..(char.IsHighSurrogate(value[159]) ? 159 : 160)] + "…";

        /// <summary>A cell's value; WL2004 if it has none yet, which only a hoisted function can meet (section 3.5).</summary>
        private WebLingoRuntimeError? ReadCell(WebLingoValue cell, WebLingoFunction? owner, int register, out WebLingoValue value)
        {
            if (heap.TryReadCell(cell, out value)) return null;
            return ReadBeforeInitializationError(owner, register);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WebLingoRuntimeError ReadBeforeInitializationError(WebLingoFunction? owner, int register)
        {
            var name = owner?.LocalNames is { } names && register < names.Count ? $"'{names[register]}'" : "A variable";
            return new WebLingoRuntimeError(WebLingoDiagnosticCodes.ReadBeforeInitialization,
                $"{name} is used by a function called before its declaration has run.");
        }

        /// <summary>
        /// Arithmetic: two int64s, without overflow, or two binary64s, here; anything else, and every error, by
        /// <see cref="WebLingoOperators"/>, which gives the same results.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool Arithmetic(WebLingoOpCode opCode, WebLingoValue[] registers, int regBase, in WebLingoInstruction ins, WebLingoValue right,
            out WebLingoRuntimeError? error)
        {
            var left = registers[regBase + ins.B];
            error = null;
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                var (a, b) = (left.AsInt64, right.AsInt64);
                switch (opCode)
                {
                    case WebLingoOpCode.Add:
                    {
                        var sum = unchecked(a + b);
                        if (((a ^ sum) & (b ^ sum)) >= 0) return Done(WebLingoValue.FromInt64(sum), registers, regBase + ins.A);
                        break;
                    }
                    case WebLingoOpCode.Subtract:
                    {
                        var difference = unchecked(a - b);
                        if (((a ^ b) & (a ^ difference)) >= 0) return Done(WebLingoValue.FromInt64(difference), registers, regBase + ins.A);
                        break;
                    }
                    case WebLingoOpCode.Multiply:
                    {
                        var high = Math.BigMul(a, b, out var low);
                        if (high == low >> 63) return Done(WebLingoValue.FromInt64(low), registers, regBase + ins.A);
                        break;
                    }
                    case WebLingoOpCode.Remainder:
                        if (b is 0 or -1) break;
                        return Done(WebLingoValue.FromInt64(a % b), registers, regBase + ins.A);
                    case WebLingoOpCode.IntegerDivide:
                        if (b is 0 or -1) break;
                        return Done(WebLingoValue.FromInt64(a / b), registers, regBase + ins.A);
                    default:
                        return Done(WebLingoValue.FromBinary64((double)a / b), registers, regBase + ins.A);
                }
            }
            else if (opCode == WebLingoOpCode.Add && left.Kind == WebLingoValueKind.String && right.Kind == WebLingoValueKind.String)
            {
                return heap.TryAllocateStringConcat(left, right, out registers[regBase + ins.A], out error);
            }
            else if (opCode != WebLingoOpCode.IntegerDivide && left.Kind == WebLingoValueKind.Binary64 && right.Kind == WebLingoValueKind.Binary64)
            {
                var (x, y) = (left.AsBinary64, right.AsBinary64);
                return Done(WebLingoValue.FromBinary64(opCode switch
                {
                    WebLingoOpCode.Add => x + y,
                    WebLingoOpCode.Subtract => x - y,
                    WebLingoOpCode.Multiply => x * y,
                    WebLingoOpCode.Remainder => x % y,
                    _ => x / y
                }), registers, regBase + ins.A);
            }
            return ArithmeticOtherwise(opCode, registers, regBase, ins, left, right, out error);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool ArithmeticOtherwise(WebLingoOpCode opCode, WebLingoValue[] registers, int regBase, in WebLingoInstruction ins,
            WebLingoValue left, WebLingoValue right, out WebLingoRuntimeError? error)
        {
            error = null;
            if ((left.Kind == WebLingoValueKind.Instance || right.Kind == WebLingoValueKind.Instance || left.HasClass || right.HasClass)
                && TryOperator(opCode, left, right))
            {
                _operatorResult = ins.A;
                return false;
            }
            if (!WebLingoOperators.TryBinary(ArithmeticOf(opCode), left, right, heap, out var value, out error)) return false;
            registers[regBase + ins.A] = value;
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool IntegerDivide(WebLingoValue[] registers, int regBase, in WebLingoInstruction ins, out WebLingoRuntimeError? error) =>
            Arithmetic(WebLingoOpCode.IntegerDivide, registers, regBase, ins, registers[regBase + ins.C], out error);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool Compare(WebLingoOpCode opCode, WebLingoValue[] registers, int regBase, in WebLingoInstruction ins, WebLingoValue right,
            out WebLingoRuntimeError? error)
        {
            var left = registers[regBase + ins.B];
            error = null;
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                var (a, b) = (left.AsInt64, right.AsInt64);
                return Done(WebLingoValue.FromBoolean(opCode switch
                {
                    WebLingoOpCode.Equal => a == b,
                    WebLingoOpCode.NotEqual => a != b,
                    WebLingoOpCode.Less => a < b,
                    WebLingoOpCode.LessOrEqual => a <= b,
                    WebLingoOpCode.Greater => a > b,
                    _ => a >= b
                }), registers, regBase + ins.A);
            }
            if (left.Kind == WebLingoValueKind.String && right.Kind == WebLingoValueKind.String)
            {
                if (opCode is WebLingoOpCode.Equal or WebLingoOpCode.NotEqual)
                {
                    var eq = heap.StringEquals(left, right);
                    return Done(WebLingoValue.FromBoolean(opCode == WebLingoOpCode.Equal ? eq : !eq), registers, regBase + ins.A);
                }
                var cmp = heap.CompareStrings(left, right);
                return Done(WebLingoValue.FromBoolean(opCode switch
                {
                    WebLingoOpCode.Less => cmp < 0,
                    WebLingoOpCode.LessOrEqual => cmp <= 0,
                    WebLingoOpCode.Greater => cmp > 0,
                    _ => cmp >= 0
                }), registers, regBase + ins.A);
            }
            if (left.Kind == WebLingoValueKind.Binary64 && right.Kind == WebLingoValueKind.Binary64)
            {
                var (x, y) = (left.AsBinary64, right.AsBinary64);
                return Done(WebLingoValue.FromBoolean(opCode switch
                {
                    WebLingoOpCode.Equal => x == y,
                    WebLingoOpCode.NotEqual => x != y,
                    WebLingoOpCode.Less => x < y,
                    WebLingoOpCode.LessOrEqual => x <= y,
                    WebLingoOpCode.Greater => x > y,
                    _ => x >= y
                }), registers, regBase + ins.A);
            }
            return CompareOtherwise(opCode, registers, regBase, ins, left, right, out error);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool CompareOtherwise(WebLingoOpCode opCode, WebLingoValue[] registers, int regBase, in WebLingoInstruction ins,
            WebLingoValue left, WebLingoValue right, out WebLingoRuntimeError? error)
        {
            error = null;
            if ((left.Kind == WebLingoValueKind.Instance || right.Kind == WebLingoValueKind.Instance || left.HasClass || right.HasClass)
                && TryOperator(opCode, left, right))
            {
                _operatorResult = ins.A;
                return false;
            }
            if (!WebLingoOperators.TryCompare(ComparisonOf(opCode), left, right, heap, out var value, out error)) return false;
            registers[regBase + ins.A] = value;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Done(WebLingoValue value, WebLingoValue[] registers, int index)
        {
            registers[index] = value;
            return true;
        }

        /// <summary>
        /// Begins disposing an instance, for <c>x.dispose()</c> or a using's end (section 3.7): its dispose methods, to run
        /// on it in turn, or <c>null</c> if its disposal has begun already. Disposal gives them no arguments, so a call
        /// with some, or a dispose method that takes some, is WL2006.
        /// </summary>
        private WebLingoRuntimeError? BeginDisposal(WebLingoValue instance, int argumentCount, WebLingoFunction? usingIn, out WebLingoValue[]? chain)
        {
            chain = null;
            _asyncDisposal = false;
            if (argumentCount != 0)
            {
                return new WebLingoRuntimeError(WebLingoDiagnosticCodes.WrongArgumentCount, $"'dispose' takes no arguments, not {argumentCount}.");
            }
            if (instance.Kind == WebLingoValueKind.Instance)
            {
                // An async dispose method makes the disposal async, which a using awaits; one in a function that is not
                // async cannot, and is WL3001 before the disposal begins (section 3.8).
                foreach (var method in heap.DisposeChain(heap.ClassOf(instance)))
                {
                    var function = module.Functions[heap.GetClosure(method).Function];
                    if (!function.IsAsync) continue;
                    _asyncDisposal = true;
                    if (usingIn is { IsAsync: false })
                    {
                        return new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                            $"'{function.Name}' is async, and a function that is not async cannot await it at the end of its using.");
                    }
                }
            }
            if (!WebLingoMembers.TryBeginDisposal(instance, heap, out chain, out var error)) return error;
            if (chain is null)
            {
                _asyncDisposal = false;
                return null;
            }
            foreach (var method in chain)
            {
                var (index, _) = heap.GetClosure(method);
                var function = module.Functions[index];
                if (function.ParameterCount != 1) return WrongArgumentCount(function.Name, function.ParameterCount - 1, 0);
            }
            return null;
        }

        /// <summary>
        /// Makes the frame at <paramref name="depth"/> ready to run an instance's dispose methods in turn, the first by the
        /// call about to be made, the rest as each returns (section 3.7).
        /// </summary>
        private Frame Disposing(Frame[] frames, int depth, WebLingoValue[] chain, WebLingoValue instance)
        {
            var frame = frames[depth] ??= new Frame();
            frame.DisposeChain = chain;
            frame.DisposeNext = 1;
            frame.Closure1 = instance;
            if (_asyncDisposal)
            {
                // An async disposal is an async function's frame, whose task is the disposal's (section 3.8).
                frame.Task = frame.Closure3 = _newTask;
                frame.FirstRun = true;
                _newTask = WebLingoValue.Null;
            }
            return frame;
        }

        /// <summary>
        /// An async function's call makes its task (section 3.8), but for a disposal's frame, which has the disposal's,
        /// if it is async.
        /// </summary>
        private bool TryMakeTask(Frame[] frames, int depth, out WebLingoRuntimeError? error)
        {
            error = null;
            if (depth + 1 < frames.Length && frames[depth + 1] is { DisposeChain: not null }) return true;
            return heap.TryAllocateTask(out _newTask, out error);
        }

        /// <summary>
        /// An async disposal's last method has returned: its task completes, with <c>null</c>, or faults with the
        /// exception one of its methods threw, and is what the disposal gives (section 3.8).
        /// </summary>
        private void DisposalEnded(Frame frame)
        {
            var task = frame.Task;
            frame.Task = WebLingoValue.Null;
            frame.Closure3 = WebLingoValue.Null;
            if (frame.Holds)
            {
                TakeHeld(frame);
                _scheduler.Fault(task, _thrown, _thrownError, _origin);
                _thrown = WebLingoValue.Null;
                _thrownError = null;
            }
            else
            {
                _scheduler.Complete(task, WebLingoValue.Null);
            }
            _returned = task;
        }

        // The exception being thrown, while the frames are searched for its handler: a value, or a runtime error not
        // made a value yet, and where it was first thrown (WebLingoExceptions.Origin).
        private WebLingoValue _thrown;
        private WebLingoRuntimeError? _thrownError;
        private long _origin;

        // The calls the last exception was raised or thrown in, each an origin, the innermost first, and that exception's
        // origin, so that one nothing catches is reported with them (section 6.12, "Logging, parts", part 2).
        private long[]? _raisedStack;
        private long _raisedOrigin = WebLingoExceptions.Nowhere;

        /// <summary>The class Error, once the module has made it, which a caught runtime error becomes (section 3.7); a root.</summary>
        private readonly WebLingoValue[] _errorClass = new WebLingoValue[1];

        /// <summary>The class Object, once the module has made it, whose toString() every value has (section 3.7); a root.</summary>
        private readonly WebLingoValue[] _objectClass = new WebLingoValue[1];

        /// <summary>
        /// For each built-in, whether it writes text (<see cref="IWebLingoTextBuiltin"/>), and so is given a value's text with
        /// the toString() its instances override run, once a class has been given one (<c>heap.ToStringGiven</c>), as until
        /// then the formatter alone gives every text (section 3.7).
        /// </summary>
        private bool[] _texts = TextBuiltins(builtins);

        /// <summary>The execution's tasks (section 3.8), made when it starts; the program's own task, if its top level awaits, a root.</summary>
        private WebLingoScheduler _scheduler = null!;
        private readonly WebLingoValue[] _main = new WebLingoValue[1];
        /// <summary>A call's rest parameter, gathered before its frame is made, a root until its function takes it (section 3.5).</summary>
        private readonly WebLingoValue[] _rest = [WebLingoValue.Null];
        /// <summary>
        /// The instance <c>new</c> made last, a root until its constructor's frame holds it, since what the call makes
        /// before that frame, a rest parameter's array or an async constructor's task, may collect; no program's code
        /// runs in between, so that one is enough.
        /// </summary>
        private readonly WebLingoValue[] _made = [WebLingoValue.Null];
        /// <summary>The call a spread instruction is, once its array's elements are in place (section 3.5).</summary>
        private readonly WebLingoInstruction[] _spread = new WebLingoInstruction[1];

        /// <summary>
        /// A class's operator that an arithmetic or a comparison found (section 3.7), with its operands, and, on the
        /// register VM, where its result goes: called as a function, from where the operation's failure leads.
        /// </summary>
        private WebLingoValue _operator;
        private readonly WebLingoValue[] _operands = new WebLingoValue[2];
        private int _operatorResult;
        private int _operatorCount = 2;

        /// <summary>A call that an operation leaves to where its failure leads: a file's function, which an import runs.</summary>
        private void Pend(WebLingoValue callee, int count, int result)
        {
            _operator = callee;
            _operatorCount = count;
            _operatorResult = result;
        }

        /// <summary>What a pending call runs on: a property's target (section 3.7).</summary>
        private WebLingoValue _pendingSelf;

        /// <summary>
        /// A property's getter, or its setter, with <paramref name="value"/>, that a member's read or assignment failed
        /// with (<see cref="WebLingoMembers.Getter"/>, <see cref="WebLingoMembers.Setter"/>): pending, called on the
        /// property's target, its result going to <paramref name="result"/> (section 3.7); nothing for another failure.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void PendAccessor(WebLingoRuntimeError? error, WebLingoValue accessor, WebLingoValue self, WebLingoValue value, int result)
        {
            var setter = ReferenceEquals(error, WebLingoMembers.Setter);
            if (!setter && !ReferenceEquals(error, WebLingoMembers.Getter)) return;
            Pend(accessor, setter ? 1 : 0, result);
            _operands[0] = value;
            _pendingSelf = self;
        }

        /// <summary>
        /// An indexer's getter, with <paramref name="index"/>, or its setter, with the index and <paramref name="value"/>,
        /// that an index's read or assignment failed with (<see cref="WebLingoMembers.Getter"/>,
        /// <see cref="WebLingoMembers.Setter"/>): pending, called on the target, its result going to
        /// <paramref name="result"/> (section 3.9); nothing for another failure.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void PendIndexer(WebLingoRuntimeError? error, WebLingoValue accessor, WebLingoValue self, WebLingoValue index,
            WebLingoValue value, int result)
        {
            var setter = ReferenceEquals(error, WebLingoMembers.Setter);
            if (!setter && !ReferenceEquals(error, WebLingoMembers.Getter)) return;
            Pend(accessor, setter ? 2 : 1, result);
            _operands[0] = index;
            _operands[1] = value;
            _pendingSelf = self;
        }

        /// <summary>The name of the operator a class may declare for an operation, or null for one it may not.</summary>
        private static string? OperatorName(WebLingoOpCode opCode) => opCode switch
        {
            WebLingoOpCode.Add => "operator+",
            WebLingoOpCode.Subtract => "operator-",
            WebLingoOpCode.Multiply => "operator*",
            WebLingoOpCode.Divide => "operator/",
            WebLingoOpCode.Remainder => "operator%",
            WebLingoOpCode.IntegerDivide => "operator\\",
            WebLingoOpCode.Less => "operator<",
            WebLingoOpCode.LessOrEqual => "operator<=",
            WebLingoOpCode.Greater => "operator>",
            WebLingoOpCode.GreaterOrEqual => "operator>=",
            _ => null
        };

        /// <summary>Whether an operation on two values calls a class's operator (section 3.7), which it then keeps.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryOperator(WebLingoOpCode opCode, WebLingoValue left, WebLingoValue right)
        {
            if (OperatorName(opCode) is not { } name || !WebLingoMembers.TryFindOperator(name, left, right, heap, out _operator)) return false;
            _operands[0] = left;
            _operands[1] = right;
            _operatorCount = 2;
            return true;
        }

        /// <summary>
        /// The program's files' instances, once each has begun to run, and the closures of their functions, which run them
        /// (section 3.9); roots.
        /// </summary>
        private WebLingoModuleTable _modules = null!;

        /// <summary>What finds and compiles a module the program imports while it runs (section 3.9).</summary>
        public IWebLingoModuleLoader? Loader { get; init; }

        /// <summary>What finds and compiles a component the program renders (section 13).</summary>
        public IWebLingoModuleLoader? Components { get; init; }

        /// <summary>The values that modules imported while the program runs bring, their constants; a root.</summary>
        private readonly List<WebLingoValue> _linked = [];

        /// <summary>The built-in classes such a module declares again, and the program's of each, which making it gives.</summary>
        private Dictionary<WebLingoClassInfo, WebLingoValue>? _madeAlready;

        /// <summary>
        /// <c>Module.import(path, values)</c> (section 3.9): a task, which completes with the module's instance once it has
        /// run; null when a call is pending that gives one: the module's function, if the program has its file, or its
        /// compiled import's entry, joined to the program, if not. Its path is found from the importing file's folder.
        /// </summary>
        private WebLingoValue ImportedWhileRunning(WebLingoValue path, WebLingoValue values, bool anew, int result,
            WebLingoFunction function, out WebLingoRuntimeError? error)
        {
            error = null;
            if (path.Kind != WebLingoValueKind.String)
            {
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                    $"A module's path is a string, not {WebLingoValueFormatter.Describe(path, heap)}.");
                return WebLingoValue.Null;
            }
            var text = heap.GetString(path);
            var importer = function.Source ?? (module.Units.Count > 0 ? module.Units[0].Name : module.Name);
            var loader = anew ? Components : Loader;
            string? why = anew ? "this host renders no components" : "this host imports no modules while a program runs";
            if (loader is null || !loader.TryResolve(importer, text, out var name, out why))
            {
                error = anew
                    ? new WebLingoRuntimeError(WebLingoDiagnosticCodes.ComponentNotFound,
                        $"The component '{text}' cannot be rendered: {why}.")
                    : new WebLingoRuntimeError(WebLingoDiagnosticCodes.ModuleNotFound, $"The module '{text}' cannot be imported: {why}.");
                return WebLingoValue.Null;
            }
            var unit = UnitNamed(name);
            if (unit < 0)
            {
                // A file the program has not: compiled, with the files it imports, and joined to the program, whose entry
                // imports it with the values given; a component's checked first, as a render's are (section 13).
                if (loader.Compile(name, out var failure) is not { } compiled)
                {
                    var notFound = anew ? WebLingoDiagnosticCodes.ComponentNotFound : WebLingoDiagnosticCodes.ModuleNotFound;
                    var what = anew ? "component" : "module";
                    error = new WebLingoRuntimeError(failure?.Code ?? notFound,
                        $"The {what} '{text}' does not compile: {failure?.Message ?? "it cannot be read"}");
                    return WebLingoValue.Null;
                }
                if (!TryLink(compiled, out var entry, out error)) return WebLingoValue.Null;
                Debugger?.ModuleLoaded(compiled);
                if (anew && UnitNamed(name) is var joined and >= 0
                    && !_modules.TryFind(joined, name, module.Units[joined].Parameters, values, out _, out error, anew: true))
                {
                    return WebLingoValue.Null;
                }
                _operands[0] = values;
                Pend(entry, 1, result);
                return WebLingoValue.Null;
            }
            var info = module.Units[unit];
            if (!_modules.TryFind(unit, info.Name, info.Parameters, values, out var instance, out error, anew))
            {
                return WebLingoValue.Null;
            }
            if (anew && _unitClosures[unit].Kind != WebLingoValueKind.Function)
            {
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.ComponentNotFound,
                    $"The component '{text}' cannot be rendered: it is the program's own file.");
                return WebLingoValue.Null;
            }
            var ran = instance.Kind == WebLingoValueKind.Module || _unitClosures[unit].Kind != WebLingoValueKind.Function;
            if (!anew && ran)
            {
                // A file that has run, or is running, for these values: a task already complete with its instance.
                if (!heap.TryAllocateTask(out var task, out error)) return WebLingoValue.Null;
                _scheduler.Complete(task, instance);
                return task;
            }
            if (info.Parameters.Count > 0 && values.Kind == WebLingoValueKind.Null && !heap.TryAllocateMap([], 0, 0, out values, out error))
            {
                return WebLingoValue.Null;
            }
            if (anew) _modules.RunAnew();
            _operands[0] = values;
            Pend(_unitClosures[unit], info.Parameters.Count > 0 ? 1 : 0, result);
            return WebLingoValue.Null;
        }

        /// <summary>
        /// The values the host gives the program's parameters, a map of strings in the entry point's first register: each a
        /// parameter's, and every parameter without a default given (WL2016 otherwise, which ends the execution as it starts).
        /// </summary>
        private bool TryGiveParameters(WebLingoValue[] first)
        {
            var entries = new WebLingoValue[2 * context.Parameters.Count];
            heap.AddRoots(entries); // While its strings are made, which may collect.
            try
            {
                return TryGiveParameters(first, entries);
            }
            finally
            {
                heap.RemoveLastRoots(entries);
            }
        }

        private bool TryGiveParameters(WebLingoValue[] first, WebLingoValue[] entries)
        {
            var count = 0;
            WebLingoRuntimeError? error = null;
            foreach (var (name, value) in context.Parameters)
            {
                var declared = false;
                foreach (var parameter in module.Parameters) declared |= parameter.Name == name;
                if (!declared)
                {
                    error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.ModuleParameter, $"'{name}' is not a parameter of the program.");
                    break;
                }
                if (!heap.TryAllocateString(name, out entries[2 * count], out error)
                    || !heap.TryAllocateString(value, out entries[2 * count + 1], out error))
                {
                    break;
                }
                count++;
            }
            foreach (var parameter in module.Parameters)
            {
                if (error is not null || parameter.HasDefault || context.Parameters.ContainsKey(parameter.Name)) continue;
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.ModuleParameter, $"The program's parameter '{parameter.Name}' is not given.");
            }
            if (error is null && heap.TryAllocateMap(entries, 0, count, out first[0], out error)) return true;
            _ended = Failure(error!.Code, error.Message, new WebLingoSourceSpan(0, 0));
            return false;
        }

        /// <summary>The program's file of that name, by its index in its table of files, or -1.</summary>
        private int UnitNamed(string name)
        {
            for (var i = 0; i < module.Units.Count; i++)
            {
                if (module.Units[i].Name == name) return i;
            }
            return -1;
        }

        /// <summary>
        /// A module compiled as an import joined to the running program (section 3.9): its functions, constants, built-ins
        /// and classes added to the program's, its instructions' indices moved to where they now are, its files added but for
        /// those the program has, whose own it keeps, and its built-in classes the program's where the program has them.
        /// Gives the closure of its entry, which imports its file with the values it is given.
        /// </summary>
        private bool TryLink(WebLingoCompiledModule import, out WebLingoValue entry, out WebLingoRuntimeError? error)
        {
            entry = WebLingoValue.Null;
            var verification = new WebLingoBytecodeVerifier().Verify(import);
            if (!import.IsImport || !verification.IsValid)
            {
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.BytecodeVerificationFailure,
                    $"The imported module failed verification: {verification.Error ?? "it is not an import's"}");
                return false;
            }
            foreach (var function in import.Functions)
            {
                if (function.RegisterCount <= context.Resources.MaxRegisters) continue;
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.BudgetExceeded,
                    $"'{function.Name}' needs {function.RegisterCount} registers; this execution allows {context.Resources.MaxRegisters}.");
                return false;
            }
            var (functionBase, constantBase, classBase, builtinBase) = (module.Functions.Count, module.Constants.Count, module.Classes.Count, builtins.Length);

            var addedBuiltins = new IWebLingoBuiltinFunction[import.Imports.Count];
            for (var i = 0; i < addedBuiltins.Length; i++)
            {
                var wanted = import.Imports[i];
                if (WebLingoIntrinsicBuiltins.TryResolve(context.Services, wanted.Name, out var builtin) && builtin.Arity == wanted.Arity)
                {
                    addedBuiltins[i] = builtin;
                    continue;
                }
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.UndefinedIdentifier,
                    $"This host has no built-in '{wanted.Name}' taking {wanted.Arity} arguments.");
                return false;
            }
            var addedConstants = new WebLingoValue[import.Constants.Count];
            var addedNameMembers = new WebLingoMember[import.Constants.Count];
            var addedNameTexts = new string[import.Constants.Count];
            var addedNameIds = new int[import.Constants.Count];
            for (var i = 0; i < addedConstants.Length; i++)
            {
                var constant = import.Constants[i];
                if (constant.Kind == WebLingoConstantKind.String)
                {
                    addedNameMembers[i] = WebLingoMembers.Find(constant.Text!);
                    var internedText = Text(constant.Text!);
                    addedNameTexts[i] = internedText;
                    addedNameIds[i] = heap.InternNameId(internedText);
                    if (!heap.TryAllocateString(constant.Text!, out addedConstants[i], out error)) return false;
                    heap.ScalarCount(addedConstants[i]);
                    _linked.Add(addedConstants[i]);
                    continue;
                }
                if (constant.Kind == WebLingoConstantKind.Decimal)
                {
                    if (!heap.TryAllocateDecimal(WebLingoValue.ParseDecimal(constant.Text!), out addedConstants[i], out error)) return false;
                    _linked.Add(addedConstants[i]);
                    continue;
                }
                addedConstants[i] = constant.Kind == WebLingoConstantKind.Int64
                    ? WebLingoValue.FromInt64(constant.Bits)
                    : WebLingoValue.FromBinary64Bits(constant.Bits);
            }

            var owned = _joinedOwned ??= [];

            // Its files: the program's where it has them by name, else new ones.
            var units = new List<WebLingoUnitInfo>(module.Units);
            owned.Add(units);
            var unitMap = new int[import.Units.Count];
            for (var i = 0; i < unitMap.Length; i++)
            {
                var unit = import.Units[i];
                var existing = i == 0 ? -1 : UnitNamed(unit.Name);
                unitMap[i] = existing >= 0 ? existing : units.Count;
                if (existing < 0)
                {
                    var clonedUnit = unit with { Function = unit.Function >= 0 ? unit.Function + functionBase : -1 };
                    owned.Add(clonedUnit);
                    units.Add(clonedUnit);
                }
            }

            WebLingoInstruction[] Relocated(IReadOnlyList<WebLingoInstruction> code)
            {
                var moved = new WebLingoInstruction[code.Count];
                for (var i = 0; i < moved.Length; i++)
                {
                    var ins = code[i];
                    moved[i] = ins.OpCode switch
                    {
                        WebLingoOpCode.LoadConstant or WebLingoOpCode.SetMember or WebLingoOpCode.SetField or WebLingoOpCode.CallMethod
                            => ins with { B = ins.B + constantBase },
                        WebLingoOpCode.GetMember or WebLingoOpCode.GetField or WebLingoOpCode.AddConstant or WebLingoOpCode.SubtractConstant or WebLingoOpCode.MultiplyConstant or WebLingoOpCode.RemainderConstant or WebLingoOpCode.EqualConstant or WebLingoOpCode.NotEqualConstant or WebLingoOpCode.LessConstant or WebLingoOpCode.LessOrEqualConstant or WebLingoOpCode.GreaterConstant or WebLingoOpCode.GreaterOrEqualConstant => ins with { C = ins.C + constantBase },
                        WebLingoOpCode.GetSuper => ins with { D = ins.D + constantBase },
                        WebLingoOpCode.CallBuiltin or WebLingoOpCode.LoadBuiltin => ins with { B = ins.B + builtinBase },
                        WebLingoOpCode.MakeClosure => ins with { B = ins.B + functionBase },
                        WebLingoOpCode.MakeClass or WebLingoOpCode.Extend => ins with { B = ins.B + classBase },
                        WebLingoOpCode.RegisterUnit => ins with { A = unitMap[ins.A] },
                        WebLingoOpCode.MakeModule or WebLingoOpCode.Import => ins with { B = unitMap[ins.B] },
                        _ => ins
                    };
                }
                return moved;
            }

            var functions = new List<WebLingoFunction>(module.Functions);
            owned.Add(functions);
            var addedCount = import.EntryPoint.Code.Count;
            foreach (var function in import.Functions) addedCount += function.Code.Count;
            var oldCodeLen = _allCode.Length;
            var allCode2 = new WebLingoInstruction[oldCodeLen + addedCount];
            Array.Copy(_allCode, allCode2, oldCodeLen);
            var newFuncCount = import.Functions.Count + 1;
            var addedOffsets = new int[module.Functions.Count + newFuncCount];
            var addedLengths = new int[module.Functions.Count + newFuncCount];
            var codeCursor = oldCodeLen;
            var funcIdx = module.Functions.Count;
            foreach (var function in import.Functions)
            {
                // A native member's built-in, which a call runs in the member's place, moved as its instructions' are: by
                // the module's own count it named one of the program's, writeLn writing the instance (29 November 2026).
                var builtin = function.NativeBuiltin;
                if (builtin < 0)
                {
                    functions.Add(function);
                }
                else
                {
                    var clonedFn = function with { NativeBuiltin = builtin + builtinBase };
                    owned.Add(clonedFn);
                    functions.Add(clonedFn);
                }
                var relocated = Relocated(function.Code);
                addedOffsets[funcIdx] = codeCursor;
                addedLengths[funcIdx] = relocated.Length;
                Array.Copy(relocated, 0, allCode2, codeCursor, relocated.Length);
                codeCursor += relocated.Length;
                funcIdx++;
            }
            var entryIndex = functions.Count;
            var entryFn = import.EntryPoint with { Name = "import", Source = import.Units.Count > 1 ? import.Units[1].Name : null };
            owned.Add(entryFn);
            functions.Add(entryFn);
            var relocatedEntry = Relocated(import.EntryPoint.Code);
            addedOffsets[funcIdx] = codeCursor;
            addedLengths[funcIdx] = relocatedEntry.Length;
            Array.Copy(relocatedEntry, 0, allCode2, codeCursor, relocatedEntry.Length);

            WebLingoClassMethod Moved(WebLingoClassMethod method) => method with { Function = method.Function + functionBase };
            var classes = new List<WebLingoClassInfo>(module.Classes);
            owned.Add(classes);
            foreach (var info in import.Classes)
            {
                var methods = new List<WebLingoClassMethod>();
                owned.Add(methods);
                foreach (var method in info.Methods) methods.Add(Moved(method));
                var statics = new List<WebLingoClassMethod>();
                owned.Add(statics);
                foreach (var method in info.StaticMethods) statics.Add(Moved(method));
                var clonedClass = info with { Constructor = info.Constructor >= 0 ? info.Constructor + functionBase : -1, Methods = methods, StaticMethods = statics };
                owned.Add(clonedClass);
                classes.Add(clonedClass);
            }

            // Its built-in classes: the program's, where the program has made them, else its own, which become the program's.
            var madeAlready = _madeAlready ?? new Dictionary<WebLingoClassInfo, WebLingoValue>(ReferenceEqualityComparer.Instance);
            int Role(int programs, int imports, WebLingoValue made)
            {
                if (imports < 0) return programs;
                if (programs >= 0 && made.Kind == WebLingoValueKind.Class) madeAlready[classes[imports + classBase]] = made;
                return programs >= 0 ? programs : imports + classBase;
            }
            var valueClasses = new List<int>();
            owned.Add(valueClasses);
            for (var i = 0; i < Math.Max(module.ValueClasses.Count, import.ValueClasses.Count); i++)
            {
                var programs = i < module.ValueClasses.Count ? module.ValueClasses[i] : -1;
                var imports = i < import.ValueClasses.Count ? import.ValueClasses[i] : -1;
                valueClasses.Add(Role(programs, imports, i < _valueClasses.Length ? _valueClasses[i] : WebLingoValue.Null));
            }
            var objectClass = Role(module.ObjectClass, import.ObjectClass, _objectClass[0]);
            var errorClass = Role(module.ErrorClass, import.ErrorClass, _errorClass[0]);
            var errorClasses = new List<WebLingoErrorClass>(module.ErrorClasses);
            owned.Add(errorClasses);
            foreach (var kind in import.ErrorClasses)
            {
                var programs = -1;
                for (var i = 0; i < errorClasses.Count && programs < 0; i++)
                {
                    if (errorClasses[i].Code == kind.Code) programs = i;
                }
                if (programs >= 0)
                {
                    Role(errorClasses[programs].Class, kind.Class, _errorClasses[programs]);
                    continue;
                }
                if (errorClasses.Count == _errorClasses.Length)
                {
                    error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.BudgetExceeded, "The program has too many kinds of runtime errors' classes.");
                    return false;
                }
                errorClasses.Add(kind with { Class = kind.Class + classBase });
            }

            var constants2 = new WebLingoValue[constants.Length + addedConstants.Length];
            Array.Copy(constants, constants2, constants.Length);
            Array.Copy(addedConstants, 0, constants2, constants.Length, addedConstants.Length);
            var nameMembers2 = new WebLingoMember[nameMembers.Length + addedNameMembers.Length];
            Array.Copy(nameMembers, nameMembers2, nameMembers.Length);
            Array.Copy(addedNameMembers, 0, nameMembers2, nameMembers.Length, addedNameMembers.Length);
            var nameTexts2 = new string[nameTexts.Length + addedNameTexts.Length];
            Array.Copy(nameTexts, nameTexts2, nameTexts.Length);
            Array.Copy(addedNameTexts, 0, nameTexts2, nameTexts.Length, addedNameTexts.Length);
            var nameIds2 = new int[nameIds.Length + addedNameIds.Length];
            Array.Copy(nameIds, nameIds2, nameIds.Length);
            Array.Copy(addedNameIds, 0, nameIds2, nameIds.Length, addedNameIds.Length);
            var memberSites2 = new MemberSite[allCode2.Length];
            Array.Copy(_memberSites, memberSites2, _memberSites.Length);
            var builtins2 = new IWebLingoBuiltinFunction[builtins.Length + addedBuiltins.Length];
            Array.Copy(builtins, builtins2, builtins.Length);
            Array.Copy(addedBuiltins, 0, builtins2, builtins.Length, addedBuiltins.Length);
            var constantInfos = new List<WebLingoConstant>(module.Constants);
            owned.Add(constantInfos);
            constantInfos.AddRange(import.Constants);
            var imports2 = new List<WebLingoImport>(module.Imports);
            owned.Add(imports2);
            imports2.AddRange(import.Imports);

            module = module with
            {
                Constants = constantInfos,
                Imports = imports2,
                Functions = functions,
                Classes = classes,
                Units = units,
                ValueClasses = valueClasses,
                ObjectClass = objectClass,
                ErrorClass = errorClass,
                ErrorClasses = errorClasses
            };
            owned.Add(module);
            (constants, nameMembers, nameTexts, nameIds, builtins, _allCode, _memberSites) =
                (constants2, nameMembers2, nameTexts2, nameIds2, builtins2, allCode2, memberSites2);
            var oldCallablesCount = _callables.Length;
            _fastDivs = BuildFastDivs(constants2);
            if (Debugger is null)
            {
                for (var i = oldCallablesCount; i < functions.Count; i++)
                {
                    FuseCode(allCode2, addedOffsets[i], addedLengths[i], functions[i].Handlers, constants2, nameMembers2);
                }
            }
            _callables = Callables(functions, addedOffsets, addedLengths, oldCallablesCount, _callables);
            _texts = TextBuiltins(builtins);
            _builtin = BuiltinClasses(module);
            _madeAlready = madeAlready;
            while (_unitClosures.Count < units.Count) _unitClosures.Add(WebLingoValue.Null);
            _modules.Grow(units.Count);
            return heap.TryAllocateClosure(entryIndex, [], out entry, out error);
        }
        private readonly List<WebLingoValue> _unitClosures = [];
        private List<object>? _joinedOwned;

        /// <summary>A file's instance, from then on the one its imports get (section 3.9).</summary>
        private bool TryMakeModule(int unit, WebLingoValue[] values, int first, int count, out WebLingoValue made,
            out WebLingoRuntimeError? error)
        {
            var info = module.Units[unit];
            if (!heap.TryAllocateModule(info.Name, info.Exports, values, first, count, out made, out error)) return false;
            _modules.Made(unit, made);
            return true;
        }

        /// <summary>
        /// What <c>Import</c> gives at once: a file's instance, if it has begun to run for those values; else null, its
        /// function's call pending, given the values if it has parameters, its result to go to <paramref name="result"/>.
        /// </summary>
        private WebLingoValue Imported(int unit, WebLingoValue values, int result, out WebLingoRuntimeError? error)
        {
            var info = module.Units[unit];
            if (!_modules.TryFind(unit, info.Name, info.Parameters, values, out var instance, out error)) return WebLingoValue.Null;
            if (instance.Kind == WebLingoValueKind.Module) return instance;
            // A file with parameters given no values is given an empty map, which its function reads them from.
            if (info.Parameters.Count > 0 && values.Kind == WebLingoValueKind.Null && !heap.TryAllocateMap([], 0, 0, out values, out error))
            {
                return WebLingoValue.Null;
            }
            // A file with neither its instance nor a function that makes it, which only damaged bytecode imports.
            if (_unitClosures[unit].Kind != WebLingoValueKind.Function)
            {
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.BytecodeVerificationFailure,
                    $"The bytecode is invalid: file {unit} ('{info.Name}') is imported, but nothing makes its instance.");
                return WebLingoValue.Null;
            }
            _operands[0] = values;
            Pend(_unitClosures[unit], info.Parameters.Count > 0 ? 1 : 0, result);
            return WebLingoValue.Null;
        }

        /// <summary>What an <c>await</c> waits for, on its way to the code that suspends the frame.</summary>
        private WebLingoValue _awaited;

        /// <summary>What a failure to start, or the scheduler, ends the execution with (section 3.8).</summary>
        private WebLingoExecutionResult? _ended;

        /// <summary>A task made for an async function's call, on its way to the function's frame.</summary>
        private WebLingoValue _newTask;

        /// <summary>Whether the frame the scheduler resumed throws, at its await, rather than being given a value.</summary>
        private bool _resumedThrowing;

        /// <summary>Whether the disposal begun last has an async method (section 3.8).</summary>
        private bool _asyncDisposal;

        /// <summary>Whether a using's caller is to await its async disposal's task (<see cref="_awaited"/>).</summary>
        private bool _usingAwaits;

        /// <summary>A top level that awaits: an async function itself, whose task is the program's (section 3.8).</summary>
        private bool TryStartMain(Frame frame)
        {
            if (!heap.TryAllocateTask(out var task, out var error))
            {
                _ended = Failure(error!.Code, error.Message, new WebLingoSourceSpan(0, 0));
                return false;
            }
            _main[0] = frame.Task = frame.Closure3 = task;
            return true;
        }

        /// <summary>An async function's frame, about to run: its task, made for its call, which the call gives (section 3.8).</summary>
        private void Started(Frame called)
        {
            if (called.DisposeChain is not null) return;
            called.Task = called.Closure3 = _newTask;
            called.FirstRun = true;
            _newTask = WebLingoValue.Null;
        }

        /// <summary>An async function has returned (<see cref="_returned"/>): its task is done, and is what its call gives.</summary>
        private void Completed(Frame frame)
        {
            var task = frame.Task;
            frame.Task = WebLingoValue.Null;
            frame.Closure0 = WebLingoValue.Null;
            frame.Closure3 = WebLingoValue.Null;
            _scheduler.Complete(task, _returned);
            _returned = task;
        }

        /// <summary>An exception leaves an async function: its frame let go of, its task faults, and is what its call gives.</summary>
        private void Faulted(Frame frame)
        {
            Array.Clear(_regStack, frame.RegBase, frame.RegLength);
            var task = frame.Task;
            frame.Task = WebLingoValue.Null;
            frame.Closure0 = WebLingoValue.Null;
            frame.Closure1 = WebLingoValue.Null;
            frame.Closure2 = WebLingoValue.Null;
            frame.Closure3 = WebLingoValue.Null;
            frame.DisposeChain = null;
            frame.Holds = false;
            frame.HeldError = null;
            _scheduler.Fault(task, _thrown, _thrownError, _origin);
            _thrown = WebLingoValue.Null;
            _thrownError = null;
            _returned = task;
        }

        /// <summary>
        /// await: the frame's roots let go of, the frame kept by its task, with the values it holds, until what it awaits
        /// (<see cref="_awaited"/>) completes; the task is what its call gives, if it is still on its caller's stack.
        /// </summary>
        private void Suspend(Frame frame, Frame[] frames, int depth)
        {
            var waiting = heap.GetTask(frame.Task);
            if (_cancelling) Suspending(frame, frames, depth);
            var count = frame.RegLength;
            var saved = frame.SuspendedRegisters;
            if (saved is null || saved.Length < count) frame.SuspendedRegisters = saved = new WebLingoValue[count];
            Array.Copy(_regStack, frame.RegBase, saved, 0, count);
            Array.Clear(_regStack, frame.RegBase, count);
            var savedClosure = frame.SuspendedClosure ??= new WebLingoValue[4];
            savedClosure[0] = frame.Closure0;
            savedClosure[1] = frame.Closure1;
            savedClosure[2] = frame.Closure2;
            savedClosure[3] = frame.Closure3;
            waiting.Frame = frame;
            var roots = frame.WaitingRoots;
            if (roots is null || roots[0] != saved) frame.WaitingRoots = roots = [saved, savedClosure];
            waiting.FrameRoots = roots;
            _scheduler.Await(frame.Task, _awaited);
            _awaited = WebLingoValue.Null;
            _returned = frame.Task;
        }

        /// <summary>Restores a suspended async frame's saved registers and roots onto the bottom of the register stack.</summary>
        private void RestoreSuspended(Frame frame)
        {
            var count = frame.RegLength;
            if (count > _regStack.Length) GrowRegisters(count);
            if (count > _regHighWater) _regHighWater = count;
            frame.RegBase = 0;
            if (frame.SuspendedRegisters is { } saved)
            {
                Array.Copy(saved, 0, _regStack, 0, count);
                Array.Clear(saved, 0, count);
            }
            if (frame.SuspendedClosure is { } sc)
            {
                frame.Closure0 = sc[0];
                frame.Closure1 = sc[1];
                frame.Closure2 = sc[2];
                frame.Closure3 = sc[3];
                sc[0] = sc[1] = sc[2] = sc[3] = WebLingoValue.Null;
            }
        }

        /// <summary>
        /// An async function's first run has ended: its call gives its task (<see cref="_returned"/>) to its caller, or,
        /// for a toString() a text waits for, to that text, which this puts in <see cref="_text"/>, or, for a call a
        /// built-in's work waits for, to that work, in <see cref="_calls"/>.
        /// </summary>
        private void Gave(Frame frame, Frame[] frames, int depth)
        {
            var caller = frames[depth - 1];
            if (frame.Function.IsNative) frame.CalledFrom = RaisedAt(frames, depth - 1, caller.Pc - 1);
            frame.FirstRun = false;
            var waits = frame.Waiter;
            frame.Waiter = null;
            if (waits is CallsWaiting calls)
            {
                _calls = calls;
                return;
            }
            _text = (TextCall?)waits;
            if (waits is null)
            {
                if (frame.ResultRegister >= 0)
                {
                    _regStack[caller.RegBase + frame.ResultRegister] = _returned;
                }
                else
                {
                    // A using's disposal: the using awaits it.
                    _awaited = _returned;
                    _usingAwaits = true;
                }
                _returned = WebLingoValue.Null;
            }
        }

        /// <summary>
        /// Nothing runs on the VM's stack (section 3.8): the next ready task's frame resumes, at depth 0, its await given
        /// a value, or about to throw (<see cref="_resumedThrowing"/>), while timers complete, in order, when nothing is
        /// ready. False, with the end in <see cref="_ended"/>, once the top level is done, cancelled, or waits for what
        /// nothing will complete.
        /// </summary>
        /// <summary>While it waits: its frames, and how many instructions it has run, from which it goes on (section 6.6).</summary>
        private Frame[] _frames = [];
        private Frame? _resumeFrame;
        private long _executed;

        /// <summary>Whether <see cref="TryResume"/>'s false is a wait, not the execution's end.</summary>
        private bool _waits;

        /// <summary>
        /// Whether a worker's execution, its top level ended, goes on running its tasks (<see cref="WebLingoExecutionContext.IsWorker"/>),
        /// which <see cref="TryResume"/> then ends once none has work.
        /// </summary>
        private bool _drains;

        /// <summary>
        /// Whether the execution, a worker's, which has just ended with its top level, goes on, its tasks having work: it then
        /// resumes them, from the instructions it had run, ending once none has.
        /// </summary>
        public bool GoesOn(WebLingoExecutionResult ended)
        {
            if (!context.IsWorker || !_scheduler.HasWork) return false;
            _drains = true;
            _executed = ended.Instructions;
            return true;
        }

        private bool TryResume(Frame[] frames, WebLingoCancellationSignal? cancellation, long executed)
        {
            while (true)
            {
                // A cleanup underway goes on before anything else: the program's end is the cleanup's (part 3).
                if (_cancelling)
                {
                    var cleaning = CleanWaiting(frames, executed);
                    if (cleaning > 0) return true;
                    if (cleaning < 0) return false;
                }
                if (!_cancelling && !_drains && (_main[0].Kind != WebLingoValueKind.Task || heap.GetTask(_main[0]).State != WebLingoTaskState.Pending))
                {
                    _ended = Finish(executed);
                    return false;
                }
                if (!_cancelling && cancellation is { IsCancellationRequested: true })
                {
                    var cleaned = CleanWaiting(frames, executed);
                    if (cleaned > 0) return true;
                    if (cleaned < 0) return false;
                }
                if (_scheduler.TryTakeReady(out var resumption))
                {
                    var resumed = heap.GetTask(resumption.Task);
                    // A task the cancellation has taken out of its wait, resumed already, whose resumption came late.
                    if (resumed.Frame is not Frame frame) continue;
                    resumed.Frame = null;
                    resumed.FrameRoots = null;
                    RestoreSuspended(frame);
                    frames[0] = frame;
                    _resumedThrowing = resumption.Throws;
                    if (resumption.Throws) (_thrown, _thrownError, _origin) = (resumption.Value, resumption.Error, resumption.Origin);
                    // A timeout's error, which no instruction raised, is thrown from the await it reaches (section 3.8).
                    if (resumption.Throws && _origin == WebLingoExceptions.Nowhere)
                    {
                        _origin = frame.Function.IsNative && frame.CalledFrom != WebLingoExceptions.Nowhere ? frame.CalledFrom
                            : OriginOf(frame.Function, frame.Pc - 1);
                    }
                    else if (frame.AwaitDestination >= 0) _regStack[frame.AwaitDestination] = resumption.Value;
                    return true;
                }
                if (!_scheduler.TryAdvanceTime())
                {
                    if (_scheduler.Waiting)
                    {
                        _waits = true;
                        return false;
                    }
                    if (_drains)
                    {
                        // A worker's tasks, its top level ended, have nothing more to run (section 9, "M0.26 parts", part 2).
                        _ended = Finish(executed);
                        return false;
                    }
                    if (TryRaiseStuck()) continue;
                    _ended = Failure(WebLingoDiagnosticCodes.Deadlock, "The program waits for a task that nothing will complete.",
                        new WebLingoSourceSpan(0, 0)) with { Instructions = executed };
                    return false;
                }
            }
        }

        /// <summary>
        /// The execution's end: the top level's exception, if it faulted; else the first fault nothing awaited; else success
        /// (section 3.8).
        /// </summary>
        private WebLingoExecutionResult Finish(long executed)
        {
            if (_main[0].Kind == WebLingoValueKind.Task && heap.GetTask(_main[0]) is { State: WebLingoTaskState.Faulted } main)
            {
                (_thrown, _thrownError, _origin) = (main.Exception, main.Error, main.Origin);
                return Uncaught(executed);
            }
            if (_scheduler.TryFindUnobserved(out var faulted))
            {
                (_thrown, _thrownError, _origin) = (faulted.Exception, faulted.Error, faulted.Origin);
                return Uncaught(executed);
            }
            return WebLingoExecutionResult.Success with { Instructions = executed };
        }

        /// <summary>A text to build, on its way to the code that builds it; and what a toString() a text waits for gave.</summary>
        private TextCall? _text;
        private WebLingoValue _returned;

        /// <summary>
        /// A built-in's work, on its way to the code that runs it (<see cref="GoOn"/>), and, from it, to the call it waits
        /// for; null otherwise. <see cref="CallsBegun"/> is what <see cref="CallBuiltin(IWebLingoBuiltinFunction,
        /// WebLingoValue[], in WebLingoInstruction)"/> gives once it has begun one, for <c>Run</c> to run it.
        /// </summary>
        private CallsWaiting? _calls;

        private static readonly WebLingoRuntimeError CallsBegun =
            new(WebLingoDiagnosticCodes.InvalidOperation, "A built-in's work has begun.");

        /// <summary>A built-in's work begun, by the instruction that calls it, its values made roots.</summary>
        private WebLingoRuntimeError? Begin(IWebLingoCallingBuiltin builtin, WebLingoValue[] registers, int regBase, in WebLingoInstruction instruction)
        {
            var work = builtin.Begin(new ReadOnlySpan<WebLingoValue>(registers, regBase + instruction.C, instruction.D), heap, out var error);
            if (work is null) return error ?? new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, $"'{builtin.Name}' failed.");
            heap.AddRoots(work.Values);
            _calls = new CallsWaiting(work, instruction.A);
            return CallsBegun;
        }

        /// <summary>
        /// The work in <see cref="_calls"/> goes on: true, <see cref="_calls"/> null, when it is done, its result in
        /// <paramref name="registers"/>, its roots let go of; true, <see cref="_calls"/> kept, when it waits for a call of
        /// a function, which <c>Run</c> makes; false, its roots let go of, when it fails, a built-in it calls among them.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool GoOn(WebLingoValue[] registers, int regBase, out WebLingoRuntimeError? error)
        {
            var waiting = _calls!;
            var work = waiting.Work;
            while (true)
            {
                if (work.TryGoOn(heap, out var calls, out var result, out error))
                {
                    heap.RemoveLastRoots(work.Values);
                    registers[regBase + waiting.Destination] = result;
                    _calls = null;
                    return true;
                }
                if (calls)
                {
                    if (!IsBuiltinCallee(work.Callee, out var builtin)) return true;
                    // A built-in, which Run's call would call without a frame: called here, at once.
                    var given = WebLingoValue.Null;
                    error = builtin.Arity != work.ArgumentCount
                        ? WrongArgumentCount(builtin.Name, builtin.Arity, work.ArgumentCount)
                        : CallBuiltin(builtin, work.Values, work.FirstArgument, work.ArgumentCount, out given);
                    if (error is null)
                    {
                        work.Supply(given);
                        continue;
                    }
                }
                heap.RemoveLastRoots(work.Values);
                _calls = null;
                error ??= new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, "A built-in's work failed.");
                return false;
            }
        }

        /// <summary>Whether a call of the value calls a built-in, through a bound method or an instance holding one.</summary>
        private bool IsBuiltinCallee(WebLingoValue callee, [NotNullWhen(true)] out IWebLingoBuiltinFunction? builtin)
        {
            builtin = null;
            while (true)
            {
                if (callee.Kind == WebLingoValueKind.BoundMethod && !heap.IsDisposal(callee)) callee = heap.GetBoundMethod(callee).Closure;
                else if (callee.Kind == WebLingoValueKind.Instance && heap.IsCallable(callee)) callee = heap.Held(callee);
                else break;
            }
            if (callee.Kind != WebLingoValueKind.Builtin) return false;
            builtin = builtins[callee.Handle];
            return true;
        }

        private static bool[] TextBuiltins(IWebLingoBuiltinFunction[] builtins)
        {
            var texts = new bool[builtins.Length];
            for (var i = 0; i < builtins.Length; i++) texts[i] = builtins[i] is IWebLingoTextBuiltin;
            return texts;
        }

        /// <summary>Whether a value's text may hold an instance's, which its class's toString() may give.</summary>
        private static bool NeedsText(WebLingoValue value) =>
            value.Kind is WebLingoValueKind.Instance or WebLingoValueKind.Array or WebLingoValueKind.Map or WebLingoValueKind.Set;

        /// <summary>The kinds of values' classes, by <c>WebLingoValueClass</c>, once the module has made them (section 3.7); a root.</summary>
        private readonly WebLingoValue[] _valueClasses = new WebLingoValue[(int)WebLingoValueClass.Html + 1];

        /// <summary>The kinds of runtime errors' classes, as <c>module.ErrorClasses</c> lists them, once made; a root.</summary>
        private readonly WebLingoValue[] _errorClasses = new WebLingoValue[Math.Max(module.ErrorClasses.Count, MaxErrorClasses)];

        /// <summary>The most kinds of runtime errors' classes a program, and the modules it imports while it runs, may have.</summary>
        private const int MaxErrorClasses = 32;

        /// <summary>For each class of the module, whether it is a built-in one that the VM keeps when it makes it.</summary>
        private bool[] _builtin = BuiltinClasses(module);

        private static bool[] BuiltinClasses(WebLingoCompiledModule module)
        {
            var builtin = new bool[module.Classes.Count];
            if (module.ErrorClass >= 0) builtin[module.ErrorClass] = true;
            if (module.ObjectClass >= 0) builtin[module.ObjectClass] = true;
            foreach (var index in module.ValueClasses)
            {
                if (index >= 0) builtin[index] = true;
            }
            foreach (var (_, index) in module.ErrorClasses) builtin[index] = true;
            return builtin;
        }

        /// <summary>A built-in class the module has made: <c>Object</c>, <c>Error</c>, a kind of value's, or of runtime error's.</summary>
        private void Remember(int index, WebLingoValue made)
        {
            if (index == module.ErrorClass) _errorClass[0] = heap.ErrorClass = made;
            if (index == module.ObjectClass)
            {
                _objectClass[0] = made;
                heap.ObjectClass = made;
                heap.TryGetMethod(made, "toString", out var defaultToString);
                heap.DefaultToString = defaultToString;
            }
            for (var i = 0; i < module.ValueClasses.Count; i++)
            {
                if (module.ValueClasses[i] != index) continue;
                _valueClasses[i] = made;
                // Array, Map and Set make collections, and classes extend them; Boolean, Integer, Number, String and the
                // other kinds of values make plain values, and classes extending them hold one (section 3.7).
                if (i == (int)WebLingoValueClass.Array) heap.MarkCollectionClass(made, WebLingoValueKind.Array);
                else if (i == (int)WebLingoValueClass.Map) heap.MarkCollectionClass(made, WebLingoValueKind.Map);
                else if (i == (int)WebLingoValueClass.Set) heap.MarkCollectionClass(made, WebLingoValueKind.Set);
                else if (i == (int)WebLingoValueClass.Boolean) heap.MarkValueClass(made, WebLingoValueKind.Boolean);
                else if (i == (int)WebLingoValueClass.Integer) heap.MarkValueClass(made, WebLingoValueKind.Int64);
                else if (i == (int)WebLingoValueClass.Number) heap.MarkValueClass(made, WebLingoValueKind.Binary64);
                else if (i == (int)WebLingoValueClass.Decimal) heap.MarkValueClass(made, WebLingoValueKind.Decimal);
                else if (i == (int)WebLingoValueClass.Regex) heap.MarkValueClass(made, WebLingoValueKind.Regex);
                else if (i == (int)WebLingoValueClass.String) heap.MarkValueClass(made, WebLingoValueKind.String);
                else if (i == (int)WebLingoValueClass.Function) heap.MarkValueClass(made, WebLingoValueKind.Function);
                else if (i == (int)WebLingoValueClass.Class) heap.MarkClassClass(made);
                else if (i == (int)WebLingoValueClass.Iterator) heap.IteratorClass = made; // A plain class (section 3.6).
                // Bytes, a bytes builder and a date: a kind of value's, new making a value, and a class extending one
                // holding one (section 3.7, "No sealed classes").
                else if (i == (int)WebLingoValueClass.Bytes) heap.MarkValueClass(made, WebLingoValueKind.Bytes);
                else if (i == (int)WebLingoValueClass.BytesBuilder) heap.MarkValueClass(made, WebLingoValueKind.BytesBuilder);
                else if (i == (int)WebLingoValueClass.DateTime) heap.MarkValueClass(made, WebLingoValueKind.DateTime);
                // A module's: new making a module, a class extending it modules of its own (section 3.7, "No sealed classes").
                else if (i == (int)WebLingoValueClass.Module) heap.MarkModuleClass(made);
                // Task's: new making a task completed by hand (section 3.8), and a class extending it tasks of its own
                // (section 3.7, "No sealed classes"). Json's and Html's are plain classes, with static members.
                else if (i == (int)WebLingoValueClass.Task) heap.MarkTaskClass(made);
            }
            for (var i = 0; i < module.ErrorClasses.Count; i++)
            {
                if (module.ErrorClasses[i].Class == index) _errorClasses[i] = made;
            }
        }

        /// <summary>
        /// The <c>equal()</c> that <c>value is type</c> calls when the type is not a class: the type's own, an instance's or
        /// a classed collection's class's, or <c>Object</c>'s (section 3.7); false before the program has <c>Object</c>.
        /// </summary>
        private bool TryGetEqual(WebLingoValue type, out WebLingoValue method)
        {
            var classValue = heap.ClassOfValue(type);
            if (classValue.Kind == WebLingoValueKind.Class && heap.TryGetMethod(classValue, "equal", out method)
                && method.Kind == WebLingoValueKind.Function)
            {
                return true;
            }
            return WebLingoMembers.TryGetValueMethod(type, WebLingoMember.Equal, "equal", heap, out method);
        }

        /// <summary>The class a runtime error of this code becomes: its kind's, or Error.</summary>
        private WebLingoValue ErrorClassFor(string code)
        {
            for (var i = 0; i < module.ErrorClasses.Count; i++)
            {
                if (module.ErrorClasses[i].Code == code && _errorClasses[i].Kind == WebLingoValueKind.Class) return _errorClasses[i];
            }
            return _errorClass[0];
        }

        private long OriginOf(WebLingoFunction function, int pc)
        {
            for (var i = 0; i < module.Functions.Count; i++)
            {
                if (ReferenceEquals(module.Functions[i], function)) return WebLingoExceptions.Origin(i + 1, pc);
            }
            return WebLingoExceptions.Origin(0, pc);
        }

        /// <summary>
        /// Nothing able to run, but a task <c>new Task()</c> made, which something awaits: a <c>DeadlockError</c> thrown at
        /// that <c>await</c>, naming where the task was made and where it is awaited, as lines where the host knows them
        /// (section 3.8, "Tasks completed by hand"); false where no such task is awaited.
        /// </summary>
        private bool TryRaiseStuck()
        {
            if (!heap.TryFindStuckTask(out var task, out var waiter)) return false;
            var message = "The program waits for a task nothing can complete";
            if (heap.GetTask(waiter).Frame is Frame frame && context.Lines is { } lines)
            {
                var made = heap.GetTask(task).MadeAt;
                var awaited = frame.Function.IsNative && frame.CalledFrom != WebLingoExceptions.Nowhere ? frame.CalledFrom
                    : OriginOf(frame.Function, frame.Pc - 1);
                var awaitedIn = OwnerOfOrigin(awaited)?.Source;
                var at = $"awaited at line {lines(awaitedIn, SpanOfOrigin(awaited).Start)}";
                if (made != WebLingoExceptions.Nowhere)
                {
                    var madeIn = OwnerOfOrigin(made)?.Source;
                    var file = madeIn == awaitedIn ? "" : $" of {madeIn ?? "the program"}";
                    at = $"made at line {lines(madeIn, SpanOfOrigin(made).Start)}{file}, " + at;
                }
                message += ": " + at;
            }
            _scheduler.Raise(task, waiter, new WebLingoRuntimeError(WebLingoDiagnosticCodes.WaitsForever, message + "."));
            return true;
        }

        /// <summary>
        /// <c>new</c> on a kind of value's class, <c>new Integer(42)</c>, its value written where it goes; a task made by
        /// hand told where it was made, for a program stuck on it (section 3.8). Kept out of <c>Run</c>, whose locals it would
        /// otherwise change.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryMakeValue(WebLingoValue classValue, WebLingoValue[] values, int first, int count, int destination, WebLingoFunction function,
            int pc, out WebLingoRuntimeError? error)
        {
            if (!heap.TryMakeValue(classValue, values, first, count, out values[destination], out error)) return false;
            if (values[destination].Kind == WebLingoValueKind.Task) heap.GetTask(values[destination]).MadeAt = OriginOf(function, pc);
            return true;
        }

        /// <summary>Where an origin is in the source; nowhere if it names no function of the module.</summary>
        private WebLingoSourceSpan SpanOfOrigin(long origin)
        {
            var (function, pc) = WebLingoExceptions.FromOrigin(origin);
            var owner = function == 0 ? module.EntryPoint
                : function > 0 && function <= module.Functions.Count ? module.Functions[function - 1] : null;
            return owner is null || pc < 0 ? new WebLingoSourceSpan(0, 0) : SpanOf(owner, pc);
        }

        /// <summary>The function an origin is in, or null.</summary>
        private WebLingoFunction? OwnerOfOrigin(long origin)
        {
            var (function, _) = WebLingoExceptions.FromOrigin(origin);
            return function == 0 ? module.EntryPoint
                : function > 0 && function <= module.Functions.Count ? module.Functions[function - 1] : null;
        }

        /// <summary>The exception being thrown as a value, a runtime error made an Error; false if it cannot be one.</summary>
        private bool TryTakeException(out WebLingoValue exception)
        {
            if (_thrownError is null || ReferenceEquals(_thrownError, CancellationThrown))
            {
                exception = _thrown;
                return true;
            }
            var error = _thrownError;
            if (error.Code == WebLingoDiagnosticCodes.TestAssertionFailed)
            {
                var source = OwnerOfOrigin(_origin)?.Source;
                var offset = SpanOfOrigin(_origin).Start;
                error = WebLingoExceptions.AtAssertion(error, source ?? module.Name, offset, context.Lines?.Invoke(source, offset));
            }
            if (!WebLingoExceptions.TryMakeError(heap, ErrorClassFor(error.Code), error, out exception)) return false;
            _thrown = exception;
            _thrownError = null;
            return true;
        }

        /// <summary>
        /// Where a runtime error raised at <paramref name="pc"/> in the frame at <paramref name="depth"/> is reported: there,
        /// or, in a native class's member, which only calls its built-in, at that member's call (section 3.9). One that
        /// cannot be caught is reported where it was raised, so that this failure path stays as it was: a change to it
        /// slowed the stack VM's calls (implementation.md, "A VM's Dispatch Method Is Sensitive to Its Locals").
        /// </summary>
        private long RaisedAt(Frame[] frames, int depth, int pc)
        {
            while (depth > 0 && frames[depth].Function.IsNative) pc = frames[--depth].Pc - 1;
            // A native function the scheduler resumed has no caller below it: where it was called.
            if (depth == 0 && frames[0].Function.IsNative && frames[0].CalledFrom != WebLingoExceptions.Nowhere) return frames[0].CalledFrom;
            return OriginOf(frames[depth].Function, pc);
        }

        /// <summary>
        /// A runtime error raised at <paramref name="pc"/> in the frame at <paramref name="depth"/>: where it is reported
        /// (<see cref="RaisedAt"/>), the calls it was raised in kept with it. Kept out of <c>Run</c>, as its callers are.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private long Raised(Frame[] frames, int depth, int pc)
        {
            var origin = RaisedAt(frames, depth, pc);
            KeepStack(frames, depth, pc, origin);
            return origin;
        }

        /// <summary>A value thrown at <paramref name="pc"/> in the frame at <paramref name="depth"/>: where, the calls it was thrown in kept with it.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private long Thrown(Frame[] frames, int depth, int pc)
        {
            var origin = OriginOf(frames[depth].Function, pc);
            KeepStack(frames, depth, pc, origin);
            return origin;
        }

        /// <summary>
        /// The calls an exception raised at <paramref name="origin"/> is raised in, each where its frame is, its callers' at
        /// their calls, the innermost first; a native class's member, which only calls its built-in, left out, its caller
        /// standing for it, as <see cref="RaisedAt"/> reports one, and one the scheduler resumed, which has no caller below
        /// it, at where it was called. An asynchronous function resumed has no caller below it either: its stack begins
        /// with its resumption.
        /// </summary>
        private void KeepStack(Frame[] frames, int depth, int pc, long origin)
        {
            var stack = new List<long>(depth + 1);
            for (var at = depth; at >= 0; at--)
            {
                var frame = frames[at];
                if (frame.Function.IsNative)
                {
                    if (at == 0 && frame.CalledFrom != WebLingoExceptions.Nowhere) stack.Add(frame.CalledFrom);
                    continue;
                }
                stack.Add(OriginOf(frame.Function, at == depth ? pc : frame.Pc - 1));
            }
            (_raisedStack, _raisedOrigin) = (stack.ToArray(), origin);
        }

        /// <summary>The calls the exception at <see cref="_origin"/> was raised in, where they were kept for it; null otherwise.</summary>
        private List<WebLingoStackFrame>? StackOfOrigin()
        {
            if (_raisedStack is not { } kept || _raisedOrigin != _origin) return null;
            var stack = new List<WebLingoStackFrame>(kept.Length);
            foreach (var origin in kept)
            {
                if (OwnerOfOrigin(origin) is not { } owner) continue;
                var (function, _) = WebLingoExceptions.FromOrigin(origin);
                var body = function == 0; // The program's top level, or a file's it imports.
                foreach (var unit in module.Units) body |= unit.Function == function - 1;
                stack.Add(new WebLingoStackFrame(body ? null : owner.Name, owner.Source, SpanOfOrigin(origin)));
            }
            return stack;
        }

        /// <summary>An exception that nothing caught: the program stops, reporting it where it was first thrown, with the calls it was thrown in.</summary>
        private WebLingoExecutionResult Uncaught(long executed)
        {
            string? exceptionClass = null;
            var (code, message) = _thrownError is { } error
                ? (error.Code, error.Message)
                : WebLingoExceptions.Uncaught(_thrown, _errorClass[0], heap, out exceptionClass);
            var failure = Failure(code, message, SpanOfOrigin(_origin)) with { Instructions = executed };
            return failure with
            {
                Error = failure.Error! with { Source = OwnerOfOrigin(_origin)?.Source, ExceptionClass = exceptionClass, Stack = StackOfOrigin() },
                Thrown = context.IsWorker ? CopyThrown() : null
            };
        }

        /// <summary>
        /// A worker's uncaught exception, copied for its parent (section 9, "M0.26 parts", part 2): the value thrown, or a
        /// runtime error as an instance of its class; null where a message cannot hold it.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private WebLingoMessage? CopyThrown()
        {
            var thrown = _thrown;
            if (_thrownError is { } error && !WebLingoExceptions.TryMakeError(heap, ErrorClassFor(error.Code), error, out thrown)) return null;
            return WebLingoMessage.TryCopy(heap, thrown, _errorClass[0], null, out var message, out _) ? message : null;
        }

        /// <summary>
        /// What <see cref="CleanupHandler"/> gives for a frame the cancellation leaves, no cleanup of its own left: its
        /// task, if it has one, not faulted, and at the bottom of the stack, the execution's end.
        /// </summary>
        private const int Unwinds = -2;

        /// <summary>Whether a cancelled execution's cleanup runs (section 9, "A cancelled request's cleanup, parts", part 2).</summary>
        private bool _cancelling;

        /// <summary>
        /// The cancellation, as the exception being thrown, by its identity, so that no exception a program throws, not even
        /// <c>null</c>, is taken for it; a handler it reaches is given <c>null</c>.
        /// </summary>
        private static readonly WebLingoRuntimeError CancellationThrown = new(WebLingoDiagnosticCodes.Cancelled, "The program was cancelled.");

        /// <summary>Whether the tasks that waited when the cleanup began have been taken out of their waits (part 3).</summary>
        private bool _waitingQueued;

        /// <summary>Those tasks, each to be resumed by the cancellation, in the order the heap held them.</summary>
        private readonly Queue<WebLingoValue> _toClean = new();

        /// <summary>The count of instructions, and the clock's time, at which the cleanup is stopped at once.</summary>
        private long _graceBudget;
        private long _graceTime;

        /// <summary>
        /// The cancellation seen at <paramref name="pc"/>: where the cleanup has begun, 0 while its grace lasts, -1 once it
        /// has passed, <see cref="_left"/> then the execution's end; where it begins, its grace from now, and 0 where a
        /// cleanup runs already, in this frame or below it, which finishes first, a disposal's frame holding the
        /// cancellation, which its last method's end throws again; else 1, the cancellation thrown from
        /// <paramref name="pc"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private int Cleans(Frame[] frames, Frame frame, int depth, int pc, long executed)
        {
            if (_cancelling)
            {
                if (GraceOver())
                {
                    _left = CleanupStopped(frame.Function, pc, executed);
                    return -1;
                }
                if (!LeftItsWayOut(frames, depth, pc)) return 0;
                // The cleanup on its way out the cancellation waited for has been left: the cancellation from here.
                (_thrown, _thrownError, _origin) = (WebLingoValue.Null, CancellationThrown, OriginOf(frame.Function, pc));
                return 1;
            }
            Begin(executed);
            (_thrown, _thrownError, _origin) = (WebLingoValue.Null, CancellationThrown, OriginOf(frame.Function, pc));
            // Each cleanup that runs, in this frame or below it, marked, to finish first.
            var runs = false;
            for (var at = depth; at >= 0; at--)
            {
                var below = frames[at];
                var where = at == depth ? pc : below.Pc - 1;
                if (below.CleanupEnd != 0 || OnItsWayOut(below, where))
                {
                    runs = true;
                    continue;
                }
                if (below.DisposeChain is not null)
                {
                    below.CleanupEnd = int.MaxValue;
                    Hold(below);
                    runs = true;
                    continue;
                }
                var running = RunningCleanup(below.Function.Handlers, where);
                if (running >= 0)
                {
                    var handler = below.Function.Handlers[running];
                    (below.CleanupStart, below.CleanupEnd) = (handler.Target, handler.CleanupEnd);
                    runs = true;
                }
            }
            return runs ? 0 : 1;
        }

        /// <summary>
        /// Whether the instruction at <paramref name="pc"/> lies within one of the frame's cleanups on their way out: if so,
        /// the outermost marked as the cleanup the cancellation waits to leave.
        /// </summary>
        private bool OnItsWayOut(Frame frame, int pc)
        {
            var found = -1;
            var waysOut = frame.Function.WaysOut;
            for (var i = 0; i < waysOut.Count; i++)
            {
                if (pc >= waysOut[i].Start && pc < waysOut[i].End
                    && (found < 0 || waysOut[i].End - waysOut[i].Start > waysOut[found].End - waysOut[found].Start))
                {
                    found = i;
                }
            }
            if (found < 0) return false;
            (frame.CleanupStart, frame.CleanupEnd, frame.WayOut) = (waysOut[found].Start, waysOut[found].End + 1, true);
            return true;
        }

        /// <summary>
        /// Whether a cleanup on its way out the cancellation waited for has been left, its mark let go, and nothing else on
        /// the stack is marked, the cancellation then to be thrown; false while one still runs, its frame's instruction, or
        /// the call it waits for, within it, or another cleanup does, or none was waited for.
        /// </summary>
        private static bool LeftItsWayOut(Frame[] frames, int depth, int pc)
        {
            var left = false;
            var marked = false;
            for (var at = depth; at >= 0; at--)
            {
                var below = frames[at];
                if (below.CleanupEnd == 0) continue;
                var where = at == depth ? pc : below.Pc - 1;
                if (below.WayOut && (where < below.CleanupStart || where >= below.CleanupEnd - 1))
                {
                    (below.CleanupEnd, below.WayOut) = (0, false);
                    left = true;
                    continue;
                }
                marked = true;
            }
            return left && !marked;
        }

        /// <summary>
        /// A frame about to wait while the execution is cancelled: an async function a cleanup called, all of its code the
        /// cleanup's; a cleanup on its way out it has left, its mark let go; and one that is then no cleanup's, to be taken
        /// out of its wait by the cancellation, as a task that waited when the cleanup began is.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Suspending(Frame frame, Frame[] frames, int depth)
        {
            var at = frame.Pc - 1;
            if (frame.WayOut && (at < frame.CleanupStart || at >= frame.CleanupEnd - 1)) (frame.CleanupEnd, frame.WayOut) = (0, false);
            if (frame.CleanupEnd != 0) return;
            if (MarkedBelow(frames, depth)) frame.CleanupEnd = int.MaxValue;
            else if (_waitingQueued) _toClean.Enqueue(frame.Task);
        }

        /// <summary>The cleanup begun: its grace from now, its instructions and its time, no yields while it runs.</summary>
        private void Begin(long executed)
        {
            _cancelling = true;
            _yields = false;
            _graceBudget = Math.Min(context.InstructionBudget, executed + context.CleanupInstructions);
            _graceTime = context.Clock is { } now ? now.Milliseconds + context.CleanupMilliseconds : long.MaxValue;
        }

        private bool GraceOver() => context.Clock is { } clock && clock.Milliseconds >= _graceTime;

        /// <summary>Whether a frame below <paramref name="depth"/> runs a cleanup, which the frame above it was called by.</summary>
        private static bool MarkedBelow(Frame[] frames, int depth)
        {
            for (var at = depth - 1; at >= 0; at--)
            {
                if (frames[at].CleanupEnd != 0) return true;
            }
            return false;
        }

        /// <summary>
        /// While the execution is cancelled, with nothing on its stack (part 3): 1 where it has resumed a task that waited
        /// when the cleanup began, the cancellation thrown at its <c>await</c>, each taken out of what it waited for first,
        /// its ready resumption dropped; 0 where it goes on as ever, with what its cleanups wait for; -1 at its end,
        /// <see cref="_ended"/>, nothing left to clean and no cleanup waiting, or its grace over.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private int CleanWaiting(Frame[] frames, long executed)
        {
            if (!_cancelling) Begin(executed);
            if (GraceOver())
            {
                _ended = Failure(WebLingoDiagnosticCodes.Cancelled, "The program was cancelled, and its cleanup, past its grace, was stopped.",
                    new WebLingoSourceSpan(0, 0)) with { Instructions = executed };
                return -1;
            }
            if (!_waitingQueued)
            {
                _waitingQueued = true;
                foreach (var (task, held) in heap.WaitingTasks())
                {
                    var waits = (Frame)held;
                    if (waits.CleanupEnd != 0 || OnItsWayOut(waits, waits.Pc - 1)) continue; // A cleanup's own wait.
                    _toClean.Enqueue(task);
                }
            }
            while (_toClean.TryDequeue(out var next))
            {
                var waiting = heap.GetTask(next);
                if (waiting.Frame is not Frame frame) continue;
                // Taken out of what it waits for, its resumption, if one is ready, dropped.
                heap.Withdraw(next);
                _scheduler.DropReady(task => task.Handle == next.Handle);
                waiting.Frame = null;
                waiting.FrameRoots = null;
                RestoreSuspended(frame);
                frames[0] = frame;
                _resumedThrowing = true;
                (_thrown, _thrownError, _origin) = (WebLingoValue.Null, CancellationThrown, OriginOf(frame.Function, frame.Pc - 1));
                return 1;
            }
            if (_scheduler.HasReady || heap.WaitingTasks().Count > 0) return 0;
            _ended = Failure(WebLingoDiagnosticCodes.Cancelled, "The program was cancelled.", new WebLingoSourceSpan(0, 0)) with { Instructions = executed };
            return -1;
        }

        /// <summary>How long it waits: its scheduler's time, while cancelled no longer than its grace has left.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private long WaitFor()
        {
            var wait = _scheduler.WaitMilliseconds;
            if (!_cancelling || context.Clock is not { } clock) return wait;
            var left = Math.Max(0, _graceTime - clock.Milliseconds);
            return wait < 0 ? left : Math.Min(wait, left);
        }

        /// <summary>
        /// While the execution is cancelled, the handler an exception thrown at <paramref name="pc"/> goes to, or what the
        /// frame does without one: in a frame a cleanup calls, as ever; in the cleanup's own frame, a handler within the
        /// cleanup's code, else the exception dropped, logged at <c>warn</c>, the cancellation going on from the cleanup's
        /// end; the cleanup's own <c>Rethrow</c>, or its frame gone, its end, the cancellation going on; and the
        /// cancellation itself, the next cleanup out in the frame, or <see cref="Unwinds"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private int CleanupHandler(Frame[] frames, Frame frame, int depth, int pc)
        {
            var handlers = frame.Function.Handlers;
            // All of its code a cleanup's, or called by one: as ever, but for the cancellation itself, which no catch catches.
            if (!ReferenceEquals(_thrownError, CancellationThrown)
                && (frame.CleanupEnd == int.MaxValue || (frame.CleanupEnd == 0 && MarkedBelow(frames, depth))))
            {
                return FindHandler(handlers, pc);
            }
            if (frame.CleanupEnd != 0)
            {
                if (pc >= frame.CleanupStart && pc < frame.CleanupEnd - 1 && !ReferenceEquals(_thrownError, CancellationThrown))
                {
                    for (var i = 0; i < handlers.Count; i++)
                    {
                        var handler = handlers[i];
                        if (pc >= handler.Start && pc < handler.End && handler.Start >= frame.CleanupStart && handler.Start < frame.CleanupEnd) return i;
                    }
                    Dropped();
                    pc = frame.CleanupEnd - 1;
                }
                (frame.CleanupEnd, frame.WayOut) = (0, false);
            }
            return NextCleanup(frame, depth, pc);
        }

        /// <summary>
        /// The cancellation, at <paramref name="pc"/> of a frame: the innermost cleanup whose region holds it, the code of a
        /// cleanup it stands in, unfinished, left as an exception would leave it; or none, the frame's disposal, if it has
        /// one, going on with its next method as cleanup, then <see cref="Unwinds"/>.
        /// </summary>
        private int NextCleanup(Frame frame, int depth, int pc)
        {
            (_thrown, _thrownError) = (WebLingoValue.Null, CancellationThrown);
            var handlers = frame.Function.Handlers;
            while (true)
            {
                for (var i = 0; i < handlers.Count; i++)
                {
                    var handler = handlers[i];
                    if (!handler.IsCleanup || pc < handler.Start || pc >= handler.End) continue;
                    (frame.CleanupStart, frame.CleanupEnd) = (handler.Target, handler.CleanupEnd);
                    return i;
                }
                var within = -1;
                for (var i = 0; i < handlers.Count; i++)
                {
                    var handler = handlers[i];
                    if (handler.IsCleanup && pc >= handler.Target && pc < handler.CleanupEnd - 1
                        && (within < 0 || handler.CleanupEnd < handlers[within].CleanupEnd))
                    {
                        within = i;
                    }
                }
                if (within < 0) break;
                pc = handlers[within].CleanupEnd - 1;
            }
            if (frame.DisposeChain is { } chain && frame.DisposeNext < chain.Length) frame.CleanupEnd = int.MaxValue;
            return Unwinds;
        }

        /// <summary>
        /// The innermost cleanup whose code holds <paramref name="pc"/>, its <c>Rethrow</c> not yet reached, or -1: a cleanup
        /// running when the cancellation came, which finishes first.
        /// </summary>
        private static int RunningCleanup(IReadOnlyList<WebLingoHandler> handlers, int pc)
        {
            var found = -1;
            for (var i = 0; i < handlers.Count; i++)
            {
                var handler = handlers[i];
                if (handler.IsCleanup && pc >= handler.Target && pc < handler.CleanupEnd
                    && (found < 0 || handler.CleanupEnd < handlers[found].CleanupEnd))
                {
                    found = i;
                }
            }
            return found;
        }

        /// <summary>An exception a cleanup threw while the execution was cancelled, which nothing within it caught, logged at <c>warn</c>.</summary>
        private void Dropped()
        {
            if (context.Log is not { } log) return;
            var (code, message) = _thrownError is { } error
                ? (error.Code, error.Message)
                : WebLingoExceptions.Uncaught(_thrown, _errorClass[0], heap, out _);
            log.Write(WebLingo.Platform.Abstractions.WebLingoLogLevel.Warn,
                $"A cleanup's exception, dropped while the request was cancelled, its cleanup going on: {code}: {message}");
        }

        /// <summary>The cancelled execution's end, its cleanup past its grace, stopped at once.</summary>
        private WebLingoExecutionResult CleanupStopped(WebLingoFunction function, int pc, long executed) =>
            Failure(WebLingoDiagnosticCodes.Cancelled, "The program was cancelled, and its cleanup, past its grace, was stopped.", function, pc)
                with { Instructions = executed };

        /// <summary>The first handler whose region holds the instruction, or -1.</summary>
        private static int FindHandler(IReadOnlyList<WebLingoHandler> handlers, int pc)
        {
            for (var i = 0; i < handlers.Count; i++)
            {
                if (pc >= handlers[i].Start && pc < handlers[i].End) return i;
            }
            return -1;
        }

        /// <summary>A disposal frame keeps the exception being thrown, to throw it again after its last method (section 3.7).</summary>
        private void Hold(Frame frame)
        {
            frame.Holds = true;
            frame.HeldError = _thrownError;
            frame.HeldOrigin = _origin;
            frame.Closure2 = _thrown;
        }

        /// <summary>The exception a disposal frame kept becomes the one being thrown.</summary>
        private void TakeHeld(Frame frame)
        {
            _thrown = frame.Closure2;
            _thrownError = frame.HeldError;
            _origin = frame.HeldOrigin;
            frame.Closure2 = WebLingoValue.Null;
            frame.Holds = false;
            frame.HeldError = null;
            frame.Waiter = null;
        }

        /// <summary>A frame an exception leaves keeps nothing: its closure, its instance, a disposal, a kept exception.</summary>
        private static void Release(Frame frame)
        {
            frame.DebugActivation = 0;
            frame.CleanupStart = 0;
            frame.CleanupEnd = 0;
            frame.WayOut = false;
            frame.Closure0 = WebLingoValue.Null;
            frame.Closure1 = WebLingoValue.Null;
            frame.Closure2 = WebLingoValue.Null;
            frame.Closure3 = WebLingoValue.Null;
            frame.Task = WebLingoValue.Null;
            frame.FirstRun = false;
            frame.Constructed = WebLingoValue.Null;
            frame.DisposeChain = null;
            frame.Holds = false;
            frame.HeldError = null;
            frame.Waiter = null;
        }

        /// <summary>
        /// A call of a function with a rest parameter that gives more arguments than its parameters (section 3.5): those
        /// after them an array, held in <see cref="_rest"/>, a root, until the function's first instruction takes it.
        /// </summary>
        private bool TryGatherRest(WebLingoFunction function, int withThis, WebLingoValue[] arguments, int firstArgument,
            int argumentCount, out WebLingoRuntimeError? error)
        {
            var others = function.ParameterCount - withThis;
            if (!heap.TryAllocateArray(arguments, firstArgument + others, argumentCount - others, out var rest, out error)) return false;
            _rest[0] = rest;
            return true;
        }

        /// <summary>
        /// A value's text at once, into <paramref name="destination"/>, for one that is neither a collection nor an
        /// instance, whose text the text builder would give as the formatter does, whatever <c>toString()</c> a class has
        /// (the specification, section 5.6, "Where the time goes"): a string itself; false for any other value, whose text
        /// the builder makes. An error is the string's allocation's.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryPlainText(WebLingoValue value, WebLingoHeap heap, WebLingoValue[] registers, int destination,
            out WebLingoRuntimeError? error)
        {
            error = null;
            if (value.Kind is WebLingoValueKind.Array or WebLingoValueKind.Map or WebLingoValueKind.Set or WebLingoValueKind.Instance)
                return false;
            if (value.Kind == WebLingoValueKind.String)
            {
                registers[destination] = value;
                return true;
            }
            if (value.Kind == WebLingoValueKind.Int64)
            {
                heap.TryAllocateInt64String(value.AsInt64, out registers[destination], out error);
                return true;
            }
            if (heap.TryAllocateString(WebLingoValueFormatter.Format(value, heap), out var text, out error)) registers[destination] = text;
            return true;
        }

        /// <summary>
        /// <c>x.toString()</c> of an integer, a number, a decimal, a Boolean or a string, where no class has been given a
        /// <c>toString()</c> of its own (<see cref="WebLingoHeap.ToStringGiven"/>), so that <c>Object</c>'s would run,
        /// <c>toText(this)</c>: its text at once, without that call (section 3.7); false for any other call.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryValueToString(WebLingoValue target, WebLingoMember member, int count, WebLingoHeap heap,
            WebLingoValue[] registers, int destination, out WebLingoRuntimeError? error)
        {
            error = null;
            return member == WebLingoMember.ToString && count == 0 && !heap.ToStringGiven
                && target.Kind is WebLingoValueKind.Int64 or WebLingoValueKind.Binary64 or WebLingoValueKind.Decimal
                    or WebLingoValueKind.Boolean or WebLingoValueKind.String
                && TryPlainText(target, heap, registers, destination, out error);
        }

        /// <summary>WL2006 for a call of a function, which may have a rest parameter (section 3.5).</summary>
        private static WebLingoRuntimeError WrongArgumentCountOf(string name, int arity, int optional, bool hasRest, int count)
        {
            if (!hasRest) return WrongArgumentCount(name, arity, count, optional);
            var least = arity - optional;
            return new(WebLingoDiagnosticCodes.WrongArgumentCount,
                $"'{name}' takes at least {least} {(least == 1 ? "argument" : "arguments")}, not {count}.");
        }

        /// <summary>
        /// A rest parameter's value (section 3.5): the arguments its call gathered, held in <see cref="_rest"/>, else a new
        /// empty array, the call having given none after the parameters.
        /// </summary>
        private bool TryTakeRest(out WebLingoValue rest, out WebLingoRuntimeError? error)
        {
            if (_rest[0].Kind == WebLingoValueKind.Array)
            {
                (rest, _rest[0], error) = (_rest[0], WebLingoValue.Null, null);
                return true;
            }
            return heap.TryAllocateArray(_rest, 0, 0, out rest, out error);
        }

        /// <summary>
        /// A spread call's arguments (section 3.5): the elements of its array in the registers its call takes them from, from
        /// the array's own on, or after the target's for a method, the frame's registers grown where they are too few; and
        /// the call it is, in <see cref="_spread"/>. Elements beyond the function's own registers stay in its frame's
        /// array, as values above a stack VM's operands do, until something else is put there.
        /// </summary>
        private bool TrySpread(Frame frame, in WebLingoInstruction ins, out WebLingoRuntimeError? error)
        {
            var method = ins.OpCode == WebLingoOpCode.CallMethodSpread;
            var regBase = frame.RegBase;
            var values = _regStack[regBase + (method ? ins.D : ins.C)];
            if (values.Kind != WebLingoValueKind.Array)
            {
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                    $"'...' spreads an array into a call, not {WebLingoValueFormatter.Describe(values, heap)}.");
                return false;
            }
            var elements = heap.GetArray(values);
            if (elements.Count > WebLingoFunction.MaxRegisters)
            {
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                    $"'...' spreads at most {WebLingoFunction.MaxRegisters} arguments into a call, not {elements.Count}.");
                return false;
            }
            var first = method ? ins.C + 1 : ins.C;
            var neededInFrame = first + elements.Count;
            if (neededInFrame > frame.RegLength)
            {
                if (regBase + neededInFrame > _regStack.Length)
                {
                    GrowRegisters(regBase + neededInFrame);
                    error = null;
                    return false; // Caller repins _regStack and retries this instruction.
                }
                frame.RegLength = neededInFrame;
            }
            var stack = _regStack;
            for (var i = 0; i < elements.Count; i++) stack[regBase + first + i] = elements[i];
            _spread[0] = ins.OpCode switch
            {
                WebLingoOpCode.CallSpread => new WebLingoInstruction(WebLingoOpCode.Call, ins.A, ins.B, first, elements.Count),
                WebLingoOpCode.NewSpread => new WebLingoInstruction(WebLingoOpCode.New, ins.A, ins.B, first, elements.Count),
                _ => new WebLingoInstruction(WebLingoOpCode.CallMethod, ins.A, ins.B, ins.C, elements.Count)
            };
            error = null;
            return true;
        }

        private static WebLingoRuntimeError WrongArgumentCount(string name, int arity, int count, int optional = 0) =>
            new(WebLingoDiagnosticCodes.WrongArgumentCount, optional == 0
                ? $"'{name}' takes {arity} {(arity == 1 ? "argument" : "arguments")}, not {count}."
                : $"'{name}' takes {arity - optional} to {arity} arguments, not {count}.");

        private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

        /// <summary>
        /// A closure of the module's function, its captures taken from the making function's registers or its own
        /// captures, as the function's capture table says.
        /// </summary>
        private bool TryMakeClosure(int function, WebLingoValue[] registers, int regBase, WebLingoValue currentClosure,
            out WebLingoValue closure, out WebLingoRuntimeError? error)
        {
            var captures = module.Functions[function].Captures;
            var captured = captures.Count == 0 ? [] : new WebLingoValue[captures.Count];
            for (var i = 0; i < captured.Length; i++)
            {
                captured[i] = captures[i].FromLocal
                    ? registers[regBase + captures[i].Index]
                    : heap.GetClosureCell(currentClosure, captures[i].Index);
                if (captured[i].Kind != WebLingoValueKind.Cell) throw new InvalidOperationException("A capture is not a cell.");
            }
            return heap.TryAllocateClosure(function, captured, out closure, out error);
        }

        /// <summary>
        /// A class value, made as <c>new Class(name, base)</c> makes one, and given its members as a program gives them while
        /// it runs, by the heap's same methods (section 3.7).
        /// </summary>
        private bool TryMakeClass(WebLingoClassInfo info, WebLingoValue baseClass, WebLingoValue[] registers, int regBase,
            WebLingoValue currentClosure, out WebLingoValue made, out WebLingoRuntimeError? error)
        {
            // A built-in class that a module imported while the program runs declares again is the program's (section 3.9).
            if (_madeAlready is not null && _madeAlready.TryGetValue(info, out made))
            {
                error = null;
                return true;
            }
            if (!heap.TryMakeClass(info.Name, baseClass, out made, out error)) return false;
            heap.GiveFields(made, LayoutOf(info), info);
            if (!TryGiveMembers(info, made, registers, regBase, currentClosure, out error)) return false;
            heap.Made(made);
            return true;
        }

        /// <summary>
        /// The places of a class's instances' fields, as its definition gives them, each name the string the program's
        /// instructions name it by, which <c>GetField</c> and <c>SetField</c> compare by reference; made once for each
        /// definition (specification, section 9, "M0.21 parts", part 2).
        /// </summary>
        private string[] LayoutOf(WebLingoClassInfo info)
        {
            if (info.Fields.Count == 0) return [];
            if (_layouts.TryGetValue(info, out var layout)) return layout;
            layout = new string[info.Fields.Count];
            for (var i = 0; i < layout.Length; i++) layout[i] = Text(info.Fields[i]);
            _layouts.Add(info, layout);
            return layout;
        }
        private readonly Dictionary<WebLingoClassInfo, string[]> _layouts = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// The program's names, its string constants' texts, by their text, each the one string its instructions read: a
        /// module joined to it given the same strings for the same names.
        /// </summary>
        private string Text(string text)
        {
            if (_nameTexts is null)
            {
                _nameTexts = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var textValue in nameTexts)
                {
                    if (!string.IsNullOrEmpty(textValue)) _nameTexts.TryAdd(textValue, textValue);
                }
            }
            if (_nameTexts.TryGetValue(text, out var same)) return same;
            _nameTexts.Add(text, text);
            return text;
        }
        private Dictionary<string, string>? _nameTexts;

        /// <summary>A <c>GetField</c> or <c>SetField</c> read or assigned by its name, as the instruction it is then.</summary>
        private readonly WebLingoInstruction[] _member = new WebLingoInstruction[1];

        /// <summary>
        /// A <c>GetField</c> or <c>SetField</c> as the <c>GetMember</c> or <c>SetMember</c> that reads or assigns its field by its
        /// name, which the dispatch method runs in its place; not inlined, its copy of the instruction no part of that method.
        /// </summary>
        /// <summary>
        /// What a member's instruction found last (specification, section 9, "M0.21 parts", part 3), in its function's
        /// <see cref="WebLingoFunction.MemberSites"/>: a field's place among those of a class's definition; or a method, the
        /// definition of the instance's class, how many bases up the method was declared, and its place among that class's
        /// declared methods. Immutable, replaced whole, keyed by definitions every execution shares.
        /// </summary>
        private sealed class FieldSite(object definition, int place)
        {
            public readonly object Definition = definition;
            public readonly int Place = place;
        }

        private sealed class MethodSite(object definition, int depth, int index)
        {
            public readonly object Definition = definition;
            public readonly int Depth = depth;
            public readonly int Index = index;
        }

        /// <summary>
        /// <c>GetMember</c>'s, or a <c>GetField</c>'s by its name, member of an instance (specification, section 9, "M0.21
        /// parts", part 3): the field at the place its cache found it last, else as the runtime reads it, a field at one of
        /// the instance's places remembered; the instruction read from the code, its operands where both have them.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryGetInstanceMemberMiss(WebLingoFunction function, int pc, int siteIndex, WebLingoValue instance, int nameIndex,
            bool optional, out WebLingoValue member, out WebLingoRuntimeError? error)
        {
            var text = nameTexts[nameIndex];
            if (!WebLingoMembers.TryGet(instance, nameMembers[nameIndex], text, heap, optional, out member, out error)) return false;
            var place = heap.AssignedPlaceOfById(instance, text, out var defId);
            if (place >= 0 && defId != 0)
            {
                _memberSites[siteIndex] = new MemberSite { DefinitionId = defId, Slot = place, Depth = 0, Kind = 1 };
                RememberField(function, pc, instance, nameIndex);
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TrySetInstanceMemberMiss(WebLingoFunction function, int pc, int siteIndex, WebLingoValue instance, int nameIndex,
            WebLingoValue value, out WebLingoRuntimeError? error, out WebLingoValue setter)
        {
            var text = nameTexts[nameIndex];
            if (!WebLingoMembers.TrySet(instance, text, value, heap, out error, out setter)) return false;
            var place = heap.AssignedPlaceOfById(instance, text, out var defId);
            if (place >= 0 && defId != 0)
            {
                _memberSites[siteIndex] = new MemberSite { DefinitionId = defId, Slot = place, Depth = 0, Kind = 1 };
                RememberField(function, pc, instance, nameIndex);
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void RememberMethodAt(WebLingoFunction function, int pc, int siteIndex, int nameIndex, WebLingoValue instance,
            WebLingoValue method)
        {
            if (nameMembers[nameIndex] == WebLingoMember.Dispose) return;
            if (!heap.TryFindDeclaredMethodById(instance, nameTexts[nameIndex], method, out var defId, out var depth, out var index)) return;
            _memberSites[siteIndex] = new MemberSite { DefinitionId = defId, Slot = index, Depth = depth, Kind = 2 };
            RememberMethod(function, _allCode, siteIndex - pc, pc, instance, method);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryGetInstanceMember(WebLingoFunction function, WebLingoInstruction[] code, int codeBase, int pc,
            WebLingoValue[] registers, int regBase, out WebLingoValue member, out WebLingoRuntimeError? error)
        {
            ref readonly var ins = ref code[codeBase + pc];
            var instance = registers[regBase + ins.B];
            var text = nameTexts[ins.C];
            error = null;
            if (function.MemberSites[pc] is FieldSite site && heap.TryGetPlaceOf(instance, site.Definition, site.Place, text, out member))
            {
                return true;
            }
            var optional = ins.OpCode == WebLingoOpCode.GetMember && ins.D != 0;
            if (!WebLingoMembers.TryGet(instance, nameMembers[ins.C], text, heap, optional, out member, out error)) return false;
            RememberField(function, pc, instance, ins.C);
            return true;
        }

        /// <summary><c>SetMember</c>'s, or a <c>SetField</c>'s by its name, field of an instance assigned, as its cache or the runtime finds it.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TrySetInstanceMember(WebLingoFunction function, WebLingoInstruction[] code, int codeBase, int pc,
            WebLingoValue[] registers, int regBase, out WebLingoRuntimeError? error, out WebLingoValue setter)
        {
            ref readonly var ins = ref code[codeBase + pc];
            var instance = registers[regBase + ins.A];
            var name = nameTexts[ins.B];
            (error, setter) = (null, WebLingoValue.Null);
            if (function.MemberSites[pc] is FieldSite site && heap.TrySetPlaceOf(instance, site.Definition, site.Place, name, registers[regBase + ins.C]))
            {
                return true;
            }
            if (!WebLingoMembers.TrySet(instance, name, registers[regBase + ins.C], heap, out error, out setter)) return false;
            RememberField(function, pc, instance, ins.B);
            return true;
        }

        /// <summary>A field an instance has assigned at one of its places, remembered for the instruction that reached it by name.</summary>
        private void RememberField(WebLingoFunction function, int pc, WebLingoValue instance, int name)
        {
            var place = heap.AssignedPlaceOf(instance, nameTexts[name], out var definition);
            if (place < 0 || function.MemberSites[pc] is FieldSite same && ReferenceEquals(same.Definition, definition) && same.Place == place)
            {
                return;
            }
            function.MemberSites[pc] = new FieldSite(definition!, place);
        }

        /// <summary><c>CallMethod</c>'s method where its cache found it last; false where its name must find it.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryGetCachedMethod(WebLingoFunction function, int pc, WebLingoValue instance, out WebLingoValue method)
        {
            method = WebLingoValue.Null;
            return function.MemberSites[pc] is MethodSite site
                && heap.TryGetDeclaredMethod(instance, site.Definition, site.Depth, site.Index, out method);
        }

        /// <summary>
        /// A method an instance's class declared, remembered for the instruction that called it by name, but for a disposal,
        /// which runs its chain; the name the instruction's, <c>CallMethod</c>'s or a spread's.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void RememberMethod(WebLingoFunction function, WebLingoInstruction[] code, int codeBase, int pc,
            WebLingoValue instance, WebLingoValue method)
        {
            var nameIndex = code[codeBase + pc].B;
            if (nameMembers[nameIndex] == WebLingoMember.Dispose) return;
            if (!heap.TryFindDeclaredMethod(instance, nameTexts[nameIndex], method, out var definition, out var depth, out var index)) return;
            if (function.MemberSites[pc] is MethodSite same && ReferenceEquals(same.Definition, definition) && same.Depth == depth
                && same.Index == index)
            {
                return;
            }
            function.MemberSites[pc] = new MethodSite(definition!, depth, index);
        }

        /// <summary><c>GetField</c>'s field at its place, given its destination; false where the name must read it.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryGetField(WebLingoValue[] registers, int regBase, WebLingoInstruction[] code, int codeBase, int pc)
        {
            ref readonly var ins = ref code[codeBase + pc];
            var target = registers[regBase + ins.B];
            if (target.Kind != WebLingoValueKind.Instance || !heap.TryGetPlace(target, ins.D, nameTexts[ins.C], out var value)) return false;
            registers[regBase + ins.A] = value;
            return true;
        }

        /// <summary><c>SetField</c>'s field assigned at its place; false where the name must assign it.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TrySetField(WebLingoValue[] registers, int regBase, WebLingoInstruction[] code, int codeBase, int pc)
        {
            ref readonly var ins = ref code[codeBase + pc];
            var target = registers[regBase + ins.A];
            return target.Kind == WebLingoValueKind.Instance && heap.TrySetPlace(target, ins.D, nameTexts[ins.B], registers[regBase + ins.C]);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private ref readonly WebLingoInstruction ByName(WebLingoInstruction[] code, int codeBase, int pc)
        {
            ref readonly var ins = ref code[codeBase + pc];
            _member[0] = ins with { OpCode = ins.OpCode == WebLingoOpCode.GetField ? WebLingoOpCode.GetMember : WebLingoOpCode.SetMember, D = 0 };
            return ref _member[0];
        }

        /// <summary><c>extend</c> (section 3.7): an extension's members given to the class <paramref name="target"/>, as a class's are.</summary>
        private bool TryExtendClass(WebLingoClassInfo info, WebLingoValue target, WebLingoValue[] registers, int regBase,
            WebLingoValue currentClosure, out WebLingoRuntimeError? error) =>
            heap.TryCheckClass(target, out error) && TryGiveMembers(info, target, registers, regBase, currentClosure, out error);

        /// <summary>
        /// A class's members, its declaration's or an extension's, each a closure made as its captures say, given to the class
        /// by the heap's method that gives a program's own while it runs: its constructor, its methods, a property's getter
        /// and setter among them, its static methods, and its static fields, <c>null</c> until they are set (section 3.7).
        /// The class, and each closure until the class holds it, are kept as roots, since making one may collect.
        /// </summary>
        private bool TryGiveMembers(WebLingoClassInfo info, WebLingoValue target, WebLingoValue[] registers, int regBase,
            WebLingoValue currentClosure, out WebLingoRuntimeError? error)
        {
            var roots = new WebLingoValue[] { target, WebLingoValue.Null };
            heap.AddRoots(roots);
            try
            {
                error = null;
                if (info.Constructor != -1)
                {
                    if (!TryMakeClosure(info.Constructor, registers, regBase, currentClosure, out roots[1], out error)) return false;
                    heap.GiveConstructor(target, roots[1], info.DefaultConstructor);
                }
                for (var i = 0; i < info.Methods.Count; i++)
                {
                    if (!TryMakeClosure(info.Methods[i].Function, registers, regBase, currentClosure, out roots[1], out error)
                        || !heap.TrySetMethod(target, info.Methods[i].Name, roots[1], out error))
                    {
                        return false;
                    }
                }
                for (var i = 0; i < info.StaticMethods.Count; i++)
                {
                    if (!TryMakeClosure(info.StaticMethods[i].Function, registers, regBase, currentClosure, out roots[1], out error)
                        || !heap.TrySetStaticMethod(target, info.StaticMethods[i].Name, roots[1], out error,
                            module.Functions[info.StaticMethods[i].Function].HasThis))
                    {
                        return false;
                    }
                }
                for (var i = 0; i < info.StaticFields.Count; i++)
                {
                    if (!heap.TryDeclareStatic(target, info.StaticFields[i], WebLingoValue.Null, out error)) return false;
                }
                return true;
            }
            finally
            {
                heap.RemoveLastRoots(roots);
            }
        }

        /// <summary>
        /// A native member's arguments, read where they are (section 3.9): after the instance it runs on, when that is the
        /// value just before them, as a method's call has it; else copied, the instance first, into the execution's own
        /// buffer, which no other call uses meanwhile, a built-in calling nothing of the VM's.
        /// </summary>
        private ReadOnlySpan<WebLingoValue> NativeArguments(WebLingoValue self, int withThis, WebLingoValue[] arguments, int first, int count)
        {
            if (withThis == 0) return new ReadOnlySpan<WebLingoValue>(arguments, first, count);
            if (first > 0 && arguments[first - 1] == self) return new ReadOnlySpan<WebLingoValue>(arguments, first - 1, count + 1);
            if (_nativeArguments.Length < count + 1) _nativeArguments = new WebLingoValue[count + 1];
            _nativeArguments[0] = self;
            Array.Copy(arguments, first, _nativeArguments, 1, count);
            return new ReadOnlySpan<WebLingoValue>(_nativeArguments, 0, count + 1);
        }

        private WebLingoValue[] _nativeArguments = new WebLingoValue[4];

        /// <summary>
        /// Calls a built-in with the <paramref name="count"/> arguments from <paramref name="first"/> on, read where they are,
        /// its result written once it has returned. Its failure, even an exception, is a runtime error.
        /// </summary>
        private WebLingoRuntimeError? CallBuiltin(IWebLingoBuiltinFunction builtin, WebLingoValue[] values, int first, int count, out WebLingoValue result)
        {
            result = WebLingoValue.Null;
            try
            {
                if (!builtin.TryInvoke(new ReadOnlySpan<WebLingoValue>(values, first, count), heap, out result, out var error))
                {
                    return error ?? new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, $"'{builtin.Name}' failed.");
                }
                return null;
            }
            catch (Exception exception)
            {
                return new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, $"'{builtin.Name}' failed: {exception.Message}");
            }
        }

        /// <summary>
        /// A native member that only calls its built-in (section 3.9): the built-in called in its place, given the instance
        /// first when the call has one, the member's frame never made, what the member gives going to
        /// <paramref name="result"/>; its failure, even an exception, a runtime error where the member was called. False,
        /// leaving the call to the member's frame, for a disposal's call or a text's, which go on when that frame returns.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryCallNative(WebLingoFunction function, WebLingoValue self, int withThis, WebLingoValue[] arguments, int first,
            int count, WebLingoValue[] registers, int result, WebLingoValue constructed, Frame[] frames, int depth,
            out WebLingoRuntimeError? error)
        {
            error = null;
            if (result < 0 || (depth + 1 < frames.Length && frames[depth + 1] is { Waiter: not null } or { DisposeChain: not null })) return false;
            var builtin = builtins[function.NativeBuiltin];
            var values = NativeArguments(self, withThis, arguments, first, count);
            try
            {
                if (!builtin.TryInvoke(values, heap, out var given, out error))
                {
                    error ??= new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, $"'{builtin.Name}' failed.");
                    return true;
                }
                registers[result] = function.NativeResult switch
                {
                    WebLingoNativeResult.LastArgument => values[^1],
                    WebLingoNativeResult.Nothing => constructed,
                    _ => given
                };
            }
            catch (Exception exception)
            {
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, $"'{builtin.Name}' failed: {exception.Message}");
            }
            return true;
        }

        /// <summary>
        /// Calls a built-in with its arguments read where they are, in the registers, its result written once it has
        /// returned. Its failure, even an exception, is a runtime error.
        /// </summary>
        private WebLingoRuntimeError? CallBuiltin(IWebLingoBuiltinFunction builtin, WebLingoValue[] registers, int regBase, in WebLingoInstruction instruction)
        {
            try
            {
                if (!builtin.TryInvoke(new ReadOnlySpan<WebLingoValue>(registers, regBase + instruction.C, instruction.D), heap, out var result, out var error))
                {
                    if (error is null && builtin is IWebLingoCallingBuiltin calling) return Begin(calling, registers, regBase, instruction);
                    return error ?? new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, $"'{builtin.Name}' failed.");
                }
                registers[regBase + instruction.A] = result;
                return null;
            }
            catch (Exception exception)
            {
                return new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, $"'{builtin.Name}' failed: {exception.Message}");
            }
        }
        /// <summary>Detaches frames and callbacks from <c>heap</c> before <c>heap.ReleaseAll()</c> runs.</summary>
        public List<Frame> DetachFromHeap()
        {
            var freedFrames = new List<Frame>();
            for (var i = 0; i < _frames.Length; i++)
            {
                if (_frames[i] is { } frame)
                {
                    _frames[i] = null!;
                    if (!frame.Collected)
                    {
                        frame.Collected = true;
                        freedFrames.Add(frame);
                    }
                }
            }
            var waiting = heap.WaitingTasks();
            for (var i = 0; i < waiting.Count; i++)
            {
                var (taskVal, frameObj) = waiting[i];
                var task = heap.GetTask(taskVal);
                task.Frame = null;
                task.FrameRoots = null;
                if (frameObj is Frame waitingFrame && !waitingFrame.Collected)
                {
                    waitingFrame.Collected = true;
                    freedFrames.Add(waitingFrame);
                }
            }
            waiting.Free();
            if (_resumeFrame is not null)
            {
                if (!_resumeFrame.Collected)
                {
                    _resumeFrame.Collected = true;
                    freedFrames.Add(_resumeFrame);
                }
                _resumeFrame = null;
            }
            heap.Frames = null;
            heap.ValueFrames = null;
            heap.Scheduler = null;
            return freedFrames;
        }

        /// <summary>Frees this execution's internal tables, frames, callables, and joined clones after <c>heap</c> is released.</summary>
        public void FreeInternal(List<Frame> freedFrames)
        {
            for (var i = 0; i < freedFrames.Count; i++) freedFrames[i].Free();
            freedFrames.Free();
            _frames = [];
            _callStack = [];
            for (var i = 0; i < _callables.Length; i++)
            {
                if (_callables[i] is { } callable)
                {
                    _callables[i] = null!;
                    callable.Free();
                }
            }
            if (_modules is not null)
            {
                _modules.FreeInternal();
                _modules.Free();
                _modules = null!;
            }
            if (_scheduler is not null)
            {
                _scheduler.FreeInternal();
                _scheduler.Free();
                _scheduler = null!;
            }
            _linked.Free();
            if (_madeAlready is not null)
            {
                _madeAlready.Free();
                _madeAlready = null;
            }
            _unitClosures.Free();
            _toClean.Free();
            _layouts.Free();
            _hostRetained.Free();
            _hostRetainedFree.Free();
            _trampolineOffsets.Free();
            if (_nameTexts is not null)
            {
                _nameTexts.Free();
                _nameTexts = null;
            }
            if (_text is not null)
            {
                _text.Free();
                _text = null;
            }
            if (_calls is not null)
            {
                _calls.Free();
                _calls = null;
            }
            if (_joinedOwned is not null)
            {
                // Release module reference before freeing cloned WebLingoCompiledModule records.
                module = null!;
                FreeJoinedOwned(_joinedOwned);
                _joinedOwned = null;
            }
        }

        private static void FreeJoinedOwned(List<object> list)
        {
            // Reverse order frees parent records (WebLingoCompiledModule, WebLingoClassInfo) before the
            // IReadOnlyList<T> instances they reference, so interface fields are released while targets are alive.
            for (var i = list.Count - 1; i >= 0; i--)
            {
                object? item = list[i];
                list[i] = null!;
                switch (item)
                {
                    case WebLingoCompiledModule x: item = null; x.Free(); break;
                    case WebLingoFunction x: item = null; x.Free(); break;
                    case WebLingoUnitInfo x: item = null; x.Free(); break;
                    case WebLingoClassInfo x: item = null; x.Free(); break;
                    case List<WebLingoUnitInfo> x: item = null; x.Free(); break;
                    case List<WebLingoFunction> x: item = null; x.Free(); break;
                    case List<WebLingoClassInfo> x: item = null; x.Free(); break;
                    case List<WebLingoClassMethod> x: item = null; x.Free(); break;
                    case List<int> x: item = null; x.Free(); break;
                    case List<WebLingoErrorClass> x: item = null; x.Free(); break;
                    case List<WebLingoConstant> x: item = null; x.Free(); break;
                    case List<WebLingoImport> x: item = null; x.Free(); break;
                }
            }
            list.Free();
        }
    }

    private static WebLingoArithmeticOperator ArithmeticOf(WebLingoOpCode opCode) => opCode switch
    {
        WebLingoOpCode.Add => WebLingoArithmeticOperator.Add,
        WebLingoOpCode.Subtract => WebLingoArithmeticOperator.Subtract,
        WebLingoOpCode.Multiply => WebLingoArithmeticOperator.Multiply,
        WebLingoOpCode.Remainder => WebLingoArithmeticOperator.Remainder,
        WebLingoOpCode.IntegerDivide => WebLingoArithmeticOperator.IntegerDivide,
        _ => WebLingoArithmeticOperator.Divide
    };

    private static WebLingoComparisonOperator ComparisonOf(WebLingoOpCode opCode) => opCode switch
    {
        WebLingoOpCode.Equal => WebLingoComparisonOperator.Equal,
        WebLingoOpCode.NotEqual => WebLingoComparisonOperator.NotEqual,
        WebLingoOpCode.Less => WebLingoComparisonOperator.Less,
        WebLingoOpCode.LessOrEqual => WebLingoComparisonOperator.LessOrEqual,
        WebLingoOpCode.Greater => WebLingoComparisonOperator.Greater,
        _ => WebLingoComparisonOperator.GreaterOrEqual
    };

    private static WebLingoSourceSpan SpanOf(WebLingoFunction function, int pc) =>
        function.Spans is { } spans && pc < spans.Count ? spans[pc] : new WebLingoSourceSpan(0, 0);

    private static WebLingoExecutionResult Failure(string code, string message, WebLingoSourceSpan span) =>
        new(false, new WebLingoDiagnostic(code, WebLingoDiagnosticSeverity.Error, message, span));

    /// <summary>A failure at an instruction of a function, naming the file the function is in, if not the program's (section 3.9).</summary>
    private static WebLingoExecutionResult Failure(string code, string message, WebLingoFunction function, int pc) =>
        new(false, new WebLingoDiagnostic(code, WebLingoDiagnosticSeverity.Error, message, SpanOf(function, pc)) { Source = function.Source });
}
