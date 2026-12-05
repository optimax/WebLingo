using System.Diagnostics.CodeAnalysis;
namespace WebLingo.Runtime;

public interface IWebLingoDisposable { void Dispose(); }
public enum WebLingoOperationState { Created, Pending, Completed, Failed, Cancelled }
public readonly record struct WebLingoWorkerId(int Value);

/// <summary>
/// What a VM executes a module in (specification, section 8.4, "VM"): the worker that owns the execution, a
/// cancellation signal, an instruction budget, a resource budget, and the runtime services that give it the host's
/// built-ins.
/// </summary>
public sealed record WebLingoExecutionContext(WebLingoWorkerId OwnerWorkerId)
{
    /// <summary>How many instructions a VM runs between two looks at the cancellation signal, every VM alike.</summary>
    public const int CancellationInterval = 1024;

    public IWebLingoRuntimeServices Services { get; init; } = WebLingoBuiltinRegistry.None;
    public WebLingoCancellationSignal? Cancellation { get; init; }
    /// <summary>
    /// The line a position stands at, a UTF-16 index into a file of the program, named as its runtime errors name it, null
    /// for the program's own, which a message may name, the host knowing its files' texts: a <c>DeadlockError</c>'s, "made
    /// at line 12, awaited at line 30" (section 3.8, "Tasks completed by hand"); none by default, the message then
    /// naming no lines.
    /// </summary>
    public Func<string?, int, int>? Lines { get; init; }

    /// <summary>How many instructions the execution may run before it is stopped (WL3003).</summary>
    public long InstructionBudget { get; init; } = long.MaxValue;

    /// <summary>
    /// How many instructions a cancelled execution's cleanup may run, its <c>finally</c> blocks and disposals, before it is
    /// stopped at once (section 9, "A cancelled request's cleanup, parts", part 2).
    /// </summary>
    public long CleanupInstructions { get; init; } = 10_000_000;

    /// <summary>How long, by <see cref="Clock"/>, a cancelled execution's cleanup may take before it is stopped at once.</summary>
    public long CleanupMilliseconds { get; init; } = 5_000;
    public WebLingoResourceBudget Resources { get; init; } = WebLingoResourceBudget.Default;

    /// <summary>The time limit in milliseconds for a regular expression match in this execution. The default is one second.</summary>
    public int RegexTimeoutMilliseconds { get; init; } = WebLingoHeap.DefaultRegexTimeoutMilliseconds;

    /// <summary>The host's clock, which <c>delay</c>'s timers wait on; without one, the execution runs in virtual time (section 3.8).</summary>
    public IWebLingoExecutionClock? Clock { get; init; }

    /// <summary>
    /// The platform's wall clock, which <c>DateTime.now()</c> and <c>DateTime.utcNow()</c> read (section 3.2, "Dates and
    /// times"); without one, they are WL3001.
    /// </summary>
    public WebLingo.Platform.Abstractions.IWebLingoClock? WallClock { get; init; }

    /// <summary>The server's own time zone, a date's local time's; without one, the server's zone is UTC.</summary>
    public WebLingo.Platform.Abstractions.IWebLingoTimeZone? TimeZone { get; init; }

    /// <summary>
    /// Where the execution's text goes, which a native module's functions reach through the heap
    /// (<see cref="WebLingoHeap.Output"/>), as <c>std:console</c>'s <c>write</c> does (section 3.9); none by default.
    /// </summary>
    public IWebLingoTextOutput? Output { get; init; }

    /// <summary>
    /// Where the execution's errors go, a script's standard error under <c>weblingo</c>, which <c>std:console</c>'s
    /// <c>writeError</c> and <c>writeErrorLn</c> reach through the heap (<see cref="WebLingoHeap.ErrorOutput"/>, section
    /// 3.9); none by default.
    /// </summary>
    public IWebLingoTextOutput? ErrorOutput { get; init; }

    private static readonly IReadOnlyDictionary<string, string> s_emptyParameters = new Dictionary<string, string>();

    /// <summary>
    /// The values its host gives the program's parameters (<c>param name;</c>, section 3.9), each a string, as
    /// <c>weblingo run script.wlg name=value</c> gives them; none by default.
    /// </summary>
    public IReadOnlyDictionary<string, string> Parameters { get; init; } = s_emptyParameters;

    /// <summary>
    /// The platform's files, which <c>std:fs</c> reaches through the heap (<see cref="WebLingoHeap.FileSystem"/>, section
    /// 7.4); none by default, its functions then WL3001.
    /// </summary>
    public WebLingo.Platform.Abstractions.IWebLingoFileSystem? FileSystem { get; init; }

    /// <summary>
    /// The platform's network, which <c>std:http</c> and <c>std:net</c> reach through the heap (<see cref="WebLingoHeap.Network"/>,
    /// section 7.9), the hosts the application may reach its own; none by default, their functions then WL3001.
    /// </summary>
    public WebLingo.Platform.Abstractions.IWebLingoNetwork? Network { get; init; }

    /// <summary>
    /// The platform's databases, which <c>std:db</c> reaches through the heap (<see cref="WebLingoHeap.Databases"/>, section
    /// 7.11), those the configuration names among them; none by default, its functions then WL3001.
    /// </summary>
    public WebLingo.Platform.Abstractions.IWebLingoDatabases? Databases { get; init; }

    /// <summary>
    /// The platform's mail, which <c>std:mail</c> reaches through the heap (<see cref="WebLingoHeap.Mail"/>, section 7.17),
    /// the servers the configuration names among it; none by default, its functions then WL3001.
    /// </summary>
    public WebLingo.Platform.Abstractions.IWebLingoMail? Mail { get; init; }

    /// <summary>The host's subprocess runner, if the execution is allowed to launch local programs.</summary>
    public WebLingo.Platform.Abstractions.IWebLingoProcessRunner? Processes { get; init; }

    /// <summary>
    /// What the application's configuration allows its native modules, each setting's name and the names its
    /// <c>"allow"</c> lists, <c>"com": { "allow": ["ADODB.Connection"] }</c>, which a native module reads through the heap
    /// (<see cref="WebLingoHeap.Allowed"/>, section 3.10); none by default.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Allowed { get; init; }

    /// <summary>
    /// The platform's cryptography, which <c>std:crypto</c> reaches through the heap (<see cref="WebLingoHeap.Crypto"/>,
    /// section 7.10); none by default, its functions then WL3001.
    /// </summary>
    public WebLingo.Platform.Abstractions.IWebLingoCrypto? Crypto { get; init; }

    /// <summary>
    /// The machine's environment, which <c>std:env</c> reaches through the heap (<see cref="WebLingoHeap.Environment"/>,
    /// section 7.15), as far as the application may read it; none by default, its members then WL3001.
    /// </summary>
    public WebLingo.Platform.Abstractions.IWebLingoEnvironment? Environment { get; init; }

    /// <summary>
    /// The execution's log, which <c>std:log</c> writes to through the heap (<see cref="WebLingoHeap.Log"/>, section 6.12,
    /// "Logging"): its host's, for its request, under <c>wasp</c>, the standard error under <c>weblingo</c>; none by
    /// default, its lines then written nowhere.
    /// </summary>
    public WebLingo.Platform.Abstractions.IWebLingoLogWriter? Log { get; init; }

    /// <summary>
    /// The console's input, which <c>std:console</c>'s <c>readLine</c> and the others read through the heap
    /// (<see cref="WebLingoHeap.ConsoleInput"/>); none by default, their reads then an <c>IOError</c>.
    /// </summary>
    public WebLingo.Platform.Abstractions.IWebLingoConsoleInput? ConsoleInput { get; init; }

    /// <summary>
    /// The console itself, which <c>std:console</c>'s <c>Console</c> controls through the heap (<see cref="WebLingoHeap.Console"/>,
    /// section 3.9, "The console: <c>std:console</c>"); none by default, its members then an <c>IOError</c>.
    /// </summary>
    public WebLingo.Platform.Abstractions.IWebLingoConsole? Console { get; init; }

    /// <summary>
    /// The host's side of the execution's scheduler, on which work runs off the worker, its outcome posted back to it
    /// (section 7.8, WL-P007); without one, nothing asynchronous but the execution's own tasks and timers runs.
    /// </summary>
    public WebLingo.Platform.Abstractions.IWebLingoSchedulerHost? SchedulerHost { get; init; }

    /// <summary>
    /// Whether the VM returns, rather than waits on its worker's thread, when the execution has nothing to run but waits
    /// for work off its worker, or for a timer's time on the host's clock (section 6.6): its result then says it waits
    /// (<see cref="WebLingoExecutionResult.Waiting"/>), and its host calls the VM's <c>Resume()</c> once the scheduler host
    /// has been posted work, or the timer's time has come, on the same worker. False by default, the VM waiting itself.
    /// </summary>
    public bool Suspends { get; init; }

    /// <summary>
    /// How many instructions the execution runs, where it suspends (<see cref="Suspends"/>), before it yields its worker, as at
    /// an <c>await</c> already done, so that its host runs the other requests' ready work first, never another task of its
    /// own (section 9, "M0.24 parts", part 2): its VM looks at it where it looks at its budget, before whichever instruction
    /// comes, its result then waiting (<see cref="WebLingoExecutionResult.Waiting"/>) for no time, 0; the count begun again
    /// where it goes on. 0, by default, for none.
    /// </summary>
    public long Quantum { get; init; }

    /// <summary>The host's workers, which <c>std:workers</c> reaches through the heap (<see cref="WebLingoHeap.Workers"/>); none by default.</summary>
    public IWebLingoWorkers? Workers { get; init; }

    /// <summary>
    /// The memory its site's requests share, or its program's workers under <c>weblingo</c>, which <c>std:shared</c> reaches
    /// through the heap (<see cref="WebLingoHeap.Shared"/>; section 6.12, "Memory a site's requests share"); none by default.
    /// </summary>
    public WebLingo.Platform.Abstractions.IWebLingoSharedStore? Shared { get; init; }

    /// <summary>
    /// Whether the execution is a worker's (section 9, "M0.26 parts", part 2): it goes on after its top level has ended
    /// while any of its tasks is ready, due or waits for work off its worker, a message among it, and ends once none is;
    /// and an exception nothing caught is copied into its result (<see cref="WebLingoExecutionResult.Thrown"/>), for its
    /// parent. False by default, an execution ending with its top level, its tasks still running cancelled (section 3.8).
    /// </summary>
    public bool IsWorker { get; init; }
}

/// <summary>
/// The resources an execution may take: registers (a module that needs more is not run, WL3003), and its heap's
/// units (<see cref="WebLingoHeap"/>; an allocation beyond them is WL3003), and how deep calls may nest (WL3003). The
/// defaults are arbitrary, and easy to change.
/// </summary>
public sealed record WebLingoResourceBudget(int MaxRegisters, long MaxHeapUnits = WebLingoHeap.DefaultMaxUnits, int MaxCallDepth = 10_000)
{
    public static WebLingoResourceBudget Default { get; } = new(65535);
}

/// <summary>
/// Asks an execution to stop. The VM looks at it as it runs (every so many instructions) and stops with WL3004.
/// WebLingo's own signal, not .NET's <c>CancellationToken</c>, so that the core does not depend on .NET's
/// asynchronous model (WL-P007).
/// </summary>
public sealed class WebLingoCancellationSignal
{
    private volatile bool _requested;
    private volatile string? _limit;
    public bool IsCancellationRequested => _requested;

    /// <summary>
    /// The limit the execution passed, where it was asked to stop for one, its host's words for it, which the host reports
    /// as WL3003, a limit's, rather than the WL3004 the VM stops with; null where it was cancelled otherwise, or not at all.
    /// </summary>
    public string? Limit => _limit;

    public void Cancel() => _requested = true;

    /// <summary>Asks the execution to stop because it passed a limit, <paramref name="limit"/> saying which, the first kept.</summary>
    public void Exceeded(string limit)
    {
        _limit ??= limit;
        _requested = true;
    }
}

/// <summary>A host built-in function, such as <c>write</c>.</summary>
public interface IWebLingoBuiltinFunction
{
    string Name { get; }
    int Arity { get; }
    /// <summary>
    /// Calls the function with exactly <see cref="Arity"/> script values, whose objects are in <paramref name="heap"/>,
    /// where any it makes go too.
    /// </summary>
    bool TryInvoke(ReadOnlySpan<WebLingoValue> arguments, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error);
}

/// <summary>
/// Values a heap's owner holds where the heap cannot see them, as a VM's frames do, their registers and closures, which it
/// gives the heap's collector when it collects, rather than adding them as roots and removing them on each call
/// (specification, section 5.6, "Where the time goes", cause 4).
/// </summary>
public interface IWebLingoRootSource
{
    /// <summary>Adds the arrays whose values are roots now.</summary>
    void AddRootArrays(List<WebLingoValue[]> arrays);
}

/// <summary>
/// A root source that copies its active frame values into a reusable list (used by a flat register-stack VM so calls
/// allocate no per-frame arrays and touch no reference-counted array fields during execution).
/// </summary>
public interface IWebLingoValueRootSource
{
    /// <summary>Appends the active root values to <paramref name="roots"/>.</summary>
    void CopyRoots(List<WebLingoValue> roots);
}

/// <summary>
/// A built-in that writes its argument as text, as <c>write</c> does: a VM gives it the text of its argument, as a
/// string, when the argument holds an instance whose class overrides <c>toString()</c>, having run that method
/// (specification, section 3.7); otherwise the argument itself, whose text <see cref="WebLingoValueFormatter"/> gives.
/// </summary>
public interface IWebLingoTextBuiltin : IWebLingoBuiltinFunction;

/// <summary>The runtime services a host gives an execution; M0.6 has its built-ins.</summary>
public interface IWebLingoRuntimeServices
{
    bool TryGetBuiltin(string name, [MaybeNullWhen(false)] out IWebLingoBuiltinFunction builtin);
    IReadOnlyList<IWebLingoBuiltinFunction> Builtins { get; }
}

/// <summary>The host's built-ins, by name.</summary>
public sealed class WebLingoBuiltinRegistry : IWebLingoRuntimeServices
{
    private readonly Dictionary<string, IWebLingoBuiltinFunction> _byName = new(StringComparer.Ordinal);
    private readonly List<IWebLingoBuiltinFunction> _inOrder = [];

    public WebLingoBuiltinRegistry(params IWebLingoBuiltinFunction[] builtins)
    {
        foreach (var builtin in builtins) Register(builtin);
    }

    public static WebLingoBuiltinRegistry None { get; } = new();

    public IReadOnlyList<IWebLingoBuiltinFunction> Builtins => _inOrder;

    public void Register(IWebLingoBuiltinFunction builtin)
    {
        if (!_byName.TryAdd(builtin.Name, builtin))
        {
            throw new ArgumentException($"A built-in named '{builtin.Name}' is already registered.", nameof(builtin));
        }
        _inOrder.Add(builtin);
    }

    public bool TryGetBuiltin(string name, [MaybeNullWhen(false)] out IWebLingoBuiltinFunction builtin) =>
        _byName.TryGetValue(name, out builtin);
}

/// <summary>Where a host sends a script's text output, as it is written; a line break in it is LF.</summary>
public interface IWebLingoTextOutput
{
    void Write(string text);
}

/// <summary>
/// An output that may hold more than its reader has taken, as a web page's does while its client is slow (specification,
/// section 6.12, "Streaming"): a writer that can wait, waits for it before writing more.
/// </summary>
public interface IWebLingoWaitingOutput : IWebLingoTextOutput
{
    /// <summary>Whether it holds more than its reader has taken, so that a writer should wait before writing more.</summary>
    bool IsFull { get; }

    /// <summary>Calls <paramref name="ready"/> once, from any thread, when it can take more, or will take nothing more; at once if it can now.</summary>
    void WhenReady(Action ready);
}
