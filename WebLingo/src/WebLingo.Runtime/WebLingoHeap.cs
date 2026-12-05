using System.Runtime.CompilerServices;
using WebLingo.Core;
namespace WebLingo.Runtime;

/// <summary>
/// A worker-local heap (specification, sections 4.1 to 4.3): the objects a script makes, which values refer to by
/// handle, never by a .NET reference. It has WebLingo's own tracing collector, nonmoving mark-and-sweep: a
/// collection marks what the roots (the arrays its owner registers, such as the VM's registers and constants) refer
/// to, through every object that refers to others, and frees the rest, whose handles are reused. Its objects are
/// strings, closures (a function and the cells it captures), cells (one variable that closures share, which has no
/// value until it is initialized), arrays, maps and sets (section 3.6), and classes, instances and bound methods
/// (section 3.7).
/// <para>
/// Its size is counted in units: a string's length in UTF-16 code units, a closure's capture count, an array's
/// element count and a map's or a set's entry count (which grow and shrink with them), each plus
/// <see cref="ObjectOverhead"/>. A collection runs when an allocation would pass the next threshold, which is twice
/// what was live after the last collection, and at least <see cref="FirstCollectionAt"/>; an allocation that does
/// not fit in the budget even after a collection is an error (WL3003). These numbers are arbitrary, and are
/// constants that are easy to change.
/// </para>
/// </summary>
public sealed class WebLingoHeap
{
    /// <summary>The default budget: 64 million units, about 128 MB of strings.</summary>
    public const long DefaultMaxUnits = 64L * 1024 * 1024;
    /// <summary>
    /// How large the heap may grow before its first collection, and before any while little is live: small, so that what a
    /// program makes and drops is freed before .NET's own collector, which keeps every object the heap's table holds,
    /// moves it to its older generations, where it is dear to collect (the specification, section 5.6, "Where the time
    /// goes", cause 1): 32K units, two million instances of two fields made and dropped spending 13 ms in .NET's
    /// collections where 1M units spent 286, in place of 1M (23 November 2026).
    /// </summary>
#if NATIVE_CSHARP
    public const long FirstCollectionAt = 64 * 1024;
#else
    public const long FirstCollectionAt = 32 * 1024;
#endif
    /// <summary>What every object counts, beyond its content, so that many small objects are bounded too.</summary>
    public const int ObjectOverhead = 16;

    private readonly long _maxUnits;
    private readonly TimeSpan _regexTimeout;
    private WebLingoHeapNode?[] _nodes = new WebLingoHeapNode?[64];
    private string?[] _strings = new string?[64];
    private byte[]?[] _bytes = new byte[]?[64];
    private byte[] _slotKinds = new byte[64];
    private int[] _scalarCounts = new int[64];
    private int[] _closureFunc = new int[64];
    private Cell?[] _closureCell0 = new Cell?[64];
    private readonly char[] _intBuffer = new char[24];
    private int _objectCount;
    private int[] _freeStack = new int[64];
    private int _freeCount;
    private bool[] _marked = [];
    private int[] _pending = new int[256];
    private readonly List<WebLingoValue[]> _frameArrays = [];
    private readonly List<WebLingoValue> _scheduledRoots = [];
    private readonly List<LayoutDescriptor> _layoutDescriptors = [];
    private readonly Dictionary<string, int> _nameIds = new(StringComparer.Ordinal);
    private int _nextNameId = 1;
    private int _nextDefinitionId = 1;
    private const int MaxInstancePool = 4096;
    private const int MaxMapPool = 1024;
    private const int MaxArrayPool = 1024;
    private const int MaxCellPool = 4096;
    private const int MaxClosurePool = 4096;
    private const int MaxBoundPool = 1024;
    private InstanceObject?[] _instancePool = new InstanceObject?[256];
    private int _instancePoolCount;
    private MapObject?[] _mapPool = new MapObject?[64];
    private int _mapPoolCount;
    private ArrayObject?[] _arrayPool = new ArrayObject?[64];
    private int _arrayPoolCount;
    private Cell?[] _cellPool = new Cell?[256];
    private int _cellPoolCount;
    private Closure?[] _closurePool = new Closure?[256];
    private int _closurePoolCount;
    private BoundMethodObject?[] _boundPool = new BoundMethodObject?[64];
    private int _boundPoolCount;
    private readonly List<WebLingoValue[]> _roots = [];
    private long _nextCollectionAt = FirstCollectionAt;

    public WebLingoHeap(long maxUnits = DefaultMaxUnits) : this(maxUnits, DefaultRegexTimeoutMilliseconds) { }

    public WebLingoHeap(long maxUnits, int regexTimeoutMilliseconds)
    {
        if (regexTimeoutMilliseconds is < 1 or > MaxRegexTimeoutMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(regexTimeoutMilliseconds));
        _maxUnits = maxUnits;
        _regexTimeout = TimeSpan.FromMilliseconds(regexTimeoutMilliseconds);
    }

    /// <summary>The units the live and the not yet collected objects take.</summary>
    public long Units { get; private set; }
    public int ObjectCount => _objectCount - _freeCount;
    public int CollectionCount { get; private set; }

    /// <summary>Registers values the collector must keep, and everything they refer to, until they are removed.</summary>
    public void AddRoots(WebLingoValue[] roots) => _roots.Add(roots);

    /// <summary>Roots that grow and shrink, as a text being built holds them (<see cref="WebLingoTextBuilder"/>), last added first removed.</summary>
    private readonly List<List<WebLingoValue>> _listRoots = [];

    public void AddRoots(List<WebLingoValue> roots) => _listRoots.Add(roots);

    /// <summary>Roots kept for the heap's life, which nothing removes, as a host's instances for its execution are.</summary>
    private readonly List<WebLingoValue[]> _lastingRoots = [];

    /// <summary>
    /// Registers values the collector must keep, and everything they refer to, as long as the heap lives: what a host makes
    /// once for an execution, outside the frames' order, such as a request's instances (section 6.12).
    /// </summary>
    public void AddLastingRoots(WebLingoValue[] roots) => _lastingRoots.Add(roots);

    public void RemoveLastRoots(List<WebLingoValue> roots)
    {
        if (_listRoots.Count == 0 || _listRoots[^1] != roots) throw new InvalidOperationException("The roots are not the last added.");
        _listRoots.RemoveAt(_listRoots.Count - 1);
    }

    /// <summary>
    /// <c>Object</c>'s <c>toString()</c>, once the program has made <c>Object</c>: what every value that is not an
    /// instance has as its <c>toString</c>, and what a class that does not override it has (section 3.7).
    /// </summary>
    public WebLingoValue DefaultToString { get; set; }

    /// <summary>
    /// Whether a class has been given a <c>toString()</c> since <c>Object</c> was made, by its declaration, an
    /// <c>extend</c> or <c>setMethod</c>, so that writing a value may call one; never unset. Until then, every value's
    /// text is the formatter's, as <c>write</c> writes it (section 3.7).
    /// </summary>
    public bool ToStringGiven { get; private set; }

    /// <summary>The execution's tasks, which its VM runs, and which <c>delay</c> adds a timer to (section 3.8).</summary>
    public WebLingoScheduler? Scheduler { get; set; }

    /// <summary>The frames a VM runs, whose registers and closures are roots, which it gives when the heap collects.</summary>
    public IWebLingoRootSource? Frames { get; set; }

    /// <summary>Active flat-stack VM frame roots copied directly into a reusable scratch list on collection.</summary>
    public IWebLingoValueRootSource? ValueFrames { get; set; }

    /// <summary>Where the execution's text goes (<see cref="WebLingoExecutionContext.Output"/>), for native functions (section 3.9).</summary>
    public IWebLingoTextOutput? Output { get; set; }

    /// <summary>Where the execution's errors go (<see cref="WebLingoExecutionContext.ErrorOutput"/>), for <c>std:console</c>'s <c>writeError</c>.</summary>
    public IWebLingoTextOutput? ErrorOutput { get; set; }

    /// <summary>The platform's files (<see cref="WebLingoExecutionContext.FileSystem"/>), for native functions, <c>std:fs</c>'s (section 7.4).</summary>
    public WebLingo.Platform.Abstractions.IWebLingoFileSystem? FileSystem { get; set; }

    /// <summary>The platform's network (<see cref="WebLingoExecutionContext.Network"/>), for <c>std:http</c>'s and <c>std:net</c>'s functions (section 7.9).</summary>
    public WebLingo.Platform.Abstractions.IWebLingoNetwork? Network { get; set; }

    /// <summary>The platform's databases (<see cref="WebLingoExecutionContext.Databases"/>), for <c>std:db</c>'s functions (section 7.11).</summary>
    public WebLingo.Platform.Abstractions.IWebLingoDatabases? Databases { get; set; }

    /// <summary>The platform's mail (<see cref="WebLingoExecutionContext.Mail"/>), for <c>std:mail</c>'s functions (section 7.17).</summary>
    public WebLingo.Platform.Abstractions.IWebLingoMail? Mail { get; set; }

    public WebLingo.Platform.Abstractions.IWebLingoProcessRunner? Processes { get; set; }

    /// <summary>The host's workers (<see cref="WebLingoExecutionContext.Workers"/>), for <c>std:workers</c> (section 9, "M0.26 parts", part 2).</summary>
    public IWebLingoWorkers? Workers { get; set; }

    /// <summary>The memory its site's requests share (<see cref="WebLingoExecutionContext.Shared"/>), for <c>std:shared</c> (section 6.12).</summary>
    public WebLingo.Platform.Abstractions.IWebLingoSharedStore? Shared { get; set; }

    /// <summary>What the configuration allows native modules (<see cref="WebLingoExecutionContext.Allowed"/>), COM's objects (section 3.10).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Allowed { get; set; }

    /// <summary>The platform's cryptography (<see cref="WebLingoExecutionContext.Crypto"/>), for <c>std:crypto</c>'s functions (section 7.10).</summary>
    public WebLingo.Platform.Abstractions.IWebLingoCrypto? Crypto { get; set; }

    /// <summary>The machine's environment (<see cref="WebLingoExecutionContext.Environment"/>), for <c>std:env</c>'s members (section 7.15).</summary>
    public WebLingo.Platform.Abstractions.IWebLingoEnvironment? Environment { get; set; }

    /// <summary>The execution's log (<see cref="WebLingoExecutionContext.Log"/>), for <c>std:log</c>'s functions (section 6.12, "Logging").</summary>
    public WebLingo.Platform.Abstractions.IWebLingoLogWriter? Log { get; set; }

    /// <summary>The console's input (<see cref="WebLingoExecutionContext.ConsoleInput"/>), for <c>std:console</c>'s <c>readLine</c> and the others.</summary>
    public WebLingo.Platform.Abstractions.IWebLingoConsoleInput? ConsoleInput { get; set; }

    /// <summary>The console itself (<see cref="WebLingoExecutionContext.Console"/>), for <c>std:console</c>'s <c>Console</c>.</summary>
    public WebLingo.Platform.Abstractions.IWebLingoConsole? Console { get; set; }

    /// <summary>The class values of the native classes whose modules make their instances, each its class's (section 3.10).</summary>
    private Dictionary<object, WebLingoValue>? _nativeClassValues;

    /// <summary>
    /// Remembers a native class's class value, which the program made, for its module's functions to make instances of: a
    /// root of the collector's, since nothing else may hold it, a module joined while the program runs having told it from
    /// a top level that has ended (until 29 November 2026, it was not, and the class was freed while its module made
    /// instances of it).
    /// </summary>
    internal void RememberNativeClass(object nativeClass, WebLingoValue classValue) =>
        (_nativeClassValues ??= new Dictionary<object, WebLingoValue>(ReferenceEqualityComparer.Instance))[nativeClass] = classValue;

    /// <summary>A native class's class value, if the program has made it and told it.</summary>
    internal bool TryGetNativeClassValue(object nativeClass, out WebLingoValue classValue)
    {
        classValue = WebLingoValue.Null;
        return _nativeClassValues is not null && _nativeClassValues.TryGetValue(nativeClass, out classValue);
    }

    /// <summary>The native fallback of an instance's native class, if it has one (section 3.10).</summary>
    internal WebLingoNativeFallback? FallbackOf(WebLingoValue value) => (NativeClassOf(value) as WebLingoNativeClass)?.Fallback;

    /// <summary>The platform's wall clock (<see cref="WebLingoExecutionContext.WallClock"/>), which dates read (section 3.2).</summary>
    public WebLingo.Platform.Abstractions.IWebLingoClock? WallClock { get; set; }

    /// <summary>The server's own time zone (<see cref="WebLingoExecutionContext.TimeZone"/>); UTC without one.</summary>
    public WebLingo.Platform.Abstractions.IWebLingoTimeZone? TimeZone { get; set; }

    /// <summary>The host's side of the scheduler (<see cref="WebLingoExecutionContext.SchedulerHost"/>), which its operations run on (section 7.8).</summary>
    public WebLingo.Platform.Abstractions.IWebLingoSchedulerHost? SchedulerHost { get; set; }

    /// <summary>A new task, pending (section 3.8).</summary>
    public bool TryAllocateTask(out WebLingoValue task, out WebLingoRuntimeError? error) =>
        TryAllocate(new WebLingoTask(), WebLingoValueKind.Task, 2, out task, out error);

    public WebLingoTask GetTask(WebLingoValue task) => Get<WebLingoTask>(task, WebLingoValueKind.Task);

    /// <summary>
    /// A task <c>new Task()</c> made that something awaits and nothing has completed, the first the heap holds, and the
    /// first task waiting for it, which a program stuck on it is told so at (section 3.8, "Tasks completed by hand");
    /// false for none.
    /// </summary>
    /// <summary>
    /// The tasks whose functions wait, each its frame kept by the task, in the order the heap holds them (section 9, "A
    /// cancelled request's cleanup, parts", part 3).
    /// </summary>
    public List<(WebLingoValue Task, object Frame)> WaitingTasks()
    {
        var waiting = new List<(WebLingoValue, object)>();
        for (var i = 0; i < _objectCount; i++)
        {
            if (_slotKinds[i] == (byte)WebLingoValueKind.Task && _nodes[i] is WebLingoTask { Frame: { } frame })
                waiting.Add((WebLingoValue.FromHandle(WebLingoValueKind.Task, i), frame));
        }
        return waiting;
    }

    /// <summary>A task taken out of every task's waiters, so that no task's end resumes it.</summary>
    public void Withdraw(WebLingoValue task)
    {
        for (var i = 0; i < _objectCount; i++)
        {
            if (_slotKinds[i] == (byte)WebLingoValueKind.Task && _nodes[i] is WebLingoTask { Waiters.Count: > 0 } awaited)
                awaited.Waiters.Remove(task);
        }
    }

    public bool TryFindStuckTask(out WebLingoValue task, out WebLingoValue waiter)
    {
        for (var i = 0; i < _objectCount; i++)
        {
            if (_slotKinds[i] == (byte)WebLingoValueKind.Task && _nodes[i] is WebLingoTask { ByHand: true, State: WebLingoTaskState.Pending } found && found.Waiters.Count > 0)
            {
                (task, waiter) = (WebLingoValue.FromHandle(WebLingoValueKind.Task, i), found.Waiters[0]);
                return true;
            }
        }
        (task, waiter) = (WebLingoValue.Null, WebLingoValue.Null);
        return false;
    }

    /// <summary>The class <c>Object</c>, once the program has made it, whose methods every value has (section 3.7).</summary>
    public WebLingoValue ObjectClass { get; set; }

    /// <summary>
    /// The class <c>Iterator</c>, once the program has made it, whose instances an array's, a map's, a set's and a string's
    /// <c>iterate()</c> give (section 3.6); kept as <see cref="ObjectClass"/> is, by the program that made it.
    /// </summary>
    public WebLingoValue IteratorClass { get; set; }

    /// <summary>
    /// The class <c>Error</c>, once the program has made it, whose instances, and its subclasses', a message copies as errors
    /// (<see cref="WebLingoMessage"/>); kept as <see cref="ObjectClass"/> is, by the program that made it.
    /// </summary>
    public WebLingoValue ErrorClass { get; set; }

    /// <summary>
    /// Seals a class, a kind of value's (section 3.7, "Classes of values"): no class extends it, and <c>new</c> makes
    /// none of its values.
    /// </summary>
    public void SealClass(WebLingoValue classValue) => Get<ClassObject>(classValue, WebLingoValueKind.Class).Sealed = true;

    /// <summary>
    /// Marks a class as a kind of collection's, <c>Array</c>'s, <c>Map</c>'s or <c>Set</c>'s (section 3.7): <c>new</c>
    /// makes an empty one, and a class that extends it makes collections of that kind, of its own class, with fields.
    /// </summary>
    /// <summary>
    /// Whether a class whose methods values that are not instances reach, <c>Object</c> or a kind of value's, has been given
    /// methods or lost some, by an <c>extend</c>, <c>setMethod</c> or the like, so that such a value may have methods of its
    /// own (section 3.7).
    /// </summary>
    public bool Extended { get; private set; }

    /// <summary>
    /// The classes of the kinds of values the program has made, by <c>WebLingoValueClass</c>, which its VM keeps as roots; a
    /// value's methods are its kind's class's, once an <c>extend</c> has run (section 3.7).
    /// </summary>
    public WebLingoValue[]? ValueClasses { get; set; }

    /// <summary>
    /// How many times the methods of a class that others extend have changed: a class whose methods were gathered from
    /// its bases before the last change gathers them again when they are next looked up; a class that none extends is
    /// marked to gather them again by itself (section 3.7).
    /// </summary>
    private int _classVersion;

    /// <summary>
    /// What an <c>extend</c> names, and a class's base: a class, else WL3001, before anything is given to it (section 3.7).
    /// </summary>
    public bool TryCheckClass(WebLingoValue classValue, out WebLingoRuntimeError? error)
    {
        error = classValue.Kind == WebLingoValueKind.Class
            ? null
            : new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                $"{Capitalized(WebLingoValueFormatter.Describe(classValue, this))} cannot be extended: only a class can.");
        return error is null;
    }

    /// <summary>
    /// After a class's own methods change: its methods gathered anew when they are next looked up, and its subclasses'
    /// too; and, for a class whose methods values that are not instances reach, those values given their class's methods
    /// from then on (<see cref="Extended"/>, section 3.7).
    /// </summary>
    /// <summary>
    /// The names of the fields any class's instances have places for, and whether a class already made has since been given
    /// a method or a property of one of those names, which an instance's field of that name, already assigned, does not
    /// keep from being one: its place, once it is, is then never assigned directly, so that such an assignment is checked
    /// as any other is (specification, section 9, "M0.21 parts", part 2).
    /// </summary>
    private readonly HashSet<string> _placed = new(StringComparer.Ordinal);
    private bool _placesShadowed;
    private bool _staticShadowsPlace;

    private void Shadows(string name)
    {
        if (_placed.Count == 0) return;
        if (name.StartsWith("get:", StringComparison.Ordinal) || name.StartsWith("set:", StringComparison.Ordinal)) name = name[4..];
        if (_placed.Contains(name)) _placesShadowed = true;
    }

    private void ShadowsStatic(string name)
    {
        if (_placed.Count > 0 && _placed.Contains(name)) _staticShadowsPlace = true;
    }

    /// <summary>
    /// Gives a class made from a definition the places of its instances' fields, before its members, which it is being
    /// given until <see cref="Made"/>: those of <paramref name="layout"/>, where its base's are their first, else its base's
    /// (specification, section 9, "M0.21 parts", part 2).
    /// </summary>
    /// <summary>Returns a per-heap stable positive integer ID for a member name (used for zero-RC field lookups).</summary>
    public int InternNameId(string name)
    {
        if (_nameIds.TryGetValue(name, out var id)) return id;
        id = _nextNameId++;
        _nameIds.Add(name, id);
        return id;
    }

    public void GiveFields(WebLingoValue classValue, string[] layout, object? definition = null)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        var defId = definition is not null ? _nextDefinitionId++ : 0;
        target.Making = true;
        target.Definition = definition;
        target.DefinitionId = defId;
        target.DeclaredLayout = layout;
        target.Layout = LayoutOver(target, layout);
        target.LayoutDefinition = ReferenceEquals(target.Layout, layout) ? definition : null;
        target.LayoutDefinitionId = ReferenceEquals(target.Layout, layout) ? defId : 0;
        target.LayoutInfo = MakeLayoutDescriptor(target.Layout, target.LayoutDefinition, target.LayoutDefinitionId);
        target.PlaceSafe = false;
        foreach (var name in target.Layout) _placed.Add(name);
    }

    private LayoutDescriptor MakeLayoutDescriptor(string[] layout, object? definition, int definitionId)
    {
        if (layout.Length == 0 && definition is null && definitionId == 0) return s_emptyLayout;
        var nameIds = layout.Length == 0 ? [] : new int[layout.Length];
        for (var i = 0; i < layout.Length; i++) nameIds[i] = InternNameId(layout[i]);
        var descriptor = new LayoutDescriptor(layout, nameIds, definition, definitionId);
        _layoutDescriptors.Add(descriptor);
        return descriptor;
    }

    /// <summary>Zero-RC integer-ID field lookup for a cached <c>GetMember</c> site.</summary>
    public bool TryGetPlaceOfById(WebLingoValue instance, int definitionId, int place, out WebLingoValue value)
    {
        var fields = (InstanceObject)_nodes[instance.Handle]!;
        if (fields.LayoutInfo.DefinitionId == definitionId) return fields.TryGetPlaceDirect(place, out value);
        value = WebLingoValue.Null;
        return false;
    }

    /// <summary>Zero-RC integer-ID field write for a cached <c>SetMember</c> site.</summary>
    public bool TrySetPlaceOfById(WebLingoValue instance, int definitionId, int place, WebLingoValue value)
    {
        if (_placesShadowed) return false;
        var fields = (InstanceObject)_nodes[instance.Handle]!;
        if (fields.LayoutInfo.DefinitionId != definitionId) return false;
        var canInit = !_staticShadowsPlace && _natives is null && fields.ClassObject is { PlaceSafe: true }
            && Units + 1 <= _nextCollectionAt && Units + 1 <= _maxUnits;
        if (!fields.TrySetOrInitPlaceDirect(place, value, canInit, out var initialized)) return false;
        if (initialized) Units++;
        return true;
    }

    /// <summary>Zero-RC integer-ID field lookup for <c>GetField</c> (<c>this.name</c>).</summary>
    public bool TryGetPlaceById(WebLingoValue instance, int place, int nameId, out WebLingoValue value) =>
        ((InstanceObject)_nodes[instance.Handle]!).TryGetPlaceById(place, nameId, out value);

    /// <summary>Zero-RC integer-ID field write for <c>SetField</c> (<c>this.name = value</c>).</summary>
    public bool TrySetPlaceById(WebLingoValue instance, int place, int nameId, WebLingoValue value)
    {
        if (_placesShadowed) return false;
        var fields = (InstanceObject)_nodes[instance.Handle]!;
        var canInit = !_staticShadowsPlace && _natives is null && fields.ClassObject is { PlaceSafe: true }
            && Units + 1 <= _nextCollectionAt && Units + 1 <= _maxUnits;
        if (!fields.TrySetOrInitPlaceById(place, nameId, value, canInit, out var initialized)) return false;
        if (initialized) Units++;
        return true;
    }

    /// <summary>Records an instance's assigned field place and integer layout definition ID for inline caching.</summary>
    public int AssignedPlaceOfById(WebLingoValue instance, string name, out int definitionId)
    {
        definitionId = 0;
        if (instance.Kind != WebLingoValueKind.Instance || _nodes[instance.Handle] is not InstanceObject fields) return -1;
        var id = fields.LayoutInfo.DefinitionId;
        if (id == 0) return -1;
        var place = fields.AssignedPlaceOf(name);
        if (place >= 0) definitionId = id;
        return place;
    }

    /// <summary>Zero-RC integer-ID cached method lookup for <c>CallMethod</c>.</summary>
    public bool TryGetDeclaredMethodById(WebLingoValue instance, int definitionId, int depth, int index, out WebLingoValue method)
    {
        method = WebLingoValue.Null;
        var fields = (InstanceObject)_nodes[instance.Handle]!;
        if (fields.OtherCount != 0) return false;
        var current = fields.ClassObject ?? Get<ClassObject>(fields.Class, WebLingoValueKind.Class);
        if (current.DefinitionId != definitionId) return false;
        if (depth == 0)
        {
            if (current.Changed || current.Making || (uint)index >= (uint)current.Declared.Count) return false;
            method = current.Declared[index];
            return true;
        }
        for (var i = 0; ; i++)
        {
            if (current.Changed || current.Making) return false;
            if (i == depth) break;
            if (current.Base.Kind != WebLingoValueKind.Class) return false;
            current = Get<ClassObject>(current.Base, WebLingoValueKind.Class);
        }
        if ((uint)index >= (uint)current.Declared.Count) return false;
        method = current.Declared[index];
        return true;
    }

    /// <summary>Finds a declared method's integer definition ID, base depth, and declared index for inline caching.</summary>
    public bool TryFindDeclaredMethodById(WebLingoValue instance, string name, WebLingoValue method, out int definitionId, out int depth,
        out int index)
    {
        (definitionId, depth, index) = (0, 0, -1);
        if (instance.Kind != WebLingoValueKind.Instance || _nodes[instance.Handle] is not InstanceObject { OtherCount: 0 } fields
            || fields.HasPlace(name))
        {
            return false;
        }
        var current = fields.ClassObject ?? Get<ClassObject>(fields.Class, WebLingoValueKind.Class);
        var madeId = current.DefinitionId;
        if (madeId == 0) return false;
        for (; ; depth++)
        {
            if (current.Changed || current.Making || current.DefinitionId == 0) return false;
            if (current.OwnMethods.TryGetValue(name, out var own))
            {
                if (own != method) return false;
                index = current.Declared.IndexOf(method);
                if (index < 0) return false;
                definitionId = madeId;
                return true;
            }
            if (current.Base.Kind != WebLingoValueKind.Class) return false;
            current = Get<ClassObject>(current.Base, WebLingoValueKind.Class);
        }
    }

    /// <summary>
    /// A member's cache's field (specification, section 9, "M0.21 parts", part 3): an instance's, of a value of the kind
    /// <c>Instance</c>, at <paramref name="place"/>, where its places are <paramref name="definition"/>'s and it has
    /// assigned the field there; false otherwise.
    /// </summary>
    public bool TryGetPlaceOf(WebLingoValue instance, object definition, int place, string name, out WebLingoValue value)
    {
        if (_nodes[instance.Handle] is InstanceObject fields && ReferenceEquals(fields.Definition, definition))
        {
            return fields.TryGetPlace(place, name, out value);
        }
        value = WebLingoValue.Null;
        return false;
    }

    /// <summary>The cache's field assigned at its place, as <see cref="TrySetPlace"/> assigns it, where the instance's places are the definition's.</summary>
    public bool TrySetPlaceOf(WebLingoValue instance, object definition, int place, string name, WebLingoValue value)
    {
        if (_placesShadowed || _nodes[instance.Handle] is not InstanceObject fields || !ReferenceEquals(fields.Definition, definition))
            return false;
        if (fields.TrySetPlace(place, name, value)) return true;
        if (!_staticShadowsPlace && _natives is null && fields.ClassObject is { PlaceSafe: true }
            && Units + 1 <= _nextCollectionAt && Units + 1 <= _maxUnits
            && fields.TryInitPlace(place, name, value))
        {
            Units++;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Where an instance has assigned a field of its places, for a member's cache to remember, and the definition its
    /// places are; -1 where its places are no definition's, or the field is not one of them, or not assigned.
    /// </summary>
    public int AssignedPlaceOf(WebLingoValue instance, string name, out object? definition)
    {
        definition = null;
        if (instance.Kind != WebLingoValueKind.Instance || _nodes[instance.Handle] is not InstanceObject { Definition: { } made } fields)
        {
            return -1;
        }
        var place = fields.AssignedPlaceOf(name);
        if (place >= 0) definition = made;
        return place;
    }

    /// <summary>
    /// A member's cache's method (specification, section 9, "M0.21 parts", part 3): the method an instance's class, of
    /// <paramref name="definition"/>, has from the class <paramref name="depth"/> bases up, its definition's
    /// <paramref name="index"/>th, where each class up to that one is unchanged since it was made, and the instance has no
    /// field outside its places, which could hold a function of the method's name; false otherwise.
    /// </summary>
    public bool TryGetDeclaredMethod(WebLingoValue instance, object definition, int depth, int index, out WebLingoValue method)
    {
        method = WebLingoValue.Null;
        if (_nodes[instance.Handle] is not InstanceObject { OtherCount: 0 } fields) return false;
        var current = fields.ClassObject ?? Get<ClassObject>(fields.Class, WebLingoValueKind.Class);
        if (!ReferenceEquals(current.Definition, definition)) return false;
        for (var i = 0; ; i++)
        {
            if (current.Changed || current.Making) return false;
            if (i == depth) break;
            if (current.Base.Kind != WebLingoValueKind.Class) return false;
            current = Get<ClassObject>(current.Base, WebLingoValueKind.Class);
        }
        if ((uint)index >= (uint)current.Declared.Count) return false;
        method = current.Declared[index];
        return true;
    }

    /// <summary>
    /// Where an instance's method was found, for a member's cache to remember: the definition of the instance's class, how
    /// many bases up it was declared, and its place among that class's declared methods; false where the instance's class,
    /// or one up to that class, is no definition's or has changed, the instance has a field outside its places, or the
    /// method's name is one of its places.
    /// </summary>
    public bool TryFindDeclaredMethod(WebLingoValue instance, string name, WebLingoValue method, out object? definition, out int depth,
        out int index)
    {
        (definition, depth, index) = (null, 0, -1);
        if (instance.Kind != WebLingoValueKind.Instance || _nodes[instance.Handle] is not InstanceObject { OtherCount: 0 } fields
            || fields.HasPlace(name))
        {
            return false;
        }
        var current = fields.ClassObject ?? Get<ClassObject>(fields.Class, WebLingoValueKind.Class);
        if (current.Definition is not { } made) return false;
        for (; ; depth++)
        {
            if (current.Changed || current.Making || current.Definition is null) return false;
            if (current.OwnMethods.TryGetValue(name, out var own))
            {
                if (own != method) return false;
                index = current.Declared.IndexOf(method);
                if (index < 0) return false;
                definition = made;
                return true;
            }
            if (current.Base.Kind != WebLingoValueKind.Class) return false;
            current = Get<ClassObject>(current.Base, WebLingoValueKind.Class);
        }
    }

    /// <summary>A class made from a definition, given its members: a method given it from now on may shadow a field.</summary>
    public void Made(WebLingoValue classValue)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        target.Making = false;
        target.PlaceSafe = ComputePlaceSafe(target);
    }

    private bool ComputePlaceSafe(ClassObject target)
    {
        var layout = target.Layout;
        if (layout.Length == 0 || target.Changed) return false;
        for (var i = 0; i < layout.Length; i++)
        {
            var n = layout[i];
            if (n.Length > 2 && n[0] == '_' && n[1] == '_') return false;
        }
        for (var current = target; ;)
        {
            if (current.Changed) return false;
            for (var i = 0; i < layout.Length; i++)
            {
                var n = layout[i];
                if (current.StaticFields.Count > 0 && current.StaticFields.ContainsKey(n)) return false;
                if (current.OwnMethods.Count > 0
                    && (current.OwnMethods.ContainsKey(n)
                        || current.OwnMethods.ContainsKey("get:" + n)
                        || current.OwnMethods.ContainsKey("set:" + n)))
                {
                    return false;
                }
            }
            if (current.Base.Kind != WebLingoValueKind.Class) break;
            current = Get<ClassObject>(current.Base, WebLingoValueKind.Class);
        }
        return true;
    }

    /// <summary>The places a class's instances have: those its definition gave it, where its base's are their first, else its base's.</summary>
    private string[] LayoutOver(ClassObject target, string[]? declared)
    {
        var baseLayout = target.Base.Kind == WebLingoValueKind.Class ? Get<ClassObject>(target.Base, WebLingoValueKind.Class).Layout : [];
        if (declared is null || declared.Length < baseLayout.Length) return baseLayout;
        for (var i = 0; i < baseLayout.Length; i++)
        {
            if (!string.Equals(declared[i], baseLayout[i], StringComparison.Ordinal)) return baseLayout;
        }
        return declared;
    }

    /// <summary>
    /// <c>GetField</c>'s field (specification, section 9, "M0.21 parts", part 2): an instance's, a value of the kind
    /// <c>Instance</c>, at its place, where the instance has <paramref name="name"/> there and has assigned it; false
    /// otherwise, the VM reading it by its name then.
    /// </summary>
    public bool TryGetPlace(WebLingoValue instance, int place, string name, out WebLingoValue value)
    {
        if (_nodes[instance.Handle] is InstanceObject fields) return fields.TryGetPlace(place, name, out value);
        value = WebLingoValue.Null;
        return false;
    }

    /// <summary>
    /// <c>SetField</c>'s field: an instance's at its place, where the instance has <paramref name="name"/> there and has
    /// assigned it already (or is initializing a safe declared place without static/setter collisions), and no class made
    /// has been given a method or a property of such a field's name since; false otherwise.
    /// </summary>
    public bool TrySetPlace(WebLingoValue instance, int place, string name, WebLingoValue value)
    {
        if (_placesShadowed || _nodes[instance.Handle] is not InstanceObject fields) return false;
        if (fields.TrySetPlace(place, name, value)) return true;
        if (!_staticShadowsPlace && _natives is null && fields.ClassObject is { PlaceSafe: true }
            && Units + 1 <= _nextCollectionAt && Units + 1 <= _maxUnits
            && fields.TryInitPlace(place, name, value))
        {
            Units++;
            return true;
        }
        return false;
    }

    private void MethodsChanged(ClassObject target, WebLingoValue classValue)
    {
        Regather(target);
        if (!Extended && ReachesValues(classValue)) Extended = true;
    }

    /// <summary>A class's methods, and its subclasses', gathered anew when they are next looked up.</summary>
    private void Regather(ClassObject target)
    {
        if (target.HasSubclasses) _classVersion++;
        else target.Version = -1;
    }

    /// <summary>Whether a class is <c>Object</c> or a kind of value's, whose methods values that are not instances have.</summary>
    private bool ReachesValues(WebLingoValue classValue)
    {
        if (classValue == ObjectClass) return true;
        if (ValueClasses is not { } classes) return false;
        for (var i = 0; i < classes.Length; i++)
        {
            if (classes[i] == classValue) return true;
        }
        return false;
    }

    /// <summary>
    /// A class's units grown, or shrunk, by a change to its members since it had <paramref name="before"/>, within the
    /// budget (WL3003).
    /// </summary>
    private bool TryGrow(ClassObject target, int before, out WebLingoRuntimeError? error)
    {
        var grown = Size(target) - before;
        if (!TryReserve(grown, out error)) return false;
        Units += grown;
        return true;
    }

    /// <summary>A class, its methods gathered anew from its bases if an extension has run since they last were.</summary>
    private ClassObject Current(ClassObject target) => target.Version == _classVersion ? target : Gather(target);

    /// <summary>A class's methods, its base's with its own in their place, and its disposal (section 3.7).</summary>
    private ClassObject Gather(ClassObject target)
    {
        var methods = target.Methods;
        methods.Clear();
        WebLingoValue[] inherited = [];
        if (target.Base.Kind == WebLingoValueKind.Class)
        {
            var baseObject = Current(Get<ClassObject>(target.Base, WebLingoValueKind.Class));
            foreach (var (name, closure) in baseObject.Methods) methods[name] = closure;
            inherited = baseObject.DisposeChain;
        }
        foreach (var (name, closure) in target.OwnMethods) methods[name] = closure;
        // Its properties' getters and setters, by the property's name, so that a member's read or assignment finds one
        // without making a name (section 3.7).
        target.Getters = target.Setters = null;
        foreach (var (name, closure) in methods)
        {
            if (name.StartsWith("get:", StringComparison.Ordinal))
            {
                (target.Getters ??= new Dictionary<string, WebLingoValue>(StringComparer.Ordinal))[name[4..]] = closure;
            }
            else if (name.StartsWith("set:", StringComparison.Ordinal))
            {
                (target.Setters ??= new Dictionary<string, WebLingoValue>(StringComparer.Ordinal))[name[4..]] = closure;
            }
        }
        // The methods and getters whose names the runtime knows by number, by that number, and its indexer (section 3.9).
        (target.KnownMethods, target.KnownGetters, target.IndexGetter, target.IndexSetter) = (null, null, WebLingoValue.Null, WebLingoValue.Null);
        foreach (var (name, closure) in methods)
        {
            if (name == WebLingoIndexers.Getter) target.IndexGetter = closure;
            else if (name == WebLingoIndexers.Setter) target.IndexSetter = closure;
            var getter = name.StartsWith("get:", StringComparison.Ordinal);
            var member = WebLingoMembers.Find(getter ? name[4..] : name);
            if (member == WebLingoMember.Unknown || name.StartsWith("set:", StringComparison.Ordinal)) continue;
            (getter ? target.KnownGetters ??= new WebLingoValue[KnownMemberCount] : target.KnownMethods ??= new WebLingoValue[KnownMemberCount])
                [(int)member] = closure;
        }
        // Its disposal: its own dispose method, if it has one, then its base's disposal (section 3.7).
        var disposeChain = inherited;
        if (target.OwnMethods.TryGetValue("dispose", out var own))
        {
            disposeChain = new WebLingoValue[inherited.Length + 1];
            disposeChain[0] = own;
            for (var i = 0; i < inherited.Length; i++) disposeChain[i + 1] = inherited[i];
        }
        target.DisposeChain = disposeChain;
        Array.Clear(target.LookedUp);
        target.Version = _classVersion;
        return target;
    }

    /// <summary>
    /// A class's method by its name, current methods' (<see cref="Current"/>): one of the names it was last looked up by,
    /// compared by reference, the program's names being the same strings each time, what that lookup found; else its
    /// methods' table, the name and what it found remembered in place of the oldest (the specification, section 5.6,
    /// "Where the time goes", cause 3).
    /// </summary>
    private static bool FindMethod(ClassObject target, string name, out WebLingoValue closure)
    {
        var names = target.LookedUp;
        for (var i = 0; i < names.Length; i++)
        {
            if (ReferenceEquals(names[i], name))
            {
                closure = target.Found[i];
                return closure.Kind != WebLingoValueKind.Null;
            }
        }
        var found = target.Methods.TryGetValue(name, out closure);
        var at = target.NextLookedUp;
        names[at] = name;
        target.Found[at] = found ? closure : WebLingoValue.Null;
        target.NextLookedUp = (at + 1) % names.Length;
        return found;
    }

    /// <summary>
    /// Marks a class as a kind of value's, <c>Boolean</c>'s, <c>Integer</c>'s, <c>String</c>'s, <c>Bytes</c>' or another's
    /// (section 3.7): <c>new</c> on it makes a plain value, and a class that extends it makes instances that hold one.
    /// </summary>
    public void MarkValueClass(WebLingoValue classValue, WebLingoValueKind kind)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        target.Holds = kind;
        target.IsValueClass = true;
    }

    /// <summary>
    /// Whether <c>new</c> on a class with so many arguments makes a plain value: on a kind of value's class itself,
    /// <c>new Integer(42)</c>, but for <c>new Function()</c>, an instance of <c>Function</c> holding a function that does
    /// nothing (section 3.7).
    /// </summary>
    public bool MakesPlainValue(WebLingoValue classValue, int count) =>
        Get<ClassObject>(classValue, WebLingoValueKind.Class) is { IsValueClass: true } target
        && !(target.Holds == WebLingoValueKind.Function && count == 0);

    /// <summary>Whether a value can be called: a function, a built-in, a bound method, or an instance holding one.</summary>
    public bool IsCallable(WebLingoValue value) =>
        Held(value).Kind is WebLingoValueKind.Function or WebLingoValueKind.Builtin or WebLingoValueKind.BoundMethod;

    /// <summary>
    /// The values from <paramref name="from"/> on, each an instance holding a value given as that value, where any is one,
    /// a copy; false, and nothing copied, where none is: a built-in taking a value of a kind takes an instance holding one,
    /// as that value (section 3.7, "No sealed classes").
    /// </summary>
    public bool TryUnwrapHeld(ReadOnlySpan<WebLingoValue> values, int from, out WebLingoValue[] unwrapped)
    {
        unwrapped = [];
        var any = false;
        for (var i = from; i < values.Length && !any; i++) any = IsHolding(values[i]);
        if (!any) return false;
        unwrapped = values.ToArray();
        for (var i = from; i < unwrapped.Length; i++) unwrapped[i] = Held(unwrapped[i]);
        return true;
    }

    /// <summary>Whether a value is an instance of a class extending a kind of value, which holds one (section 3.7).</summary>
    public bool IsHolding(WebLingoValue value) => value.Kind == WebLingoValueKind.Instance && Get<InstanceObject>(value, WebLingoValueKind.Instance).Holds;

    /// <summary>The value an instance of a class extending a kind of value holds; any other value itself.</summary>
    public WebLingoValue Held(WebLingoValue value) =>
        value.Kind == WebLingoValueKind.Instance && Get<InstanceObject>(value, WebLingoValueKind.Instance) is { Holds: true } holding
            ? holding.Value
            : value;

    /// <summary>
    /// <c>hold(this, value)</c>, the built-in classes' constructors': the instance holds the value, which must be of its
    /// class's kind, a number given to a class extending <c>Number</c> as a binary64 (WL3001 otherwise).
    /// </summary>
    public bool TrySetHeld(WebLingoValue instance, WebLingoValue value, out WebLingoRuntimeError? error)
    {
        error = null;
        if (instance.Kind == WebLingoValueKind.Class && value.Kind == WebLingoValueKind.Array) return TryShapeClass(instance, value, out error);
        if (instance.Kind == WebLingoValueKind.Module && instance.HasClass)
        {
            // Module's constructor, super(name), names a module a class extending it made (section 3.7, "No sealed classes").
            if (value.Kind != WebLingoValueKind.String)
            {
                error = ModuleNameArgument("Module").Wrong(value, this);
                return false;
            }
            Get<ModuleObject>(instance, WebLingoValueKind.Module).Name = GetString(value);
            return true;
        }
        if (!IsHolding(instance))
        {
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                $"{Capitalized(WebLingoValueFormatter.Describe(instance, this))} cannot hold a value.");
            return false;
        }
        var target = Get<InstanceObject>(instance, WebLingoValueKind.Instance);
        var classObject = Get<ClassObject>(target.Class, WebLingoValueKind.Class);
        if (!TryOfKind(classObject.Holds, classObject.Name, Held(value), out var held, out error)) return false;
        target.Value = held;
        return true;
    }

    /// <summary>
    /// <c>new Integer(42)</c>, <c>new Integer()</c> and the like: a plain value, the one given, or its kind's first (0,
    /// 0.0, <c>""</c>, <c>false</c>), not an instance (section 3.7).
    /// </summary>
    public bool TryMakeValue(WebLingoValue classValue, WebLingoValue[] values, int first, int count, out WebLingoValue result,
        out WebLingoRuntimeError? error)
    {
        // The result may go where the argument is, so the argument is read before the result is written.
        var classObject = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        if (classObject.MakesClasses) return TryNewClass(values, first, count, out result, out error);
        if (classObject.Makes == WebLingoValueKind.Module) return TryNewModule(classObject.Name, values, first, count, out result, out error);
        if (classObject.Makes == WebLingoValueKind.Task)
        {
            // new Task(): a task its program completes by hand (section 3.8, "Tasks completed by hand").
            result = WebLingoValue.Null;
            if (count != 0)
            {
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.WrongArgumentCount, $"'{classObject.Name}' takes 0 arguments, not {count}.");
                return false;
            }
            if (!TryAllocateTask(out result, out error)) return false;
            GetTask(result).ByHand = true;
            return true;
        }
        if (classObject.Holds == WebLingoValueKind.Regex) return TryMakeRegex(values, first, count, out result, out error);
        // new Bytes(…) and new DateTime(…) make what Bytes.from(…) and DateTime.utc(…) make (section 3.7, "No sealed classes").
        if (classObject.Holds == WebLingoValueKind.Bytes)
        {
            return WebLingoMembers.TryNewBytes(classObject.Name, values, first, count, this, out result, out error);
        }
        if (classObject.Holds == WebLingoValueKind.DateTime)
        {
            return WebLingoMembers.TryNewDateTime(classObject.Name, values, first, count, this, out result, out error);
        }
        if (classObject.Holds == WebLingoValueKind.BytesBuilder)
        {
            if (count == 0) return TryAllocateBytesBuilder(out result, out error);
            result = WebLingoValue.Null;
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.WrongArgumentCount, $"'{classObject.Name}' takes 0 arguments, not {count}.");
            return false;
        }
        if (count == 1) return TryOfKind(classObject.Holds, classObject.Name, Held(values[first]), out result, out error);
        result = WebLingoValue.Null;
        if (count > 1)
        {
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.WrongArgumentCount,
                $"'{classObject.Name}' takes 0 to 1 arguments, not {count}.");
            return false;
        }
        error = null;
        switch (classObject.Holds)
        {
            case WebLingoValueKind.Boolean:
                result = WebLingoValue.FromBoolean(false);
                return true;
            case WebLingoValueKind.Int64:
                result = WebLingoValue.FromInt64(0);
                return true;
            case WebLingoValueKind.Binary64:
                result = WebLingoValue.FromBinary64(0.0);
                return true;
            case WebLingoValueKind.Decimal:
                return TryAllocateDecimal(0m, out result, out error);
            default:
                return TryAllocateString("", out result, out error);
        }
    }

    /// <summary>A value as a class holding the kind given holds it: of that kind, an int64 a binary64 for <c>Number</c>.</summary>
    private bool TryOfKind(WebLingoValueKind kind, string className, WebLingoValue value, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        error = null;
        result = kind == WebLingoValueKind.Binary64 && value.Kind == WebLingoValueKind.Int64 ? WebLingoValue.FromBinary64(value.AsInt64) : value;
        if (result.Kind == kind) return true;
        if (kind == WebLingoValueKind.Decimal && value.Kind is WebLingoValueKind.Int64 or WebLingoValueKind.Binary64 or WebLingoValueKind.String)
        {
            // new Decimal(x): an integer exactly, a number explicitly converted, or a string read as a decimal's digits.
            if (value.Kind == WebLingoValueKind.String) return WebLingoConversions.TryParse(kind, GetString(value), this, out result, out error);
            if (value.Kind == WebLingoValueKind.Int64) return TryAllocateDecimal(value.AsInt64, out result, out error);
            var number = value.AsBinary64;
            if (double.IsFinite(number) && Math.Abs(number) < 7.9e28) return TryAllocateDecimal((decimal)number, out result, out error);
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, $"The number {WebLingoValueFormatter.Format(value)} is beyond a decimal's range.");
            result = WebLingoValue.Null;
            return false;
        }
        if (value.Kind == WebLingoValueKind.Decimal && kind is WebLingoValueKind.Binary64 or WebLingoValueKind.Int64)
        {
            // new Number(d), explicitly converted; new Integer(d), only a whole one, exactly.
            var held = GetDecimal(value);
            if (kind == WebLingoValueKind.Binary64)
            {
                result = WebLingoValue.FromBinary64((double)held);
                return true;
            }
            if (held == decimal.Truncate(held) && held >= long.MinValue && held <= long.MaxValue)
            {
                result = WebLingoValue.FromInt64((long)held);
                return true;
            }
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                $"The decimal {WebLingoValueFormatter.Format(value, this)} is not a whole number within 64 bits.");
            result = WebLingoValue.Null;
            return false;
        }
        if (value.Kind == WebLingoValueKind.String && kind is WebLingoValueKind.Int64 or WebLingoValueKind.Binary64 or WebLingoValueKind.Boolean)
        {
            // A string read as a literal of the class's kind, as its parse reads it (section 3.7).
            return WebLingoConversions.TryParse(kind, GetString(value), out result, out error);
        }
        if (kind == WebLingoValueKind.Function && result.Kind is WebLingoValueKind.Builtin or WebLingoValueKind.BoundMethod) return true;
        error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
            $"The class {className} holds {KindName(kind)}, not {WebLingoValueFormatter.Describe(value, this)}.");
        result = WebLingoValue.Null;
        return false;
    }

    private static string KindName(WebLingoValueKind kind) => kind switch
    {
        WebLingoValueKind.Boolean => "a Boolean",
        WebLingoValueKind.Int64 => "an integer",
        WebLingoValueKind.Binary64 => "a number",
        WebLingoValueKind.Decimal => "a decimal",
        WebLingoValueKind.Regex => "a regular expression",
        WebLingoValueKind.Function => "a function",
        WebLingoValueKind.Bytes => "bytes",
        WebLingoValueKind.BytesBuilder => "a bytes builder",
        WebLingoValueKind.DateTime => "a date",
        _ => "a string"
    };

    /// <summary>
    /// Arithmetic's result on an instance holding a value (section 3.7): a new instance of its class, holding the
    /// result, its constructor not run, with its fields, copied.
    /// </summary>
    public bool TryHoldAnew(WebLingoValue source, WebLingoValue value, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        var from = Get<InstanceObject>(source, WebLingoValueKind.Instance);
        var made = RentInstance(from.Class, from.ClassObject, from.LayoutInfo, holds: true);
        made.Value = value;
        for (var i = 0; i < from.Count; i++)
        {
            var (name, field) = from.At(i);
            made.Set(name, field);
        }
        return TryAllocate(made, WebLingoValueKind.Instance, made.Count, out result, out error);
    }

    /// <summary>The kind of value a class extending a kind of value holds, or null's for any other class.</summary>
    public WebLingoValueKind HeldKind(WebLingoValue instance) =>
        Get<ClassObject>(Get<InstanceObject>(instance, WebLingoValueKind.Instance).Class, WebLingoValueKind.Class).Holds;

    /// <summary>
    /// The constructor <c>new</c> runs (section 3.7): a class that declares none passes its arguments on to the nearest
    /// base that declares one, as if its constructor called <c>super(…)</c> with them; with no such base, its own, which
    /// takes none.
    /// </summary>
    public WebLingoValue ConstructorFor(WebLingoValue classValue)
    {
        var own = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        for (var target = own; target.DefaultConstructor && target.Base.Kind == WebLingoValueKind.Class;)
        {
            target = Get<ClassObject>(target.Base, WebLingoValueKind.Class);
            if (!target.DefaultConstructor) return target.Constructor;
        }
        return own.Constructor;
    }

    /// <summary>
    /// A module's instance (section 3.9): its name, and its exports, each a cell of its top level's, read as it is when
    /// read, from the <paramref name="count"/> values from <paramref name="first"/> on.
    /// </summary>
    public bool TryAllocateModule(string name, IReadOnlyList<string> exports, WebLingoValue[] values, int first, int count,
        out WebLingoValue module, out WebLingoRuntimeError? error)
    {
        var made = new ModuleObject(name);
        for (var i = 0; i < count; i++) made.Exports[exports[i]] = values[first + i];
        return TryAllocate(made, WebLingoValueKind.Module, count, out module, out error);
    }

    public string ModuleName(WebLingoValue module) => Get<ModuleObject>(module, WebLingoValueKind.Module).Name;

    /// <summary>The cell an export of a module is, by its name.</summary>
    public bool TryGetExport(WebLingoValue module, string name, out WebLingoValue cell) =>
        Get<ModuleObject>(module, WebLingoValueKind.Module).Exports.TryGetValue(name, out cell);

    public void MarkCollectionClass(WebLingoValue classValue, WebLingoValueKind kind)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        target.Makes = kind;
        target.IsCollectionClass = true;
    }

    /// <summary>
    /// The class of an instance, or of a collection a class extending <c>Array</c>, <c>Map</c> or <c>Set</c> made;
    /// <c>null</c> for any other value (section 3.7).
    /// </summary>
    public WebLingoValue ClassOfValue(WebLingoValue value) => value.Kind switch
    {
        WebLingoValueKind.Instance => Get<InstanceObject>(value, WebLingoValueKind.Instance).Class,
        // A class a metaclass made is its instance; any other class is Class's, which the caller finds (section 3.7).
        WebLingoValueKind.Class => Get<ClassObject>(value, WebLingoValueKind.Class).Metaclass,
        WebLingoValueKind.Array when value.HasClass => Get<ArrayObject>(value, WebLingoValueKind.Array).Instance?.Class ?? WebLingoValue.Null,
        WebLingoValueKind.Map or WebLingoValueKind.Set when value.HasClass =>
            Get<MapObject>(value, value.Kind).Instance?.Class ?? WebLingoValue.Null,
        WebLingoValueKind.Module when value.HasClass => Get<ModuleObject>(value, WebLingoValueKind.Module).Instance?.Class ?? WebLingoValue.Null,
        WebLingoValueKind.Task when value.HasClass =>
            (Get<WebLingoTask>(value, WebLingoValueKind.Task).Instance as InstanceObject)?.Class ?? WebLingoValue.Null,
        _ => WebLingoValue.Null
    };

    /// <summary>
    /// Declares a static field of a class, its own, holding <paramref name="value"/>, in place of a static method of its
    /// own of that name, but keeping the value of a static field of its own of that name: assigning a class a member it
    /// does not have, a class's declaration of a static field, and an <c>extend</c>'s, alike (section 3.7).
    /// </summary>
    public bool TryDeclareStatic(WebLingoValue classValue, string name, WebLingoValue value, out WebLingoRuntimeError? error)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        var before = Size(target);
        target.StaticMethods.Remove(name);
        target.ClassMethods?.Remove(name);
        target.StaticFields.TryAdd(name, value);
        ShadowsStatic(name);
        return TryGrow(target, before, out error);
    }

    /// <summary>
    /// Gives a class a static method, its own, in place of a static field, a constant included, or a static method of its
    /// name: a class's declaration of a static method, an <c>extend</c>'s, and <c>setStaticProperty</c>'s getter and
    /// setter, alike (section 3.7).
    /// </summary>
    public bool TrySetStaticMethod(WebLingoValue classValue, string name, WebLingoValue method, out WebLingoRuntimeError? error,
        bool takesClass = false)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        var before = Size(target);
        if (target.StaticFields.Remove(name)) target.Constants?.Remove(name);
        target.StaticMethods[name] = method;
        // A static method taking the class it is called on, a function with a receiver (section 3.7, "No sealed classes").
        if (takesClass) (target.ClassMethods ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
        else target.ClassMethods?.Remove(name);
        return TryGrow(target, before, out error);
    }

    /// <summary>
    /// The fields of an instance, or of a collection, or a module, of a class that extends <c>Array</c>, <c>Map</c>,
    /// <c>Set</c> or <c>Module</c>.
    /// </summary>
    private InstanceObject Fields(WebLingoValue value) => value.Kind switch
    {
        WebLingoValueKind.Array => Get<ArrayObject>(value, WebLingoValueKind.Array).Instance,
        WebLingoValueKind.Module => Get<ModuleObject>(value, WebLingoValueKind.Module).Instance,
        WebLingoValueKind.Task => Get<WebLingoTask>(value, WebLingoValueKind.Task).Instance as InstanceObject,
        WebLingoValueKind.Map or WebLingoValueKind.Set => Get<MapObject>(value, value.Kind).Instance,
        _ => Get<InstanceObject>(value, WebLingoValueKind.Instance)
    } ?? throw new ArgumentException("The collection has no class, and no fields.", nameof(value));

    /// <summary>Removes the roots added last, which must be <paramref name="roots"/>: a call's frame, as it returns.</summary>
    public void RemoveLastRoots(WebLingoValue[] roots)
    {
        if (_roots.Count == 0 || _roots[^1] != roots) throw new InvalidOperationException("The roots are not the last added.");
        _roots.RemoveAt(_roots.Count - 1);
    }

    public bool TryAllocateString(string text, out WebLingoValue value, out WebLingoRuntimeError? error)
    {
        var units = text.Length + ObjectOverhead;
        if (Units + units > _nextCollectionAt || Units + units > _maxUnits) Collect(null, WebLingoValue.Null, WebLingoValue.Null);
        if (Units + units > _maxUnits)
        {
            value = WebLingoValue.Null;
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.BudgetExceeded,
                $"A string of {text.Length} characters does not fit in the memory this execution may use.");
            return false;
        }
        var handle = AllocateSlot(WebLingoValueKind.String);
        _strings[handle] = text;
        _scalarCounts[handle] = -1;
        Units += units;
        value = WebLingoValue.FromHandle(WebLingoValueKind.String, handle);
        error = null;
        return true;
    }

    /// <summary>Formats <paramref name="number"/> as a base-10 ASCII string directly into the heap with O(1) scalar count.</summary>
    public bool TryAllocateInt64String(long number, out WebLingoValue value, out WebLingoRuntimeError? error)
    {
        var pos = FormatInt64Into(_intBuffer, number);
        var len = 24 - pos;
        var units = (long)len + ObjectOverhead;
        if (Units + units > _nextCollectionAt || Units + units > _maxUnits) Collect(null, WebLingoValue.Null, WebLingoValue.Null);
        if (Units + units > _maxUnits)
        {
            value = WebLingoValue.Null;
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.BudgetExceeded,
                $"A string of {len} characters does not fit in the memory this execution may use.");
            return false;
        }
        var text = new string(_intBuffer, pos, len);
        var handle = AllocateSlot(WebLingoValueKind.String);
        _strings[handle] = text;
        _scalarCounts[handle] = len;
        Units += units;
        value = WebLingoValue.FromHandle(WebLingoValueKind.String, handle);
        error = null;
        return true;
    }

    /// <summary>Formats <paramref name="number"/> right-aligned into a 24-char buffer, returning the start index.</summary>
    internal static int FormatInt64Into(char[] buf, long number)
    {
        var pos = 24;
        if (number == 0)
        {
            buf[--pos] = '0';
            return pos;
        }
        var negative = number < 0;
        var u = negative ? unchecked((ulong)(0L - number)) : (ulong)number;
        while (u >= 100)
        {
            var q = u / 100;
            var r = (int)(u - q * 100);
            u = q;
            buf[--pos] = (char)('0' + (r % 10));
            buf[--pos] = (char)('0' + (r / 10));
        }
        if (u >= 10)
        {
            var r = (int)u;
            buf[--pos] = (char)('0' + (r % 10));
            buf[--pos] = (char)('0' + (r / 10));
        }
        else
        {
            buf[--pos] = (char)('0' + (int)u);
        }
        if (negative) buf[--pos] = '-';
        return pos;
    }

    /// <summary>Concatenates two heap strings directly, propagating O(1) BMP/ASCII scalar counts.</summary>
    public bool TryAllocateStringConcat(WebLingoValue left, WebLingoValue right, out WebLingoValue value, out WebLingoRuntimeError? error)
    {
        var a = _strings[left.Handle]!;
        var b = _strings[right.Handle]!;
        var totalLen = a.Length + b.Length;
        var units = (long)totalLen + ObjectOverhead;
        if (Units + units > _nextCollectionAt || Units + units > _maxUnits)
        {
            Collect(null, left, right);
            a = _strings[left.Handle]!;
            b = _strings[right.Handle]!;
        }
        if (Units + units > _maxUnits)
        {
            value = WebLingoValue.Null;
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.BudgetExceeded,
                $"A string of {totalLen} characters does not fit in the memory this execution may use.");
            return false;
        }
        var combined = a + b;
        var handle = AllocateSlot(WebLingoValueKind.String);
        _strings[handle] = combined;
        _scalarCounts[handle] = _scalarCounts[left.Handle] == a.Length && _scalarCounts[right.Handle] == b.Length ? totalLen : -1;
        Units += units;
        value = WebLingoValue.FromHandle(WebLingoValueKind.String, handle);
        error = null;
        return true;
    }

    /// <summary>Ordinal equality of two heap strings.</summary>
    public bool StringEquals(WebLingoValue left, WebLingoValue right) =>
        left.Handle == right.Handle || string.Equals(_strings[left.Handle]!, _strings[right.Handle]!, StringComparison.Ordinal);

    /// <summary>Unicode scalar-value ordering of two heap strings.</summary>
    public int CompareStrings(WebLingoValue left, WebLingoValue right) =>
        left.Handle == right.Handle ? 0 : WebLingoOperators.CompareStrings(_strings[left.Handle]!, _strings[right.Handle]!);

    /// <summary>Ordinal substring check on two heap strings without cross-DLL StringComparison dispatch.</summary>
    public bool StringContains(WebLingoValue haystack, WebLingoValue needle)
    {
        var s = _strings[haystack.Handle]!;
        var sub = _strings[needle.Handle]!;
        var subLen = sub.Length;
        if (subLen == 0) return true;
        var limit = s.Length - subLen;
        if (limit < 0) return false;
        var first = sub[0];
        if (subLen == 1)
        {
            for (var i = 0; i <= limit; i++)
                if (s[i] == first) return true;
            return false;
        }
        var second = sub[1];
        for (var i = 0; i <= limit; i++)
        {
            if (s[i] == first && s[i + 1] == second)
            {
                var match = true;
                for (var j = 2; j < subLen; j++)
                {
                    if (s[i + j] != sub[j]) { match = false; break; }
                }
                if (match) return true;
            }
        }
        return false;
    }

    /// <summary>Returns the number of elements in a heap array.</summary>
    public int ArrayCount(WebLingoValue array) => Get<ArrayObject>(array, WebLingoValueKind.Array).Length;

    /// <summary>Copies an array's elements into <paramref name="destination"/> without materializing a <see cref="List{T}"/>.</summary>
    public void CopyArrayTo(WebLingoValue array, WebLingoValue[] destination, int destinationIndex)
    {
        var arr = Get<ArrayObject>(array, WebLingoValueKind.Array);
        if (arr.List is null)
        {
            if (arr.Count > 0) Array.Copy(arr.Items!, 0, destination, destinationIndex, arr.Count);
        }
        else
        {
            arr.List.CopyTo(destination, destinationIndex);
        }
    }

    /// <summary>Unchecked fast array element count for callers that already verified <c>Array</c> kind.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ArrayCountFast(WebLingoValue array)
    {
        var arr = (ArrayObject)_nodes[array.Handle]!;
        return arr.List is null ? arr.Count : ArrayCountListSlow(arr);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ArrayCountListSlow(ArrayObject arr) => arr.List!.Count;

    /// <summary>Unchecked fast map entry count for callers that already verified <c>Map</c> kind.</summary>
    public int MapCountFast(WebLingoValue map) => ((MapObject)_nodes[map.Handle]!).Count;

    /// <summary>Unchecked fast string scalar count for callers that already verified <c>String</c> kind.</summary>
    public long ScalarCountFast(WebLingoValue value)
    {
        var handle = value.Handle;
        var count = _scalarCounts[handle];
        if (count >= 0) return count;
        return _scalarCounts[handle] = (int)WebLingoMembers.ScalarCount(_strings[handle]!);
    }

    /// <summary>Fast in-bounds array read for plain arrays without List indirection or WebLingoMembers dispatch.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetArrayIndex(WebLingoValue array, long index, out WebLingoValue value)
    {
        var arr = (ArrayObject)_nodes[array.Handle]!;
        if (arr.List is null)
        {
            if ((ulong)index < (ulong)arr.Count)
            {
                value = arr.Items![(int)index];
                return true;
            }
            value = WebLingoValue.Null;
            return false;
        }
        return TryGetArrayIndexListSlow(arr, index, out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryGetArrayIndexListSlow(ArrayObject arr, long index, out WebLingoValue value)
    {
        if ((ulong)index < (ulong)arr.List!.Count)
        {
            value = arr.List[(int)index];
            return true;
        }
        value = WebLingoValue.Null;
        return false;
    }

    /// <summary>Fast in-bounds array write for plain arrays without List indirection or WebLingoMembers dispatch.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TrySetArrayIndex(WebLingoValue array, long index, WebLingoValue value)
    {
        var arr = (ArrayObject)_nodes[array.Handle]!;
        if (arr.List is null)
        {
            if ((ulong)index < (ulong)arr.Count)
            {
                arr.Items![(int)index] = value;
                return true;
            }
            return false;
        }
        return TrySetArrayIndexListSlow(arr, index, value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TrySetArrayIndexListSlow(ArrayObject arr, long index, WebLingoValue value)
    {
        if ((ulong)index < (ulong)arr.List!.Count)
        {
            arr.List[(int)index] = value;
            return true;
        }
        return false;
    }

    /// <summary>Fast push for plain arrays without List indirection or WebLingoMembers dispatch.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryPushArray(WebLingoValue array, WebLingoValue value, out WebLingoRuntimeError? error)
    {
        if (Units + 1 <= _nextCollectionAt && Units + 1 <= _maxUnits)
        {
            var arr = (ArrayObject)_nodes[array.Handle]!;
            if (arr.List is null)
            {
                arr.AddDirect(value);
                Units++;
                error = null;
                return true;
            }
        }
        return TryAddToArray(array, value, out error);
    }

    /// <summary>Fast string-key lookup for plain maps with last-key cache (zero re-hash after Map.has).</summary>
    public bool TryGetMapString(WebLingoValue map, WebLingoValue key, out WebLingoValue value)
    {
        var entries = (MapObject)_nodes[map.Handle]!;
        var keyHandle = key.Handle;
        if (entries.TryGetLastHit(keyHandle, CollectionCount, out value)) return true;
        return entries.TryGetStringCached(_strings[keyHandle]!, keyHandle, CollectionCount, out value);
    }

    /// <summary>Fast string-key write for plain maps without WebLingoMembers dispatch or double hashing.</summary>
    public bool TrySetMapString(WebLingoValue map, WebLingoValue key, WebLingoValue value, out WebLingoRuntimeError? error)
    {
        var entries = (MapObject)_nodes[map.Handle]!;
        var keyHandle = key.Handle;
        var text = _strings[keyHandle]!;
        if (entries.TryUpdateString(text, value, out var hash))
        {
            error = null;
            return true;
        }
        if (Units + 1 <= _nextCollectionAt && Units + 1 <= _maxUnits)
        {
            entries.AddNewStringWithHash(text, key, value, hash);
            Units++;
            error = null;
            return true;
        }
        if (!TryReserve(1, key, value, out error)) return false;
        entries.AddNewStringWithHash(_strings[key.Handle]!, key, value, hash);
        Units++;
        return true;
    }

    /// <summary>Returns whether a map contains the given string key, priming its last-key cache for an immediate read.</summary>
    public bool MapHasString(WebLingoValue map, WebLingoValue key)
    {
        var entries = (MapObject)_nodes[map.Handle]!;
        var keyHandle = key.Handle;
        return entries.TryGetStringCached(_strings[keyHandle]!, keyHandle, CollectionCount, out _);
    }

    /// <summary>The text of a string value of this heap.</summary>
    public string GetString(WebLingoValue value)
    {
        if (value.Kind != WebLingoValueKind.String) throw new ArgumentException($"The value is not a {WebLingoValueKind.String}.", nameof(value));
        return _strings[value.Handle] ?? throw new InvalidOperationException("The object was collected while in use.");
    }

    // Each string's count of Unicode scalar values is kept in _scalarCounts[handle] (-1 until counted, or set at
    // allocation time for known ASCII/BMP strings); and, for a string with a surrogate pair, where each of its scalar
    // values starts, made the first time a position in it is asked for.
    private Dictionary<int, int[]>? _starts;

    /// <summary>
    /// The number of Unicode scalar values in a string of this heap, a surrogate pair counting once: counted the first time
    /// it is asked for, and kept with the string.
    /// </summary>
    public long ScalarCount(WebLingoValue value)
    {
        if (value.Kind != WebLingoValueKind.String) throw new ArgumentException($"The value is not a {WebLingoValueKind.String}.", nameof(value));
        var handle = value.Handle;
        var count = _scalarCounts[handle];
        if (count >= 0) return count;
        var text = _strings[handle] ?? throw new InvalidOperationException("The object was collected while in use.");
        return _scalarCounts[handle] = (int)WebLingoMembers.ScalarCount(text);
    }

    /// <summary>
    /// The UTF-16 index at which a string's <paramref name="scalar"/>-th Unicode scalar value starts, its length for its
    /// count; the scalar values counted from 0 to its count.
    /// </summary>
    public int ScalarStart(WebLingoValue value, long scalar)
    {
        var count = ScalarCount(value);
        return count == GetString(value).Length ? (int)scalar : StartsOf(value, count)[scalar];
    }

    /// <summary>How many Unicode scalar values a string has before a UTF-16 index at which one of them starts.</summary>
    public long ScalarsBefore(WebLingoValue value, int index)
    {
        var count = ScalarCount(value);
        if (count == GetString(value).Length) return index;
        var starts = StartsOf(value, count);
        var (low, high) = (0, starts.Length - 1);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (starts[middle] < index) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    /// <summary>
    /// Where each of a string's scalar values starts, and its length after them, made once, kept with the string, and
    /// counted in the heap's units, two for each entry, as a string's characters are counted one each.
    /// </summary>
    private int[] StartsOf(WebLingoValue value, long count)
    {
        _starts ??= [];
        if (_starts.TryGetValue(value.Handle, out var starts)) return starts;
        var text = GetString(value);
        starts = new int[count + 1];
        var i = 0;
        for (var scalar = 0; scalar < count; scalar++)
        {
            starts[scalar] = i;
            i += i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1]) ? 2 : 1;
        }
        starts[count] = text.Length;
        _starts[value.Handle] = starts;
        Units += starts.Length * 2L;
        return starts;
    }

    /// <summary>
    /// New bytes (section 3.2, "Bytes"), holding <paramref name="data"/>, which the heap keeps and nothing may change after:
    /// immutable, as a string is. They take a unit for every eight bytes.
    /// </summary>
    public bool TryAllocateBytes(byte[] data, out WebLingoValue value, out WebLingoRuntimeError? error)
    {
        var units = ByteContentUnits(data.Length) + ObjectOverhead;
        if (Units + units > _nextCollectionAt || Units + units > _maxUnits) Collect(null, WebLingoValue.Null, WebLingoValue.Null);
        if (Units + units > _maxUnits)
        {
            value = WebLingoValue.Null;
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.BudgetExceeded,
                $"{data.Length} bytes do not fit in the memory this execution may use.");
            return false;
        }
        var handle = AllocateSlot(WebLingoValueKind.Bytes);
        _bytes[handle] = data;
        Units += units;
        value = WebLingoValue.FromHandle(WebLingoValueKind.Bytes, handle);
        error = null;
        return true;
    }

    /// <summary>Checks whether bytes of this length can be allocated, collecting if necessary, without allocating them.</summary>
    public bool TryFitBytes(int length, out WebLingoRuntimeError? error) =>
        TryReserve(ByteContentUnits(length) + ObjectOverhead, out error);

    private static long ByteContentUnits(int length) => (length + 7L) / 8;

    /// <summary>
    /// A new <c>BytesBuilder</c> (section 3.2, "Bytes"), empty: a buffer of bytes that grows, doubling, as bytes are added
    /// to it, charged a unit for every eight bytes of it, as bytes are.
    /// </summary>
    public bool TryAllocateBytesBuilder(out WebLingoValue value, out WebLingoRuntimeError? error) =>
        TryAllocate(new BytesBuilderObject(), WebLingoValueKind.BytesBuilder, (BytesBuilderObject.FirstCapacity + 7) / 8, out value, out error);

    /// <summary>How many bytes a <c>BytesBuilder</c> has.</summary>
    public int BuilderLength(WebLingoValue builder) => Get<BytesBuilderObject>(builder, WebLingoValueKind.BytesBuilder).Count;

    /// <summary>A <c>BytesBuilder</c>'s bytes so far, which a later add may change: for reading at once, never to keep.</summary>
    public ReadOnlySpan<byte> BuilderBytes(WebLingoValue builder)
    {
        var held = Get<BytesBuilderObject>(builder, WebLingoValueKind.BytesBuilder);
        return held.Buffer.AsSpan(0, held.Count);
    }

    /// <summary>
    /// Adds bytes at a <c>BytesBuilder</c>'s end, its buffer doubled where it must grow, the growth within the budget
    /// (WL3003), so that a builder of n bytes costs O(n), however many pieces it is built of.
    /// </summary>
    public bool TryAddToBuilder(WebLingoValue builder, ReadOnlySpan<byte> bytes, out WebLingoRuntimeError? error)
    {
        var held = Get<BytesBuilderObject>(builder, WebLingoValueKind.BytesBuilder);
        var needed = (long)held.Count + bytes.Length;
        if (needed > held.Buffer.Length)
        {
            var capacity = Math.Max(needed, Math.Min(2L * held.Buffer.Length, Array.MaxLength));
            var grown = (capacity + 7) / 8 - (held.Buffer.Length + 7) / 8;
            if (needed > Array.MaxLength || !TryReserve(grown, out error))
            {
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.BudgetExceeded, $"{needed} bytes do not fit in the memory this execution may use.");
                return false;
            }
            Units += grown;
            Array.Resize(ref held.Buffer, (int)capacity);
        }
        bytes.CopyTo(held.Buffer.AsSpan(held.Count));
        held.Count = (int)needed;
        error = null;
        return true;
    }

    /// <summary>A <c>BytesBuilder</c>'s bytes so far, as new bytes, immutable, which no later add changes.</summary>
    public bool TryBuilderToBytes(WebLingoValue builder, out WebLingoValue bytes, out WebLingoRuntimeError? error) =>
        TryAllocateBytes(BuilderBytes(builder).ToArray(), out bytes, out error);

    /// <summary>A new decimal (section 3.2), immutable, as a number is, in the heap since it is 128 bits.</summary>
    public bool TryAllocateDecimal(decimal value, out WebLingoValue result, out WebLingoRuntimeError? error) =>
        TryAllocate(new DecimalObject(value), WebLingoValueKind.Decimal, 2, out result, out error);

    /// <summary>The value a decimal of this heap holds.</summary>
    public decimal GetDecimal(WebLingoValue value) => Get<DecimalObject>(value, WebLingoValueKind.Decimal).Value;

    public const int DefaultRegexTimeoutMilliseconds = 1000;
    public const int MaxRegexTimeoutMilliseconds = int.MaxValue - 1;

    /// <summary>The default regular expression timeout (specification, section 3.6).</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(DefaultRegexTimeoutMilliseconds);

    /// <summary>The units of memory the execution may still use, without collecting.</summary>
    public long RoomLeft => _maxUnits - Units;

    /// <summary>
    /// A regular expression (section 3.6): a pattern of .NET's syntax, its flags letters, <c>i</c>, <c>m</c>, <c>s</c>,
    /// <c>x</c> and <c>n</c>, each once, its culture the invariant one, never compiled to CLR code; WL3001 for a pattern
    /// or a flag that is not one.
    /// </summary>
#if NATIVE_CSHARP
    private static readonly object s_regexCacheGate = new();
    private static readonly Dictionary<(string Pattern, int Options, long TimeoutTicks), System.Text.RegularExpressions.Regex> s_regexCache = new();
    private const int MaxCachedRegexes = 256;
#endif

    public bool TryAllocateRegex(string pattern, string flags, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var options = System.Text.RegularExpressions.RegexOptions.CultureInvariant;
        foreach (var flag in flags)
        {
            var option = flag switch
            {
                'i' => System.Text.RegularExpressions.RegexOptions.IgnoreCase,
                'm' => System.Text.RegularExpressions.RegexOptions.Multiline,
                's' => System.Text.RegularExpressions.RegexOptions.Singleline,
                'x' => System.Text.RegularExpressions.RegexOptions.IgnorePatternWhitespace,
                'n' => System.Text.RegularExpressions.RegexOptions.ExplicitCapture,
                _ => System.Text.RegularExpressions.RegexOptions.None
            };
            if (option == System.Text.RegularExpressions.RegexOptions.None || (options & option) != 0)
            {
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                    $"\"{flags}\" are not a regular expression's flags: i, m, s, x and n, each once.");
                return false;
            }
            options |= option;
        }
        System.Text.RegularExpressions.Regex? regex = null;
        var cached = false;
#if NATIVE_CSHARP
        var key = (pattern, (int)options, _regexTimeout.Ticks);
        lock (s_regexCacheGate)
        {
            cached = s_regexCache.TryGetValue(key, out regex);
        }
#endif
        if (!cached)
        {
            try
            {
                regex = new System.Text.RegularExpressions.Regex(pattern, options, _regexTimeout);
            }
            catch (ArgumentException exception)
            {
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                    $"/{pattern}/ is not a regular expression: {exception.Message}");
                return false;
            }
#if NATIVE_CSHARP
            lock (s_regexCacheGate)
            {
                if (s_regexCache.TryGetValue(key, out var existing))
                {
                    regex.Free();
                    regex = existing;
                    cached = true;
                }
                else if (s_regexCache.Count < MaxCachedRegexes)
                {
                    s_regexCache[key] = regex;
                    cached = true;
                }
            }
#endif
        }
        return TryAllocate(new RegexObject(regex!, pattern, flags, cached), WebLingoValueKind.Regex, pattern.Length + flags.Length, out result, out error);
    }

    /// <summary>A regular expression's engine, and the pattern and the flags it was made of.</summary>
    public (System.Text.RegularExpressions.Regex Regex, string Pattern, string Flags) GetRegex(WebLingoValue value)
    {
        var held = Get<RegexObject>(value, WebLingoValueKind.Regex);
        return (held.Regex, held.Pattern, held.Flags);
    }

    /// <summary><c>new Regex(pattern, flags)</c>: a pattern, and flags, none unless given (section 3.6).</summary>
    private bool TryMakeRegex(WebLingoValue[] values, int first, int count, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (count is < 1 or > 2)
        {
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.WrongArgumentCount, $"'Regex' takes 1 to 2 arguments, not {count}.");
            return false;
        }
        var pattern = Held(values[first]);
        var flags = count == 2 ? Held(values[first + 1]) : WebLingoValue.Null;
        if (pattern.Kind != WebLingoValueKind.String || (count == 2 && flags.Kind != WebLingoValueKind.String))
        {
            var bad = pattern.Kind != WebLingoValueKind.String ? pattern : flags;
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                $"A regular expression is made of a pattern and flags, strings, not {WebLingoValueFormatter.Describe(bad, this)}.");
            return false;
        }
        return TryAllocateRegex(GetString(pattern), count == 2 ? GetString(flags) : "", out result, out error);
    }

    private sealed class RegexObject(System.Text.RegularExpressions.Regex regex, string pattern, string flags, bool cached) : WebLingoHeapNode
    {
        public System.Text.RegularExpressions.Regex Regex { get; } = regex;
        public string Pattern { get; } = pattern;
        public string Flags { get; } = flags;
        public bool Cached { get; } = cached;
    }

    /// <summary>A <c>BytesBuilder</c>'s buffer, of which its first <see cref="Count"/> bytes are its own.</summary>
    private sealed class BytesBuilderObject : WebLingoHeapNode
    {
        public const int FirstCapacity = 64;
        public byte[] Buffer = new byte[FirstCapacity];
        public int Count;
    }

    /// <summary>A decimal, which the heap holds as an object of its own.</summary>
    private sealed class DecimalObject(decimal value) : WebLingoHeapNode
    {
        public decimal Value { get; } = value;
    }

    /// <summary>The bytes a bytes value of this heap holds, which nothing may change.</summary>
    public byte[] GetBytes(WebLingoValue value)
    {
        if (value.Kind != WebLingoValueKind.Bytes) throw new ArgumentException($"The value is not a {WebLingoValueKind.Bytes}.", nameof(value));
        return _bytes[value.Handle] ?? throw new InvalidOperationException("The object was collected while in use.");
    }

    /// <summary>A new cell, holding <paramref name="value"/> if <paramref name="hasValue"/>, else nothing yet.</summary>
    public bool TryAllocateCell(WebLingoValue value, bool hasValue, out WebLingoValue cell, out WebLingoRuntimeError? error) =>
        TryAllocate(RentCell(value, hasValue), WebLingoValueKind.Cell, 0, out cell, out error);

    /// <summary>The cell's value; false if it has none yet, which a hoisted function can meet (section 3.5).</summary>
    public bool TryReadCell(WebLingoValue cell, out WebLingoValue value)
    {
        var target = Get<Cell>(cell, WebLingoValueKind.Cell);
        value = target.Value;
        return target.HasValue;
    }

    public void WriteCell(WebLingoValue cell, WebLingoValue value)
    {
        var target = Get<Cell>(cell, WebLingoValueKind.Cell);
        target.Value = value;
        target.HasValue = true;
    }

    /// <summary>A closure of the module's function <paramref name="function"/>, sharing the given cells.</summary>
    public bool TryAllocateClosure(int function, WebLingoValue[] cells, out WebLingoValue closure, out WebLingoRuntimeError? error)
    {
        if (!TryAllocate(RentClosure(function, cells), WebLingoValueKind.Function, cells.Length, out closure, out error)) return false;
        var handle = closure.Handle;
        _closureFunc[handle] = function;
        _closureCell0[handle] = cells.Length > 0 && cells[0].Kind == WebLingoValueKind.Cell
            ? _nodes[cells[0].Handle] as Cell
            : null;
        return true;
    }

    /// <summary>A closure's function index and captured cells.</summary>
    public (int Function, WebLingoValue[] Cells) GetClosure(WebLingoValue value)
    {
        var closure = Get<Closure>(value, WebLingoValueKind.Function);
        return (closure.Function, closure.Cells);
    }

    /// <summary>A closure's function index without touching its captured cells array.</summary>
    public int GetClosureFunction(WebLingoValue value) => Get<Closure>(value, WebLingoValueKind.Function).Function;

    /// <summary>Unchecked O(1) closure function index for callers that already verified <c>Function</c> kind.</summary>
    public int GetClosureFunctionFast(WebLingoValue value) => _closureFunc[value.Handle];

    /// <summary>A closure's captured cell at <paramref name="index"/> without copying its cells array.</summary>
    public WebLingoValue GetClosureCell(WebLingoValue closure, int index) =>
        Get<Closure>(closure, WebLingoValueKind.Function).Cells[index];

    /// <summary>Reads a cell captured by <paramref name="closure"/> at <paramref name="index"/> without copying its cells array.</summary>
    public bool TryReadClosureCell(WebLingoValue closure, int index, out WebLingoValue value)
    {
        var target = Get<Closure>(closure, WebLingoValueKind.Function);
        return TryReadCell(target.Cells[index], out value);
    }

    /// <summary>Unchecked O(1) capture read bypassing <c>Closure</c>/<c>Cells[]</c> indirection for capture 0.</summary>
    public bool TryReadClosureCellFast(WebLingoValue closure, int index, out WebLingoValue value)
    {
        if (index == 0)
        {
            var c0 = _closureCell0[closure.Handle];
            if (c0 is not null)
            {
                value = c0.Value;
                return c0.HasValue;
            }
        }
        return TryReadClosureCell(closure, index, out value);
    }

    /// <summary>Writes a cell captured by <paramref name="closure"/> at <paramref name="index"/> without copying its cells array.</summary>
    public void WriteClosureCell(WebLingoValue closure, int index, WebLingoValue value)
    {
        var target = Get<Closure>(closure, WebLingoValueKind.Function);
        WriteCell(target.Cells[index], value);
    }

    /// <summary>Unchecked O(1) capture write bypassing <c>Closure</c>/<c>Cells[]</c> indirection for capture 0.</summary>
    public void WriteClosureCellFast(WebLingoValue closure, int index, WebLingoValue value)
    {
        if (index == 0)
        {
            var c0 = _closureCell0[closure.Handle];
            if (c0 is not null)
            {
                c0.Value = value;
                c0.HasValue = true;
                return;
            }
        }
        WriteClosureCell(closure, index, value);
    }

    /// <summary>A new array of the <paramref name="count"/> values from <paramref name="values"/>[<paramref name="first"/>] on.</summary>
    public bool TryAllocateArray(WebLingoValue[] values, int first, int count, out WebLingoValue array, out WebLingoRuntimeError? error)
    {
        var made = RentArray(null, count);
        if (count > 0) Array.Copy(values, first, made.Items!, 0, count);
        made.Count = count;
        return TryAllocate(made, WebLingoValueKind.Array, count, out array, out error);
    }

    /// <summary>An array's elements, which its owner may read and replace, but grows only by <see cref="TryAddToArray"/>.</summary>
    public List<WebLingoValue> GetArray(WebLingoValue value) => Get<ArrayObject>(value, WebLingoValueKind.Array).MaterializeList();

    /// <summary>Adds a value at the end of an array: one more unit, within the budget (WL3003).</summary>
    public bool TryAddToArray(WebLingoValue array, WebLingoValue value, out WebLingoRuntimeError? error)
    {
        var arr = Get<ArrayObject>(array, WebLingoValueKind.Array);
        if (!TryReserve(1, value, WebLingoValue.Null, out error)) return false;
        if (arr.List is null) arr.AddDirect(value);
        else arr.List.Add(value);
        Units++;
        return true;
    }

    /// <summary>Removes an array's last element, which must exist, and gives it.</summary>
    /// <summary>Puts a value into an array at an index, from 0 to its length: one more unit, within the budget (WL3003).</summary>
    public bool TryInsertIntoArray(WebLingoValue array, int index, WebLingoValue value, out WebLingoRuntimeError? error)
    {
        var elements = GetArray(array);
        if (!TryReserve(1, value, WebLingoValue.Null, out error)) return false;
        elements.Insert(index, value);
        Units++;
        return true;
    }

    /// <summary>Removes an array's element at an index within it, and gives it.</summary>
    public WebLingoValue RemoveFromArray(WebLingoValue array, int index)
    {
        var elements = GetArray(array);
        var removed = elements[index];
        elements.RemoveAt(index);
        Units--;
        return removed;
    }

    public WebLingoValue RemoveLastOfArray(WebLingoValue array)
    {
        var arr = Get<ArrayObject>(array, WebLingoValueKind.Array);
        if (arr.List is null)
        {
            var lastDirect = arr.Items![--arr.Count];
            arr.Items[arr.Count] = default;
            Units--;
            return lastDirect;
        }
        var last = arr.List[^1];
        arr.List.RemoveAt(arr.List.Count - 1);
        Units--;
        return last;
    }

    /// <summary>
    /// A new map of the <paramref name="count"/> key-value pairs from <paramref name="values"/>[<paramref name="first"/>]
    /// on, a later key replacing an earlier equal one; a value that cannot be a key is WL3001 (section 3.6).
    /// </summary>
    public bool TryAllocateMap(WebLingoValue[] values, int first, int count, out WebLingoValue map, out WebLingoRuntimeError? error)
    {
        var entries = RentMap(null);
        for (var i = 0; i < count; i++)
        {
            var keyVal = values[first + 2 * i];
            var val = values[first + 2 * i + 1];
            if (keyVal.Kind == WebLingoValueKind.String)
            {
                entries.SetString(GetString(keyVal), keyVal, val);
                continue;
            }
            if (!TryKey(keyVal, out var key, out error))
            {
                RecycleMap(entries);
                map = WebLingoValue.Null;
                return false;
            }
            entries.Set(key, keyVal, val);
        }
        return TryAllocate(entries, WebLingoValueKind.Map, entries.Count, out map, out error);
    }

    /// <summary>
    /// Makes a class, named, or unnamed for an empty name, and extending <paramref name="baseClass"/>, or no class, for
    /// <c>Object</c> itself, with no members and no constructor of its own: the one way a class is made, by
    /// <c>new Class(name, base)</c>, by a metaclass's <c>new</c>, and by a class's declaration, which then gives it its
    /// members by the methods a program gives them by while it runs (section 3.7). A base that is not a class, or is
    /// sealed, is WL3001.
    /// </summary>
    public bool TryMakeClass(string name, WebLingoValue baseClass, out WebLingoValue value, out WebLingoRuntimeError? error)
    {
        value = WebLingoValue.Null;
        error = null;
        if (baseClass.Kind != WebLingoValueKind.Null && !TryCheckBase(WebLingoValue.Null, baseClass, out error)) return false;
        var made = new ClassObject(name, WebLingoValue.Null, new Dictionary<string, WebLingoValue>(StringComparer.Ordinal))
        {
            DefaultConstructor = true,
            Version = -1
        };
        if (!TryAllocate(made, WebLingoValueKind.Class, Size(made), out value, out error)) return false;
        if (baseClass.Kind != WebLingoValueKind.Null) SetBase(made, baseClass);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="baseClass"/> may be the base of <paramref name="classValue"/>, <c>null</c> for a class not
    /// made yet: a class, not sealed, and neither the class itself nor one extending it; WL3001 otherwise (section 3.7).
    /// </summary>
    private bool TryCheckBase(WebLingoValue classValue, WebLingoValue baseClass, out WebLingoRuntimeError? error)
    {
        if (!TryCheckClass(baseClass, out error)) return false;
        var baseObject = Get<ClassObject>(baseClass, WebLingoValueKind.Class);
        if (baseObject.Sealed)
        {
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, $"The class {baseObject.Name} cannot be extended.");
            return false;
        }
        if (classValue.Kind != WebLingoValueKind.Class) return true;
        for (var current = baseClass; current.Kind == WebLingoValueKind.Class; current = Get<ClassObject>(current, WebLingoValueKind.Class).Base)
        {
            if (current != classValue) continue;
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, "A class cannot extend itself.");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Gives a class its base, which it extends from then on, its instances made as the base's are, collections or
    /// holding a value, and its methods gathered anew (section 3.7); <see cref="TryCheckBase"/> has allowed it.
    /// </summary>
    private void SetBase(ClassObject target, WebLingoValue baseClass)
    {
        var baseObject = Get<ClassObject>(baseClass, WebLingoValueKind.Class);
        target.Base = baseClass;
        target.Makes = baseObject.Makes;
        target.Holds = baseObject.Holds;
        target.Layout = LayoutOver(target, target.DeclaredLayout); // Its instances made from now on; those made before keep theirs.
        if (target.Definition is not null)
        {
            target.Changed = true; // A base given anew: its methods are no longer its definition's alone.
            target.LayoutDefinition = ReferenceEquals(target.Layout, target.DeclaredLayout) ? target.Definition : null;
            target.LayoutDefinitionId = ReferenceEquals(target.Layout, target.DeclaredLayout) ? target.DefinitionId : 0;
        }
        target.LayoutInfo = MakeLayoutDescriptor(target.Layout, target.LayoutDefinition, target.LayoutDefinitionId);
        target.PlaceSafe = false;
        baseObject.HasSubclasses = true;
        Regather(target);
    }

    /// <summary>A class's static member, its own, or its base's if it has none of that name (section 3.7).</summary>
    public bool TryGetStatic(WebLingoValue classValue, string name, out WebLingoValue value) => TryGetStatic(classValue, name, out value, out _);

    /// <summary>
    /// A class's static member, as the other overload finds it, and whether it is a method taking the class it is called
    /// on, which its reader binds to that class (section 3.7, "No sealed classes").
    /// </summary>
    public bool TryGetStatic(WebLingoValue classValue, string name, out WebLingoValue value, out bool takesClass)
    {
        takesClass = false;
        for (var current = classValue; current.Kind == WebLingoValueKind.Class;)
        {
            var target = Get<ClassObject>(current, WebLingoValueKind.Class);
            if (target.StaticFields.TryGetValue(name, out value)) return true;
            if (target.StaticMethods.TryGetValue(name, out value))
            {
                takesClass = target.ClassMethods?.Contains(name) == true;
                return true;
            }
            current = target.Base;
        }
        value = WebLingoValue.Null;
        return false;
    }

    /// <summary>
    /// Assigns a static field, the class's own or its base's, as <see cref="TryGetStatic"/> finds it, or replaces a static
    /// method there with the value, as a static field (section 3.7); false if there is none of that name, or if it is a
    /// constant (<paramref name="isConstant"/>).
    /// </summary>
    public bool TrySetStatic(WebLingoValue classValue, string name, WebLingoValue value, out bool isConstant)
    {
        isConstant = false;
        for (var current = classValue; current.Kind == WebLingoValueKind.Class;)
        {
            var target = Get<ClassObject>(current, WebLingoValueKind.Class);
            if (target.StaticFields.ContainsKey(name))
            {
                isConstant = target.Constants?.Contains(name) == true;
                if (isConstant) return false;
                target.StaticFields[name] = value;
                return true;
            }
            if (target.StaticMethods.Remove(name))
            {
                target.StaticFields[name] = value;
                ShadowsStatic(name);
                return true;
            }
            current = target.Base;
        }
        return false;
    }

    /// <summary>
    /// <c>Point.setConstant(name, value)</c>: a static member that cannot be assigned, the class's own, given the first
    /// time, replaced after, in place of a static field or method of its name (section 3.7).
    /// </summary>
    public bool TrySetConstant(WebLingoValue classValue, string name, WebLingoValue value, out WebLingoRuntimeError? error)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        var before = Size(target);
        target.StaticMethods.Remove(name);
        target.StaticFields[name] = value;
        ShadowsStatic(name);
        (target.Constants ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
        var grown = Size(target) - before;
        if (!TryReserve(grown, out error)) return false;
        Units += grown;
        return true;
    }

    /// <summary>
    /// <c>Point.setProperty(name, getter, setter)</c>, or with <paramref name="isStatic"/> <c>setStaticProperty</c>: a
    /// property's getter and setter, given the first time, replaced after, <c>null</c> for none (section 3.7).
    /// </summary>
    public bool TrySetProperty(WebLingoValue classValue, string name, WebLingoValue getter, WebLingoValue setter, bool isStatic,
        out WebLingoRuntimeError? error) =>
        TrySetAccessor(classValue, "get:" + name, getter, isStatic, out error)
        && TrySetAccessor(classValue, "set:" + name, setter, isStatic, out error);

    /// <summary>
    /// A property's getter or setter, a method, or a static method, named <c>get:name</c> or <c>set:name</c>, as a declared
    /// property's is, given or, for <c>null</c>, removed as any method is (section 3.7).
    /// </summary>
    private bool TrySetAccessor(WebLingoValue classValue, string name, WebLingoValue accessor, bool isStatic, out WebLingoRuntimeError? error)
    {
        if (accessor.Kind != WebLingoValueKind.Null)
        {
            return isStatic ? TrySetStaticMethod(classValue, name, accessor, out error) : TrySetMethod(classValue, name, accessor, out error);
        }
        error = null;
        if (!isStatic) RemoveMethod(classValue, name);
        else if (Get<ClassObject>(classValue, WebLingoValueKind.Class).StaticMethods.Remove(name)) Units--;
        return true;
    }

    /// <summary>
    /// A class's disposal: the dispose methods that disposing an instance runs on it, in order, its own first, then its
    /// bases', each once (section 3.7); none if neither it nor a base declares one.
    /// </summary>
    public WebLingoValue[] DisposeChain(WebLingoValue classValue) => Current(Get<ClassObject>(classValue, WebLingoValueKind.Class)).DisposeChain;

    /// <summary>Marks an instance disposed, giving whether it was not already (section 3.7).</summary>
    public bool TryMarkDisposed(WebLingoValue instance)
    {
        var target = Get<InstanceObject>(instance, WebLingoValueKind.Instance);
        if (target.Disposed) return false;
        target.Disposed = true;
        return true;
    }

    /// <summary>The class a class extends, or <c>null</c>.</summary>
    public WebLingoValue ClassBase(WebLingoValue value) => Get<ClassObject>(value, WebLingoValueKind.Class).Base;

    public string ClassName(WebLingoValue value) => Get<ClassObject>(value, WebLingoValueKind.Class).Name is { Length: > 0 } name ? name : "class";

    /// <summary>A class's constructor's closure, or <c>null</c> if it has none.</summary>
    public WebLingoValue ClassConstructor(WebLingoValue value) => Get<ClassObject>(value, WebLingoValueKind.Class).Constructor;

    /// <summary>
    /// A property's getter, or its <paramref name="setter"/>, of a class's instances, its own or a base's (section 3.7);
    /// false at once for a class that has none.
    /// </summary>
    public bool TryGetAccessor(WebLingoValue classValue, bool setter, string name, out WebLingoValue closure)
    {
        var target = Current(Get<ClassObject>(classValue, WebLingoValueKind.Class));
        closure = WebLingoValue.Null;
        return (setter ? target.Setters : target.Getters) is { } accessors && accessors.TryGetValue(name, out closure);
    }

    /// <summary>What assigning <c>x.name</c> meets on the class of <c>x</c> (section 3.7).</summary>
    public enum Assignee : byte
    {
        /// <summary>None of its members: a field.</summary>
        Field,
        /// <summary>A method, which cannot be assigned.</summary>
        Method,
        /// <summary>A property's setter, which the assignment calls.</summary>
        Setter,
        /// <summary>A property with only a getter, which cannot be assigned.</summary>
        ReadOnly
    }

    /// <summary>
    /// What assigning <c>x.name</c> meets on a class's value, its own members or a base's (section 3.7), with the
    /// class looked up once: a method, a property's <paramref name="setter"/>, a property without one, or a field.
    /// </summary>
    public Assignee FindAssignee(WebLingoValue classValue, string name, out WebLingoValue setter)
    {
        var target = Current(Get<ClassObject>(classValue, WebLingoValueKind.Class));
        setter = WebLingoValue.Null;
        if (FindMethod(target, name, out _)) return Assignee.Method;
        if (target.Setters is { } setters && setters.TryGetValue(name, out setter)) return Assignee.Setter;
        return target.Getters is { } getters && getters.ContainsKey(name) ? Assignee.ReadOnly : Assignee.Field;
    }

    /// <summary>
    /// Marks the built-in class <c>Task</c>, whose <c>new</c> makes a task its program completes by hand (section 3.8,
    /// "Tasks completed by hand").
    /// </summary>
    public void MarkTaskClass(WebLingoValue classValue)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        target.IsValueClass = true;
        target.Makes = WebLingoValueKind.Task;
    }

    /// <summary>
    /// Marks the built-in class <c>Module</c>, whose <c>new</c> makes a module, empty, defined in code rather than in a
    /// file, named as it is given (<see cref="TryNewModule"/>), and a class extending which makes modules of its own,
    /// each also an instance of it, its fields and its class's methods its members (section 3.7, "No sealed classes").
    /// </summary>
    public void MarkModuleClass(WebLingoValue classValue)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        target.IsValueClass = true;
        target.Makes = WebLingoValueKind.Module;
    }

    /// <summary><c>new Module(name)</c>: a module, empty, of that name, a string (WL3001 otherwise).</summary>
    private bool TryNewModule(string className, WebLingoValue[] values, int first, int count, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (count != 1)
        {
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.WrongArgumentCount, $"'{className}' takes 1 argument, not {count}.");
            return false;
        }
        if (values[first].Kind != WebLingoValueKind.String)
        {
            error = ModuleNameArgument(className).Wrong(values[first], this);
            return false;
        }
        return TryAllocateModule(GetString(values[first]), [], values, first, 0, out result, out error);
    }

    private static WebLingoArgument ModuleNameArgument(string className) => new(className, 0, 1, "the name", "a module's name, a string");

    /// <summary>
    /// Marks the built-in class <c>Class</c>, whose <c>new</c> makes a class (<see cref="TryNewClass"/>), not an
    /// instance; no class may extend it yet (section 3.7).
    /// </summary>
    public void MarkClassClass(WebLingoValue classValue)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        target.IsValueClass = true;
        target.MakesClasses = true;
        target.Makes = WebLingoValueKind.Class; // A class extending it, a metaclass, makes classes (section 3.7).
    }

    /// <summary>
    /// A new instance of a metaclass, a class extending <c>Class</c>: a class, unnamed and extending <c>Object</c> until
    /// its constructor's <c>super(name, base)</c> runs (<see cref="TryShapeClass"/>), whose class is the metaclass
    /// (section 3.7).
    /// </summary>
    private bool TryAllocateMetaclassInstance(WebLingoValue metaclass, out WebLingoValue made, out WebLingoRuntimeError? error)
    {
        if (!TryMakeClass("", ObjectClass, out made, out error)) return false;
        Get<ClassObject>(made, WebLingoValueKind.Class).Metaclass = metaclass;
        return true;
    }

    /// <summary>
    /// <c>Class</c>'s constructor's <c>hold(this, [name, base])</c>: the class a metaclass made named, a string, or
    /// unnamed for <c>null</c>, and extending the base given, a class, or <c>Object</c> for <c>null</c> (WL3001 otherwise,
    /// and for a base that is the class itself, or extends it).
    /// </summary>
    private bool TryShapeClass(WebLingoValue classValue, WebLingoValue shape, out WebLingoRuntimeError? error)
    {
        var parts = GetArray(shape);
        var (name, baseClass) = (parts[0], parts[1]);
        error = null;
        if (name.Kind is not (WebLingoValueKind.Null or WebLingoValueKind.String))
        {
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                $"A class's name is a string, not {WebLingoValueFormatter.Describe(name, this)}.");
            return false;
        }
        if (baseClass.Kind == WebLingoValueKind.Null) baseClass = ObjectClass;
        if (!TryCheckBase(classValue, baseClass, out error)) return false;
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        target.Name = name.Kind == WebLingoValueKind.String ? GetString(name) : "";
        SetBase(target, baseClass);
        return true;
    }

    /// <summary>
    /// <c>new Class(name, base)</c>: a class made while the program runs, named by a string, or unnamed for none, and
    /// extending <c>Object</c>, or the class given (section 3.7). It has no methods, nor a constructor of its own, until
    /// <see cref="TrySetMethod"/> gives it some.
    /// </summary>
    private bool TryNewClass(WebLingoValue[] values, int first, int count, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        // Its arguments are read before its result is written, which may go where they are.
        var name = count > 0 ? values[first] : WebLingoValue.Null;
        var baseClass = count > 1 ? values[first + 1] : WebLingoValue.Null;
        result = WebLingoValue.Null;
        if (count > 2)
        {
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.WrongArgumentCount, $"'Class' takes 0 to 2 arguments, not {count}.");
            return false;
        }
        if (name.Kind is not (WebLingoValueKind.Null or WebLingoValueKind.String))
        {
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                $"A class's name is a string, not {WebLingoValueFormatter.Describe(name, this)}.");
            return false;
        }
        var text = name.Kind == WebLingoValueKind.String ? GetString(name) : "";
        if (baseClass.Kind == WebLingoValueKind.Null) baseClass = ObjectClass;
        return TryMakeClass(text, baseClass, out result, out error);
    }

    /// <summary>
    /// <c>Point.setMethod(name, f)</c>: a class's method, which its instances, and its subclasses', made before or after,
    /// then have, replacing one of that name; <c>constructor</c> its constructor, and <c>destructor</c> its
    /// <c>dispose</c> (section 3.7). A class's declaration gives it its methods by it, a property's getter and setter
    /// among them, and so do an <c>extend</c> and <c>setProperty</c>.
    /// </summary>
    public bool TrySetMethod(WebLingoValue classValue, string name, WebLingoValue method, out WebLingoRuntimeError? error)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        if (name == "constructor")
        {
            GiveConstructor(classValue, method, false);
            error = null;
            return true;
        }
        var before = Size(target);
        if (!target.Making) Shadows(name);
        if (target.Making) target.Declared.Add(method);
        else if (target.Definition is not null) target.Changed = true;
        target.OwnMethods[name == "destructor" ? "dispose" : name] = method;
        // Object's own, given as Object is made, before it is the heap's, writes an instance as its fields.
        if (name == "toString" && ObjectClass.Kind == WebLingoValueKind.Class) ToStringGiven = true;
        MethodsChanged(target, classValue);
        return TryGrow(target, before, out error);
    }

    /// <summary>
    /// Gives a class its constructor, <c>setMethod("constructor", f)</c>'s and a declared one alike; with
    /// <paramref name="isDefault"/>, the one a declared class that declares none gets, which only runs its base's, or,
    /// <c>null</c>, none, as <c>removeMethod("constructor")</c> leaves it, <c>new</c> passing over either for a base's
    /// (section 3.7).
    /// </summary>
    public void GiveConstructor(WebLingoValue classValue, WebLingoValue constructor, bool isDefault)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        target.Constructor = constructor;
        target.DefaultConstructor = isDefault;
    }

    /// <summary><c>Point.__className = name</c>: a class named, or renamed, or unnamed by an empty name (section 3.7).</summary>
    public void RenameClass(WebLingoValue classValue, string name) => Get<ClassObject>(classValue, WebLingoValueKind.Class).Name = name;

    /// <summary>
    /// <c>Point.removeMethod(name)</c>: a class's own method removed, declared or given while the program runs, its base's
    /// of that name then reaching its instances; <c>constructor</c> its constructor, the class then acting as one that
    /// declares none, and <c>destructor</c> its <c>dispose</c>. Whether it had one (section 3.7).
    /// </summary>
    public bool RemoveMethod(WebLingoValue classValue, string name)
    {
        var target = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        if (name == "constructor")
        {
            if (target.DefaultConstructor) return false;
            GiveConstructor(classValue, WebLingoValue.Null, true);
            return true;
        }
        if (!target.OwnMethods.Remove(name == "destructor" ? "dispose" : name)) return false;
        if (target.Definition is not null) target.Changed = true;
        MethodsChanged(target, classValue);
        Units--;
        return true;
    }

    /// <summary>Whether a class has a name; one <c>new Class()</c> made has none (section 3.7).</summary>
    public bool IsNamed(WebLingoValue classValue) => Get<ClassObject>(classValue, WebLingoValueKind.Class).Name.Length > 0;

    /// <summary>A method's closure, by its name, from a class.</summary>
    public bool TryGetMethod(WebLingoValue value, string name, out WebLingoValue closure) =>
        FindMethod(Current(Get<ClassObject>(value, WebLingoValueKind.Class)), name, out closure);

    /// <summary>How many members the runtime knows by number (<see cref="WebLingoMember"/>).</summary>
    private static readonly int KnownMemberCount = Enum.GetValues<WebLingoMember>().Length;

    /// <summary>
    /// A class's method, its own or a base's: one whose name the runtime knows by number found by that number, without its
    /// name, as a kind of value's own members are; any other by its name (section 3.9).
    /// </summary>
    public bool TryGetMethod(WebLingoValue value, WebLingoMember member, string name, out WebLingoValue closure)
    {
        var target = Current(Get<ClassObject>(value, WebLingoValueKind.Class));
        if (member == WebLingoMember.Unknown) return FindMethod(target, name, out closure);
        closure = target.KnownMethods is { } known ? known[(int)member] : WebLingoValue.Null;
        return closure.Kind != WebLingoValueKind.Null;
    }

    /// <summary>A class's property's getter, one whose name the runtime knows by number found by that number (section 3.9).</summary>
    public bool TryGetGetter(WebLingoValue value, WebLingoMember member, string name, out WebLingoValue closure)
    {
        var target = Current(Get<ClassObject>(value, WebLingoValueKind.Class));
        if (member != WebLingoMember.Unknown)
        {
            closure = target.KnownGetters is { } known ? known[(int)member] : WebLingoValue.Null;
            return closure.Kind != WebLingoValueKind.Null;
        }
        closure = WebLingoValue.Null;
        return target.Getters is { } getters && getters.TryGetValue(name, out closure);
    }

    /// <summary>A class's indexer's getter, or its setter, a native class's (section 3.9); false for a class without one.</summary>
    public bool TryGetIndexer(WebLingoValue value, bool setter, out WebLingoValue closure)
    {
        var target = Current(Get<ClassObject>(value, WebLingoValueKind.Class));
        closure = setter ? target.IndexSetter : target.IndexGetter;
        return closure.Kind != WebLingoValueKind.Null;
    }

    /// <summary>A new instance of a class, without fields yet.</summary>
    /// <summary>
    /// Single-lookup <c>new Class(...)</c> fast path: checks plain-value classes, allocates the instance, and resolves
    /// the constructor in one class lookup instead of three.
    /// </summary>
    public bool TryAllocateClassInstance(WebLingoValue classValue, int argCount, out WebLingoValue instance,
        out WebLingoValue constructor, out bool isPlainValue, out WebLingoRuntimeError? error)
    {
        var classObject = (ClassObject)_nodes[classValue.Handle]!;
        if (classObject.IsValueClass && !(classObject.Holds == WebLingoValueKind.Function && argCount == 0))
        {
            instance = WebLingoValue.Null;
            constructor = WebLingoValue.Null;
            isPlainValue = true;
            error = null;
            return true;
        }
        isPlainValue = false;
        if (!classObject.Sealed && classObject.Makes == WebLingoValueKind.Instance)
        {
            constructor = classObject.DefaultConstructor ? ConstructorFor(classValue) : classObject.Constructor;
            var inst = RentInstance(classValue, classObject, classObject.LayoutInfo, holds: classObject.Holds != WebLingoValueKind.Null);
            if (Units + ObjectOverhead <= _nextCollectionAt && Units + ObjectOverhead <= _maxUnits)
            {
                var handle = AllocateSlot(WebLingoValueKind.Instance);
                _nodes[handle] = inst;
                Units += ObjectOverhead;
                instance = WebLingoValue.FromHandle(WebLingoValueKind.Instance, handle);
                error = null;
                return true;
            }
            return TryAllocate(inst, WebLingoValueKind.Instance, 0, out instance, out error);
        }
        constructor = WebLingoValue.Null;
        if (!TryAllocateInstance(classValue, out instance, out error)) return false;
        constructor = ConstructorFor(classValue);
        return true;
    }

    public bool TryAllocateInstance(WebLingoValue classValue, out WebLingoValue instance, out WebLingoRuntimeError? error)
    {
        var classObject = Get<ClassObject>(classValue, WebLingoValueKind.Class);
        if (classObject.Sealed)
        {
            instance = WebLingoValue.Null;
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, $"'new' cannot make a value of the class {classObject.Name}.");
            return false;
        }
        // A class extending Array, Map, Set, Module or Task makes a value of that kind, with an instance's fields; Array,
        // Map and Set themselves, a plain one; any other class, an instance alone, made once.
        var own = classObject.IsCollectionClass || classObject.Makes is not (WebLingoValueKind.Array or WebLingoValueKind.Map
            or WebLingoValueKind.Set or WebLingoValueKind.Module or WebLingoValueKind.Task)
            ? null : RentInstance(classValue, classObject, classObject.LayoutInfo, holds: false);
        return classObject.Makes switch
        {
            WebLingoValueKind.Array =>
                TryAllocate(RentArray(own, 0), WebLingoValueKind.Array, 0, out instance, out error, own is not null),
            WebLingoValueKind.Map or WebLingoValueKind.Set =>
                TryAllocate(RentMap(own), classObject.Makes, 0, out instance, out error, own is not null),
            WebLingoValueKind.Class => TryAllocateMetaclassInstance(classValue, out instance, out error),
            WebLingoValueKind.Module =>
                TryAllocate(new ModuleObject("") { Instance = own }, WebLingoValueKind.Module, 0, out instance, out error, own is not null),
            WebLingoValueKind.Task =>
                TryAllocate(new WebLingoTask { ByHand = true, Instance = own }, WebLingoValueKind.Task, 2, out instance, out error, own is not null),
            _ => TryAllocate(RentInstance(classValue, classObject, classObject.LayoutInfo, holds: classObject.Holds != WebLingoValueKind.Null),
                WebLingoValueKind.Instance, 0, out instance, out error)
        };
    }

    public WebLingoValue ClassOf(WebLingoValue instance) => Get<InstanceObject>(instance, WebLingoValueKind.Instance).Class;

    /// <summary>
    /// The instances native classes' constructors have marked as their own, by handle (section 3.9): each its class, and its
    /// host object, if any, kept apart from the instance, so that no other instance is any larger. The collector removes an
    /// instance it frees, so that its handle, used again, is not taken for it.
    /// </summary>
    private Dictionary<int, NativeState>? _natives;

    private sealed class NativeState(object nativeClass)
    {
        public object Class { get; } = nativeClass;
        public object? HostObject { get; set; }
        /// <summary>Whether its host object was released, the instance then disposed for its native class's methods.</summary>
        public bool Released { get; set; }
    }

    /// <summary>The native class that marked an instance as its own, or null, for an instance it did not or any other value (section 3.9).</summary>
    internal object? NativeClassOf(WebLingoValue value) =>
        value.Kind == WebLingoValueKind.Instance && _natives is not null && _natives.TryGetValue(value.Handle, out var native) ? native.Class : null;

    /// <summary>Marks an instance as a native class's own: false for any other value, or one another native class marked.</summary>
    internal bool TryMarkNative(WebLingoValue value, object nativeClass)
    {
        if (value.Kind != WebLingoValueKind.Instance || _nodes[value.Handle] is not InstanceObject) return false;
        _natives ??= [];
        if (_natives.TryGetValue(value.Handle, out var native)) return ReferenceEquals(native.Class, nativeClass);
        _natives.Add(value.Handle, new NativeState(nativeClass));
        return true;
    }

    /// <summary>A marked instance's state; its native class has checked that it is one.</summary>
    private NativeState Native(WebLingoValue value) => _natives![value.Handle];

    internal void SetHostObject(WebLingoValue value, object hostObject)
    {
        var native = Native(value);
        native.HostObject = hostObject;
        native.Released = false;
    }

    internal object? HostObjectOf(WebLingoValue value, out bool released)
    {
        var native = Native(value);
        released = native.Released;
        return native.HostObject;
    }

    /// <summary>An instance's host object, taken out of it, the instance then released; null when it held none.</summary>
    internal object? ReleaseHostObject(WebLingoValue value)
    {
        var native = Native(value);
        var hostObject = native.HostObject;
        native.HostObject = null;
        native.Released = true;
        return hostObject;
    }

    /// <summary>
    /// Disposes the host objects that instances still hold, as the collector disposes those of the instances it frees,
    /// when the execution ends (section 3.9).
    /// </summary>
    public void ReleaseHostObjects()
    {
        if (_natives is null) return;
        foreach (var native in _natives.Values) DisposeHostObject(native);
    }

    private bool _released;

    /// <summary>
    /// Releases all remaining host objects, frees every live VM heap object, and frees this heap's own internal
    /// collections once an execution has ended.
    /// </summary>
    public void ReleaseAll()
    {
        if (_released) return;
        _released = true;
        if (_natives is not null)
        {
            var nativeList = new List<NativeState>(_natives.Count);
            foreach (var native in _natives.Values)
            {
                DisposeHostObject(native);
                nativeList.Add(native);
            }
            _natives.Free();
            _natives = null;
            for (var i = 0; i < nativeList.Count; i++) nativeList[i].Free();
            nativeList.Free();
        }
        for (var handle = 0; handle < _objectCount; handle++)
        {
            if (_slotKinds[handle] != 0) SweepSlot(handle, releaseOnly: true);
        }
        Array.Clear(_closureCell0, 0, _objectCount);
        for (var i = 0; i < _instancePoolCount; i++)
        {
            var inst = _instancePool[i]!;
            _instancePool[i] = null;
            FreeInstanceObject(inst);
        }
        _instancePoolCount = 0;
        for (var i = 0; i < _mapPoolCount; i++)
        {
            var map = _mapPool[i]!;
            _mapPool[i] = null;
            map.FreeInternal();
            map.Free();
        }
        _mapPoolCount = 0;
        for (var i = 0; i < _arrayPoolCount; i++)
        {
            var arr = _arrayPool[i]!;
            _arrayPool[i] = null;
            arr.FreeInternal();
            arr.Free();
        }
        _arrayPoolCount = 0;
        for (var i = 0; i < _cellPoolCount; i++)
        {
            var cell = _cellPool[i]!;
            _cellPool[i] = null;
            cell.Free();
        }
        _cellPoolCount = 0;
        for (var i = 0; i < _closurePoolCount; i++)
        {
            var closure = _closurePool[i]!;
            _closurePool[i] = null;
            closure.Free();
        }
        _closurePoolCount = 0;
        for (var i = 0; i < _boundPoolCount; i++)
        {
            var bound = _boundPool[i]!;
            _boundPool[i] = null;
            bound.Free();
        }
        _boundPoolCount = 0;
        for (var i = 0; i < _layoutDescriptors.Count; i++) _layoutDescriptors[i].Free();
        _layoutDescriptors.Free();
        _frameArrays.Free();
        _scheduledRoots.Free();
        _roots.Free();
        _listRoots.Free();
        _lastingRoots.Free();
        if (_nativeClassValues is not null)
        {
            _nativeClassValues.Free();
            _nativeClassValues = null;
        }
        _placed.Free();
        _nameIds.Free();
        if (_starts is not null)
        {
            _starts.Free();
            _starts = null;
        }
    }

    /// <summary>
    /// A host object no longer reachable, disposed if it is <see cref="IDisposable"/>: a fallback, not a timely release
    /// (section 3.4), whose failure the program does not see.
    /// </summary>
    private static void DisposeHostObject(NativeState native)
    {
        if (native.HostObject is not { } hostObject) return;
        native.HostObject = null;
        native.Released = true;
        try
        {
            (hostObject as IDisposable)?.Dispose();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Nothing awaits it, and the program has let it go.
        }
    }

    public bool TryGetField(WebLingoValue instance, string name, out WebLingoValue value) => Fields(instance).TryGet(name, out value);

    /// <summary>
    /// Assigns a field, which exists from then on: a new one is one more unit, within the budget (WL3003). Given its
    /// class, <c>p.count = 5</c> assigns a static field of the class, its own or a base's, when the instance has no field
    /// of that name (section 3.7); a static constant is WL3001.
    /// </summary>
    public bool TrySetField(WebLingoValue instance, string name, WebLingoValue value, out WebLingoRuntimeError? error,
        WebLingoValue classValue = default)
    {
        var fields = Fields(instance);
        error = null;
        if (fields.TryGet(name, out _))
        {
            fields.Set(name, value);
            return true;
        }
        return TryAddField(fields, name, value, classValue, out error);
    }

    /// <summary>A field the instance does not have: its class's static field of that name assigned, or a new field made.</summary>
    private bool TryAddField(InstanceObject fields, string name, WebLingoValue value, WebLingoValue classValue, out WebLingoRuntimeError? error)
    {
        error = null;
        for (var current = classValue; current.Kind == WebLingoValueKind.Class;)
        {
            var target = Get<ClassObject>(current, WebLingoValueKind.Class);
            if (target.StaticFields.Count > 0 && target.StaticFields.ContainsKey(name))
            {
                if (target.Constants?.Contains(name) == true)
                {
                    error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                        $"'{name}' is a constant of the class {target.Name}, and cannot be assigned.");
                    return false;
                }
                target.StaticFields[name] = value;
                return true;
            }
            current = target.Base;
        }
        if (!TryReserve(1, value, WebLingoValue.Null, out error)) return false;
        fields.Set(name, value);
        Units++;
        return true;
    }

    public int FieldCount(WebLingoValue instance) => Fields(instance).Count;

    /// <summary>An instance's field at a position from 0 to its count − 1, in no defined order.</summary>
    public (string Name, WebLingoValue Value) FieldAt(WebLingoValue instance, int position) => Fields(instance).At(position);

    /// <summary>
    /// A method bound to an instance: a function that runs the method on it (section 3.7); with
    /// <paramref name="disposes"/>, the instance's <c>dispose</c>, whose call disposes it as <c>x.dispose()</c> does.
    /// </summary>
    public bool TryAllocateBoundMethod(WebLingoValue instance, WebLingoValue closure, out WebLingoValue bound, out WebLingoRuntimeError? error,
        bool disposes = false) =>
        TryAllocate(RentBoundMethod(instance, closure, disposes), WebLingoValueKind.BoundMethod, 2, out bound, out error);

    /// <summary>Whether a bound method is an instance's <c>dispose</c>, whose call disposes it (section 3.7).</summary>
    public bool IsDisposal(WebLingoValue bound) => Get<BoundMethodObject>(bound, WebLingoValueKind.BoundMethod).Disposes;

    public (WebLingoValue Instance, WebLingoValue Closure) GetBoundMethod(WebLingoValue bound)
    {
        var target = Get<BoundMethodObject>(bound, WebLingoValueKind.BoundMethod);
        return (target.Instance, target.Closure);
    }

    /// <summary>A new set of the <paramref name="count"/> values from <paramref name="values"/>[<paramref name="first"/>] on.</summary>
    public bool TryAllocateSet(WebLingoValue[] values, int first, int count, out WebLingoValue set, out WebLingoRuntimeError? error)
    {
        var entries = RentMap(null);
        for (var i = 0; i < count; i++)
        {
            var val = values[first + i];
            if (val.Kind == WebLingoValueKind.String)
            {
                entries.SetString(GetString(val), val, WebLingoValue.Null);
                continue;
            }
            if (!TryKey(val, out var key, out error, inSet: true))
            {
                RecycleMap(entries);
                set = WebLingoValue.Null;
                return false;
            }
            entries.Set(key, val, WebLingoValue.Null);
        }
        return TryAllocate(entries, WebLingoValueKind.Set, entries.Count, out set, out error);
    }

    /// <summary>Adds a value to a set, giving whether it was new: a new one is one more unit, within the budget.</summary>
    public bool TryAddToSet(WebLingoValue set, WebLingoValue value, out bool added, out WebLingoRuntimeError? error)
    {
        added = false;
        var entries = Get<MapObject>(set, WebLingoValueKind.Set);
        if (value.Kind == WebLingoValueKind.String)
        {
            var text = GetString(value);
            if (entries.TryGetString(text, out _)) { error = null; return true; }
            if (!TryReserve(1, value, WebLingoValue.Null, out error)) return false;
            entries.AddNewString(text, value, WebLingoValue.Null);
            Units++;
            added = true;
            return true;
        }
        if (!TryKey(value, out var key, out error, inSet: true)) return false;
        if (entries.TryGet(key, out _)) return true;
        if (!TryReserve(1, value, WebLingoValue.Null, out error)) return false;
        entries.Set(key, value, WebLingoValue.Null);
        Units++;
        added = true;
        return true;
    }

    /// <summary>Whether a set holds a value; WL3001 if the value cannot be in a set.</summary>
    public bool TryFindInSet(WebLingoValue set, WebLingoValue value, out bool found, out WebLingoRuntimeError? error)
    {
        if (value.Kind == WebLingoValueKind.String)
        {
            found = Get<MapObject>(set, WebLingoValueKind.Set).TryGetString(GetString(value), out _);
            error = null;
            return true;
        }
        found = false;
        if (!TryKey(value, out var key, out error, inSet: true)) return false;
        found = Get<MapObject>(set, WebLingoValueKind.Set).TryGet(key, out _);
        return true;
    }

    /// <summary>Removes a value from a set, giving whether it was there.</summary>
    public bool TryRemoveFromSet(WebLingoValue set, WebLingoValue value, out bool removed, out WebLingoRuntimeError? error)
    {
        if (value.Kind == WebLingoValueKind.String)
        {
            removed = Get<MapObject>(set, WebLingoValueKind.Set).RemoveString(GetString(value));
            if (removed) Units--;
            error = null;
            return true;
        }
        removed = false;
        if (!TryKey(value, out var key, out error, inSet: true)) return false;
        removed = Get<MapObject>(set, WebLingoValueKind.Set).Remove(key);
        if (removed) Units--;
        return true;
    }

    /// <summary>How many values the set has.</summary>
    public int SetCount(WebLingoValue set) => Get<MapObject>(set, WebLingoValueKind.Set).Count;

    /// <summary>The set's value at a position from 0 to its count − 1, in no defined order (section 3.6).</summary>
    public WebLingoValue SetValueAt(WebLingoValue set, int position) => Get<MapObject>(set, WebLingoValueKind.Set).At(position).Key;

    /// <summary>The map's value for the key: false if it has none; WL3001 if the value cannot be a key.</summary>
    public bool TryFindInMap(WebLingoValue map, WebLingoValue key, out WebLingoValue value, out bool found, out WebLingoRuntimeError? error)
    {
        if (key.Kind == WebLingoValueKind.String)
        {
            found = Get<MapObject>(map, WebLingoValueKind.Map).TryGetString(GetString(key), out value);
            error = null;
            return true;
        }
        value = WebLingoValue.Null;
        found = false;
        if (!TryKey(key, out var mapKey, out error)) return false;
        found = Get<MapObject>(map, WebLingoValueKind.Map).TryGet(mapKey, out value);
        return true;
    }

    /// <summary>Adds or replaces the key's value: a new entry is one more unit, within the budget (WL3003).</summary>
    public bool TrySetInMap(WebLingoValue map, WebLingoValue key, WebLingoValue value, out WebLingoRuntimeError? error)
    {
        var entries = Get<MapObject>(map, WebLingoValueKind.Map);
        if (key.Kind == WebLingoValueKind.String)
        {
            var text = GetString(key);
            if (entries.TryUpdateString(text, value, out var hash))
            {
                error = null;
                return true;
            }
            if (!TryReserve(1, key, value, out error)) return false;
            entries.AddNewStringWithHash(GetString(key), key, value, hash);
            Units++;
            return true;
        }
        if (!TryKey(key, out var mapKey, out error)) return false;
        if (entries.TryGet(mapKey, out _))
        {
            entries.Set(mapKey, key, value);
            return true;
        }
        if (!TryReserve(1, key, value, out error)) return false;
        entries.Set(mapKey, key, value);
        Units++;
        return true;
    }

    /// <summary>Removes the key's entry, giving whether there was one.</summary>
    public bool TryRemoveFromMap(WebLingoValue map, WebLingoValue key, out bool removed, out WebLingoRuntimeError? error)
    {
        if (key.Kind == WebLingoValueKind.String)
        {
            removed = Get<MapObject>(map, WebLingoValueKind.Map).RemoveString(GetString(key));
            if (removed) Units--;
            error = null;
            return true;
        }
        removed = false;
        if (!TryKey(key, out var mapKey, out error)) return false;
        removed = Get<MapObject>(map, WebLingoValueKind.Map).Remove(mapKey);
        if (removed) Units--;
        return true;
    }

    /// <summary>How many entries the map has.</summary>
    public int MapCount(WebLingoValue map) => Get<MapObject>(map, WebLingoValueKind.Map).Count;

    /// <summary>The map's entry at a position from 0 to its count − 1, in no defined order (section 3.6).</summary>
    public (WebLingoValue Key, WebLingoValue Value) MapEntryAt(WebLingoValue map, int position) => Get<MapObject>(map, WebLingoValueKind.Map).At(position);

    /// <summary>
    /// The key a value is: strings, int64s, Booleans and null may be keys, compared as <c>==</c> compares them; any
    /// other value is WL3001 (section 3.6).
    /// </summary>
    private bool TryKey(WebLingoValue value, out MapKey key, out WebLingoRuntimeError? error, bool inSet = false)
    {
        switch (value.Kind)
        {
            case WebLingoValueKind.String:
                key = new MapKey(WebLingoValueKind.String, 0, GetString(value));
                break;
            case WebLingoValueKind.Int64:
                key = new MapKey(WebLingoValueKind.Int64, value.AsInt64, null);
                break;
            case WebLingoValueKind.Boolean:
                key = new MapKey(WebLingoValueKind.Boolean, value.AsBoolean ? 1 : 0, null);
                break;
            case WebLingoValueKind.Null:
                key = new MapKey(WebLingoValueKind.Null, 0, null);
                break;
            default:
                key = default;
                var what = Capitalized(WebLingoValueFormatter.Describe(value));
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, inSet
                    ? $"{what} cannot be in a set: a set's values are strings, integers, Booleans and null."
                    : $"{what} cannot be a key: keys are strings, integers, Booleans and null.");
                return false;
        }
        error = null;
        return true;
    }

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>Marks what the roots refer to, through every object, and frees every other object.</summary>
    public void Collect() => Collect(null, WebLingoValue.Null, WebLingoValue.Null);

    /// <summary>
    /// As <see cref="Collect()"/>, an object being made, not yet in the heap, and two values an object is about to hold
    /// kept too, so that what a caller has just made, which no root holds yet, is not freed while it is stored (until
    /// 23 November 2026, it was, and its handle given to the next object made).
    /// </summary>
    private void Collect(WebLingoHeapNode? making, WebLingoValue kept, WebLingoValue alsoKept)
    {
        var count = _objectCount;
        if (_marked.Length < count) _marked = new bool[Math.Max(count, _marked.Length * 2)];
        else Array.Clear(_marked, 0, count);
        var marked = _marked;
        var pendingTop = 0;
        Mark(kept, marked, ref pendingTop);
        Mark(alsoKept, marked, ref pendingTop);
        if (making is not null) MarkWithin(making, marked, ref pendingTop);
        for (var r = 0; r < _roots.Count; r++)
        {
            var roots = _roots[r];
            for (var i = 0; i < roots.Length; i++) Mark(roots[i], marked, ref pendingTop);
        }
        for (var r = 0; r < _listRoots.Count; r++)
        {
            var roots = _listRoots[r];
            for (var i = 0; i < roots.Count; i++) Mark(roots[i], marked, ref pendingTop);
        }
        for (var r = 0; r < _lastingRoots.Count; r++)
        {
            var roots = _lastingRoots[r];
            for (var i = 0; i < roots.Length; i++) Mark(roots[i], marked, ref pendingTop);
        }
        if (_nativeClassValues is not null)
        {
            foreach (var value in _nativeClassValues.Values) Mark(value, marked, ref pendingTop);
        }
        if (Scheduler is not null)
        {
            _scheduledRoots.Clear();
            Scheduler.CopyRoots(_scheduledRoots);
            for (var i = 0; i < _scheduledRoots.Count; i++) Mark(_scheduledRoots[i], marked, ref pendingTop);
            _scheduledRoots.Clear();
        }
        if (Frames is not null)
        {
            _frameArrays.Clear();
            Frames.AddRootArrays(_frameArrays);
            for (var r = 0; r < _frameArrays.Count; r++)
            {
                var roots = _frameArrays[r];
                for (var i = 0; i < roots.Length; i++) Mark(roots[i], marked, ref pendingTop);
            }
            _frameArrays.Clear();
        }
        if (ValueFrames is not null)
        {
            _scheduledRoots.Clear();
            ValueFrames.CopyRoots(_scheduledRoots);
            for (var i = 0; i < _scheduledRoots.Count; i++) Mark(_scheduledRoots[i], marked, ref pendingTop);
            _scheduledRoots.Clear();
        }
        while (pendingTop > 0)
        {
            var h = _pending[--pendingTop];
            var node = _nodes[h];
            if (node is not null) MarkWithin(node, marked, ref pendingTop);
        }
        for (var handle = 0; handle < count; handle++)
        {
            var kind = _slotKinds[handle];
            if (marked[handle] || kind == 0) continue;
            if (kind == (byte)WebLingoValueKind.String)
            {
                Units -= ObjectOverhead + _strings[handle]!.Length;
                _slotKinds[handle] = 0;
                _strings[handle] = null;
                _scalarCounts[handle] = -1;
                if (_starts is { Count: > 0 } && _starts.Remove(handle, out var starts)) Units -= starts.Length * 2L;
                PushFree(handle);
                continue;
            }
            if (kind == (byte)WebLingoValueKind.Instance)
            {
                var inst = (InstanceObject)_nodes[handle]!;
                _slotKinds[handle] = 0;
                _nodes[handle] = null;
                if (_natives is { Count: > 0 } && _natives.Remove(handle, out var native))
                {
                    DisposeHostObject(native);
                    native.Free();
                }
                Units -= ObjectOverhead + inst.Count;
                RecycleInstance(inst);
                PushFree(handle);
                continue;
            }
            if (_natives is { Count: > 0 } && _natives.Remove(handle, out var otherNative))
            {
                DisposeHostObject(otherNative);
                otherNative.Free();
            }
            Units -= SizeOfSlot(handle, kind);
            SweepSlot(handle, releaseOnly: false);
            PushFree(handle);
        }
        _nextCollectionAt = Math.Max(FirstCollectionAt, Units * 2);
        CollectionCount++;
    }

    private void PushFree(int handle)
    {
        if (_freeCount == _freeStack.Length) Array.Resize(ref _freeStack, _freeStack.Length * 2);
        _freeStack[_freeCount++] = handle;
    }

    /// <summary>
    /// Clears slot <paramref name="handle"/> and either recycles its heap node into the per-heap pool or frees it.
    /// </summary>
    private void SweepSlot(int handle, bool releaseOnly)
    {
        var kind = _slotKinds[handle];
        _slotKinds[handle] = 0;
        if (kind == (byte)WebLingoValueKind.String)
        {
            _strings[handle] = null;
            _scalarCounts[handle] = -1;
            return;
        }
        if (kind == (byte)WebLingoValueKind.Bytes)
        {
            _bytes[handle] = null;
            return;
        }
        var item = _nodes[handle];
        _nodes[handle] = null;
        if (item is null) return;
        switch ((WebLingoValueKind)kind)
        {
            case WebLingoValueKind.Instance:
            {
                var instance = (InstanceObject)item;
                if (releaseOnly) FreeInstanceObject(instance);
                else RecycleInstance(instance);
                return;
            }
            case WebLingoValueKind.Map:
            case WebLingoValueKind.Set:
            {
                var map = (MapObject)item;
                if (map.Instance is { } mapInst)
                {
                    map.Instance = null;
                    if (releaseOnly) FreeInstanceObject(mapInst);
                    else RecycleInstance(mapInst);
                }
                if (releaseOnly)
                {
                    map.FreeInternal();
                    map.Free();
                }
                else RecycleMap(map);
                return;
            }
            case WebLingoValueKind.Array:
            {
                var array = (ArrayObject)item;
                if (array.Instance is { } arrayInst)
                {
                    array.Instance = null;
                    if (releaseOnly) FreeInstanceObject(arrayInst);
                    else RecycleInstance(arrayInst);
                }
                if (releaseOnly)
                {
                    array.FreeInternal();
                    array.Free();
                }
                else RecycleArray(array);
                return;
            }
            case WebLingoValueKind.Cell:
            {
                var cell = (Cell)item;
                if (releaseOnly) cell.Free();
                else RecycleCell(cell);
                return;
            }
            case WebLingoValueKind.Function:
            {
                _closureFunc[handle] = 0;
                _closureCell0[handle] = null;
                var closure = (Closure)item;
                if (releaseOnly) closure.Free();
                else RecycleClosure(closure);
                return;
            }
            case WebLingoValueKind.BoundMethod:
            {
                var bound = (BoundMethodObject)item;
                if (releaseOnly) bound.Free();
                else RecycleBoundMethod(bound);
                return;
            }
            case WebLingoValueKind.Decimal:
                ((DecimalObject)item).Free();
                return;
            case WebLingoValueKind.BytesBuilder:
                ((BytesBuilderObject)item).Free();
                return;
            case WebLingoValueKind.Regex:
            {
                var regex = (RegexObject)item;
                if (!regex.Cached) regex.Regex.Free();
                regex.Free();
                return;
            }
            case WebLingoValueKind.Module:
            {
                var module = (ModuleObject)item;
                module.Exports.Free();
                if (module.Instance is { } modInst)
                {
                    module.Instance = null;
                    if (releaseOnly) FreeInstanceObject(modInst);
                    else RecycleInstance(modInst);
                }
                module.Free();
                return;
            }
            case WebLingoValueKind.Class:
            {
                var classObject = (ClassObject)item;
                classObject.Methods.Free();
                classObject.OwnMethods.Free();
                classObject.StaticMethods.Free();
                classObject.StaticFields.Free();
                classObject.Declared.Free();
                if (classObject.Constants is { } constants) constants.Free();
                if (classObject.Getters is { } getters) getters.Free();
                if (classObject.Setters is { } setters) setters.Free();
                if (classObject.ClassMethods is { } classMethods) classMethods.Free();
                classObject.Free();
                return;
            }
            case WebLingoValueKind.Task:
            {
                var task = (WebLingoTask)item;
                var taskInstObj = task.Instance;
                task.Instance = null;
                if (taskInstObj is InstanceObject taskInst)
                {
                    taskInstObj = null;
                    if (releaseOnly) FreeInstanceObject(taskInst);
                    else RecycleInstance(taskInst);
                }
                task.Waiters.Free();
                if (task.Joins is { } joins) joins.Free();
                task.Free();
                return;
            }
        }
    }

    private static void FreeInstanceObject(InstanceObject instance)
    {
        instance.FreeInternal();
        instance.Free();
    }

    private InstanceObject RentInstance(WebLingoValue classValue, ClassObject? classObject, LayoutDescriptor layout, bool holds)
    {
        if (_instancePoolCount > 0)
        {
            var inst = _instancePool[--_instancePoolCount]!;
            _instancePool[_instancePoolCount] = null;
            inst.Reset(classValue, classObject, layout, holds);
            return inst;
        }
        return new InstanceObject(classValue, classObject, layout, holds);
    }

    private void RecycleInstance(InstanceObject inst)
    {
        if (_instancePoolCount >= MaxInstancePool)
        {
            FreeInstanceObject(inst);
            return;
        }
        inst.ClearForPool();
        if (_instancePoolCount == _instancePool.Length) Array.Resize(ref _instancePool, Math.Min(MaxInstancePool, _instancePool.Length * 2));
        _instancePool[_instancePoolCount++] = inst;
    }

    private MapObject RentMap(InstanceObject? own)
    {
        if (_mapPoolCount > 0)
        {
            var map = _mapPool[--_mapPoolCount]!;
            _mapPool[_mapPoolCount] = null;
            map.Instance = own;
            return map;
        }
        return new MapObject { Instance = own };
    }

    private void RecycleMap(MapObject map)
    {
        if (_mapPoolCount >= MaxMapPool || !map.TryClearForPool())
        {
            map.FreeInternal();
            map.Free();
            return;
        }
        if (_mapPoolCount == _mapPool.Length) Array.Resize(ref _mapPool, Math.Min(MaxMapPool, _mapPool.Length * 2));
        _mapPool[_mapPoolCount++] = map;
    }

    private ArrayObject RentArray(InstanceObject? own, int capacity)
    {
        if (_arrayPoolCount > 0)
        {
            var arr = _arrayPool[--_arrayPoolCount]!;
            _arrayPool[_arrayPoolCount] = null;
            arr.Instance = own;
            arr.Count = 0;
            if (arr.Items!.Length < capacity) arr.Items = new WebLingoValue[capacity];
            return arr;
        }
        return new ArrayObject(capacity, own);
    }

    private void RecycleArray(ArrayObject arr)
    {
        if (_arrayPoolCount >= MaxArrayPool || arr.List is not null || arr.Items!.Length > 1024)
        {
            arr.FreeInternal();
            arr.Free();
            return;
        }
        arr.Count = 0;
        arr.Instance = null;
        if (_arrayPoolCount == _arrayPool.Length) Array.Resize(ref _arrayPool, Math.Min(MaxArrayPool, _arrayPool.Length * 2));
        _arrayPool[_arrayPoolCount++] = arr;
    }

    private Cell RentCell(WebLingoValue value, bool hasValue)
    {
        if (_cellPoolCount > 0)
        {
            var cell = _cellPool[--_cellPoolCount]!;
            _cellPool[_cellPoolCount] = null;
            cell.Value = value;
            cell.HasValue = hasValue;
            return cell;
        }
        return new Cell { Value = value, HasValue = hasValue };
    }

    private void RecycleCell(Cell cell)
    {
        if (_cellPoolCount >= MaxCellPool)
        {
            cell.Free();
            return;
        }
        cell.Value = default;
        cell.HasValue = false;
        if (_cellPoolCount == _cellPool.Length) Array.Resize(ref _cellPool, Math.Min(MaxCellPool, _cellPool.Length * 2));
        _cellPool[_cellPoolCount++] = cell;
    }

    private Closure RentClosure(int function, WebLingoValue[] cells)
    {
        if (_closurePoolCount > 0)
        {
            var closure = _closurePool[--_closurePoolCount]!;
            _closurePool[_closurePoolCount] = null;
            closure.Function = function;
            closure.Cells = cells;
            return closure;
        }
        return new Closure(function, cells);
    }

    private void RecycleClosure(Closure closure)
    {
        if (_closurePoolCount >= MaxClosurePool)
        {
            closure.Free();
            return;
        }
        closure.Cells = [];
        if (_closurePoolCount == _closurePool.Length) Array.Resize(ref _closurePool, Math.Min(MaxClosurePool, _closurePool.Length * 2));
        _closurePool[_closurePoolCount++] = closure;
    }

    private BoundMethodObject RentBoundMethod(WebLingoValue instance, WebLingoValue closure, bool disposes)
    {
        if (_boundPoolCount > 0)
        {
            var bound = _boundPool[--_boundPoolCount]!;
            _boundPool[_boundPoolCount] = null;
            bound.Instance = instance;
            bound.Closure = closure;
            bound.Disposes = disposes;
            return bound;
        }
        return new BoundMethodObject(instance, closure, disposes);
    }

    private void RecycleBoundMethod(BoundMethodObject bound)
    {
        if (_boundPoolCount >= MaxBoundPool)
        {
            bound.Free();
            return;
        }
        bound.Instance = default;
        bound.Closure = default;
        bound.Disposes = false;
        if (_boundPoolCount == _boundPool.Length) Array.Resize(ref _boundPool, Math.Min(MaxBoundPool, _boundPool.Length * 2));
        _boundPool[_boundPoolCount++] = bound;
    }

    /// <summary>Marks what an object refers to.</summary>
    private void MarkWithin(WebLingoHeapNode item, bool[] marked, ref int pendingTop)
    {
        switch (item)
        {
            case Closure closure:
                foreach (var cell in closure.Cells) Mark(cell, marked, ref pendingTop);
                break;
            case Cell cell:
                Mark(cell.Value, marked, ref pendingTop);
                break;
            case ArrayObject array:
                if (array.List is null)
                {
                    var arrayCount = array.Count;
                    for (var i = 0; i < arrayCount; i++) Mark(array.Items![i], marked, ref pendingTop);
                }
                else
                {
                    foreach (var element in array.List) Mark(element, marked, ref pendingTop);
                }
                MarkFields(array.Instance, marked, ref pendingTop);
                break;
            case ClassObject classObject:
                Mark(classObject.Base, marked, ref pendingTop);
                Mark(classObject.Metaclass, marked, ref pendingTop);
                Mark(classObject.Constructor, marked, ref pendingTop);
                foreach (var method in classObject.Methods.Values) Mark(method, marked, ref pendingTop);
                foreach (var method in classObject.OwnMethods.Values) Mark(method, marked, ref pendingTop);
                foreach (var method in classObject.DisposeChain) Mark(method, marked, ref pendingTop);
                foreach (var method in classObject.StaticMethods.Values) Mark(method, marked, ref pendingTop);
                foreach (var field in classObject.StaticFields.Values) Mark(field, marked, ref pendingTop);
                break;
            case ModuleObject module:
                foreach (var cell in module.Exports.Values) Mark(cell, marked, ref pendingTop);
                MarkFields(module.Instance, marked, ref pendingTop);
                break;
            case InstanceObject instance:
                Mark(instance.Class, marked, ref pendingTop);
                Mark(instance.Value, marked, ref pendingTop);
                MarkInstancePlaces(instance, marked, ref pendingTop);
                for (var i = 0; i < instance.OtherCount; i++) Mark(instance.OtherAt(i), marked, ref pendingTop);
                break;
            case WebLingoTask task:
                MarkFields(task.Instance as InstanceObject, marked, ref pendingTop);
                Mark(task.Result, marked, ref pendingTop);
                Mark(task.Exception, marked, ref pendingTop);
                Mark(task.Results, marked, ref pendingTop);
                if (task.Joins is not null)
                {
                    foreach (var (combinator, _) in task.Joins) Mark(combinator, marked, ref pendingTop);
                }
                foreach (var waiter in task.Waiters) Mark(waiter, marked, ref pendingTop);
                if (task.FrameRoots is not null)
                {
                    foreach (var roots in task.FrameRoots)
                    {
                        foreach (var value in roots) Mark(value, marked, ref pendingTop);
                    }
                }
                break;
            case BoundMethodObject bound:
                Mark(bound.Instance, marked, ref pendingTop);
                Mark(bound.Closure, marked, ref pendingTop);
                break;
            case MapObject map: // A set's too, whose values are its keys.
                for (var i = 0; i < map.Count; i++)
                {
                    var (key, value) = map.At(i);
                    Mark(key, marked, ref pendingTop);
                    Mark(value, marked, ref pendingTop);
                }
                MarkFields(map.Instance, marked, ref pendingTop);
                break;
        }
    }

    private void Mark(WebLingoValue value, bool[] marked, ref int pendingTop)
    {
        if (value.Kind is not (WebLingoValueKind.String or WebLingoValueKind.Bytes or WebLingoValueKind.Decimal or WebLingoValueKind.Regex
            or WebLingoValueKind.BytesBuilder
            or WebLingoValueKind.Function or WebLingoValueKind.Cell or WebLingoValueKind.Array
            or WebLingoValueKind.Map or WebLingoValueKind.Set or WebLingoValueKind.Class or WebLingoValueKind.Instance or WebLingoValueKind.BoundMethod
            or WebLingoValueKind.Task or WebLingoValueKind.Module))
        {
            return;
        }
        var handle = value.Handle;
        if (marked[handle]) return;
        marked[handle] = true;
        if (value.Kind is WebLingoValueKind.String or WebLingoValueKind.Bytes) return;
        if (pendingTop == _pending.Length) Array.Resize(ref _pending, _pending.Length * 2);
        _pending[pendingTop++] = handle;
    }

    /// <summary>A collection's class and fields, if a class extending Array, Map or Set made it.</summary>
    private void MarkFields(InstanceObject? fields, bool[] marked, ref int pendingTop)
    {
        if (fields is null) return;
        Mark(fields.Class, marked, ref pendingTop);
        MarkInstancePlaces(fields, marked, ref pendingTop);
        for (var i = 0; i < fields.OtherCount; i++) Mark(fields.OtherAt(i), marked, ref pendingTop);
    }

    private void MarkInstancePlaces(InstanceObject instance, bool[] marked, ref int pendingTop)
    {
        var count = instance.PlaceCount;
        if (count == 0) return;
        Mark(instance.Place0, marked, ref pendingTop);
        if (count == 1) return;
        Mark(instance.Place1, marked, ref pendingTop);
        if (count == 2) return;
        Mark(instance.Place2, marked, ref pendingTop);
        if (count == 3) return;
        Mark(instance.Place3, marked, ref pendingTop);
        if (count <= 4) return;
        var extra = instance.OverflowPlaces!;
        var extraCount = count - 4;
        for (var i = 0; i < extraCount; i++) Mark(extra[i], marked, ref pendingTop);
    }

    private long SizeOfSlot(int handle, byte kind)
    {
        switch ((WebLingoValueKind)kind)
        {
            case WebLingoValueKind.String: return ObjectOverhead + _strings[handle]!.Length;
            case WebLingoValueKind.Bytes: return ObjectOverhead + (_bytes[handle]!.Length + 7) / 8;
            case WebLingoValueKind.Instance: return ObjectOverhead + ((InstanceObject)_nodes[handle]!).Count;
            case WebLingoValueKind.Cell: return ObjectOverhead;
            case WebLingoValueKind.Function: return ObjectOverhead + ((Closure)_nodes[handle]!).Cells.Length;
            case WebLingoValueKind.Array:
            {
                var array = (ArrayObject)_nodes[handle]!;
                return ObjectOverhead + array.Length + (array.Instance?.Count ?? 0);
            }
            case WebLingoValueKind.Map:
            case WebLingoValueKind.Set:
            {
                var map = (MapObject)_nodes[handle]!;
                return ObjectOverhead + map.Count + (map.Instance?.Count ?? 0);
            }
            case WebLingoValueKind.BoundMethod: return ObjectOverhead + 2;
            case WebLingoValueKind.Decimal: return ObjectOverhead + 2;
            case WebLingoValueKind.Regex:
            {
                var regex = (RegexObject)_nodes[handle]!;
                return ObjectOverhead + regex.Pattern.Length + regex.Flags.Length;
            }
            case WebLingoValueKind.BytesBuilder:
                return ObjectOverhead + (((BytesBuilderObject)_nodes[handle]!).Buffer.Length + 7) / 8;
            case WebLingoValueKind.Class:
                return ObjectOverhead + Size((ClassObject)_nodes[handle]!);
            case WebLingoValueKind.Task:
            {
                var task = (WebLingoTask)_nodes[handle]!;
                return ObjectOverhead + 2 + ((task.Instance as InstanceObject)?.Count ?? 0);
            }
            case WebLingoValueKind.Module:
            {
                var module = (ModuleObject)_nodes[handle]!;
                return ObjectOverhead + module.Exports.Count + (module.Instance?.Count ?? 0);
            }
            default:
                return ObjectOverhead;
        }
    }

    /// <summary>Makes room for <paramref name="units"/> more, collecting first if the next collection is due.</summary>
    /// <summary>
    /// Whether a string of <paramref name="length"/> characters would fit in the memory the execution may use, collecting
    /// first where it must; WL3003 otherwise, so that an operation that builds one, a string's <c>repeat(n)</c>, refuses it
    /// before building it (section 3.5, "String methods").
    /// </summary>
    public bool TryMakeRoom(long length, out WebLingoRuntimeError? error)
    {
        if (length <= int.MaxValue / 2 && TryReserve(length + ObjectOverhead, out error)) return true;
        error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.BudgetExceeded,
            $"A string of {length} characters does not fit in the memory this execution may use.");
        return false;
    }

    private bool TryReserve(long units, out WebLingoRuntimeError? error) =>
        TryReserve(units, WebLingoValue.Null, WebLingoValue.Null, out error);

    /// <summary>
    /// Units reserved, the heap collected first where they would pass its threshold, <paramref name="kept"/> and
    /// <paramref name="alsoKept"/>, which an object is about to hold, kept while it does.
    /// </summary>
    private bool TryReserve(long units, WebLingoValue kept, WebLingoValue alsoKept, out WebLingoRuntimeError? error)
    {
        if (Units + units > _nextCollectionAt || Units + units > _maxUnits) Collect(null, kept, alsoKept);
        if (Units + units > _maxUnits)
        {
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.BudgetExceeded, "The program has used all the memory this execution may use.");
            return false;
        }
        error = null;
        return true;
    }

    private int AllocateSlot(WebLingoValueKind kind)
    {
        int handle;
        if (_freeCount > 0)
        {
            handle = _freeStack[--_freeCount];
        }
        else
        {
            handle = _objectCount++;
            if (handle >= _slotKinds.Length)
            {
                var next = _slotKinds.Length * 2;
                Array.Resize(ref _nodes, next);
                Array.Resize(ref _strings, next);
                Array.Resize(ref _bytes, next);
                Array.Resize(ref _slotKinds, next);
                Array.Resize(ref _scalarCounts, next);
                Array.Resize(ref _closureFunc, next);
                Array.Resize(ref _closureCell0, next);
            }
        }
        _slotKinds[handle] = (byte)kind;
        return handle;
    }

    private bool TryAllocate(WebLingoHeapNode item, WebLingoValueKind kind, long content, out WebLingoValue value, out WebLingoRuntimeError? error,
        bool hasClass = false)
    {
        var units = content + ObjectOverhead;
        if (Units + units > _nextCollectionAt || Units + units > _maxUnits) Collect(item, WebLingoValue.Null, WebLingoValue.Null);
        if (Units + units > _maxUnits)
        {
            value = WebLingoValue.Null;
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.BudgetExceeded,
                "The program has used all the memory this execution may use.");
            return false;
        }
        var handle = AllocateSlot(kind);
        _nodes[handle] = item;
        Units += units;
        value = WebLingoValue.FromHandle(kind, handle, hasClass);
        error = null;
        return true;
    }

    private T Get<T>(WebLingoValue value, WebLingoValueKind kind) where T : WebLingoHeapNode
    {
        if (value.Kind != kind) throw new ArgumentException($"The value is not a {kind}.", nameof(value));
        return _nodes[value.Handle] as T ?? throw new InvalidOperationException("The object was collected while in use.");
    }

    private sealed class Cell : WebLingoHeapNode
    {
        public WebLingoValue Value;
        public bool HasValue;
    }

    private sealed class Closure(int function, WebLingoValue[] cells) : WebLingoHeapNode
    {
        public int Function = function;
        public WebLingoValue[] Cells = cells;
    }

    private sealed class ArrayObject : WebLingoHeapNode
    {
        public WebLingoValue[]? Items;
        public int Count;
        public List<WebLingoValue>? List;
        /// <summary>Its class and fields, if a class extending Array made it (section 3.7).</summary>
        public InstanceObject? Instance { get; set; }

        public ArrayObject(int capacity, InstanceObject? instance)
        {
            Items = capacity > 0 ? new WebLingoValue[capacity] : [];
            Instance = instance;
        }

        public int Length => List is null ? Count : List.Count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddDirect(WebLingoValue value)
        {
            if (Count == Items!.Length) GrowDirect();
            Items![Count++] = value;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void GrowDirect()
        {
            var nextLen = Items!.Length == 0 ? 4 : Items.Length * 2;
            Array.Resize(ref Items, nextLen);
        }

        public List<WebLingoValue> MaterializeList()
        {
            if (List is not null) return List;
            var list = new List<WebLingoValue>(Count);
            for (var i = 0; i < Count; i++) list.Add(Items![i]);
            Items = null;
            Count = 0;
            return List = list;
        }

        public void FreeInternal()
        {
            if (List is not null)
            {
                List.Free();
                List = null;
            }
            Items = null;
            Count = 0;
        }
    }

    private sealed class LayoutDescriptor(string[] names, int[] nameIds, object? definition, int definitionId)
    {
        public readonly string[] Names = names;
        public readonly int[] NameIds = nameIds;
        public readonly object? Definition = definition;
        public readonly int DefinitionId = definitionId;
        public readonly int PlaceCount = names.Length;
        public readonly int NameId0 = nameIds.Length > 0 ? nameIds[0] : 0;
        public readonly int NameId1 = nameIds.Length > 1 ? nameIds[1] : 0;
        public readonly int NameId2 = nameIds.Length > 2 ? nameIds[2] : 0;
        public readonly int NameId3 = nameIds.Length > 3 ? nameIds[3] : 0;
    }

    private static readonly LayoutDescriptor s_emptyLayout = new([], [], null, 0);

    /// <summary>
    /// A class: <see cref="Methods"/> are those its instances have, its base's with its own in their place, gathered
    /// from <see cref="OwnMethods"/>, those it declares and those extensions gave it, as of <see cref="Version"/>.
    /// </summary>
    private sealed class ClassObject(string name, WebLingoValue constructor, Dictionary<string, WebLingoValue> methods) : WebLingoHeapNode
    {
        /// <summary>Its constructor's closure, which <c>setMethod("constructor", f)</c> may give it while the program runs.</summary>
        public WebLingoValue Constructor { get; set; } = constructor;
        /// <summary>Its name, empty for an unnamed class, which <c>__className</c> may change while the program runs.</summary>
        public string Name { get; set; } = name;
        public Dictionary<string, WebLingoValue> Methods { get; } = methods;
        public WebLingoValue Base { get; set; }
        public Dictionary<string, WebLingoValue> OwnMethods { get; init; } = new(StringComparer.Ordinal);
        public int Version { get; set; }
        /// <summary>Whether a class has extended it, so that a change to its methods has every class gather theirs anew.</summary>
        public bool HasSubclasses { get; set; }
        public WebLingoValue[] DisposeChain { get; set; } = [];
        public bool Sealed { get; set; }
        /// <summary>What <c>new</c> makes: an instance, or a collection, for Array, Map, Set and the classes extending them.</summary>
        public WebLingoValueKind Makes { get; set; } = WebLingoValueKind.Instance;
        /// <summary>Whether it is Array, Map or Set itself, whose <c>new</c> makes a plain collection.</summary>
        public bool IsCollectionClass { get; set; }
        /// <summary>The kind of value its instances hold, a class extending Boolean, Integer, Number or String, or null's.</summary>
        public WebLingoValueKind Holds { get; set; } = WebLingoValueKind.Null;
        /// <summary>Whether it is Boolean, Integer, Number or String itself, whose <c>new</c> makes a plain value.</summary>
        public bool IsValueClass { get; set; }
        /// <summary>
        /// Whether its constructor is the one a class declaring none gets, which only runs its base's, or, for a class made
        /// while the program runs, none yet.
        /// </summary>
        public bool DefaultConstructor { get; set; }
        /// <summary>Whether it is <c>Class</c>, whose <c>new</c> makes a class (section 3.7).</summary>
        public bool MakesClasses { get; set; }
        /// <summary>Its static fields that are constants, which cannot be assigned; null for none (section 3.7).</summary>
        public HashSet<string>? Constants { get; set; }
        /// <summary>For a class a metaclass made, that metaclass, its class; null for any other (section 3.7).</summary>
        public WebLingoValue Metaclass { get; set; }
        /// <summary>Its properties' getters and setters, its own and its bases', by the property's name; null for none (section 3.7).</summary>
        public Dictionary<string, WebLingoValue>? Getters { get; set; }
        public Dictionary<string, WebLingoValue>? Setters { get; set; }
        /// <summary>
        /// The names its methods were last looked up by, and what each found, a method or null for none, which
        /// <see cref="FindMethod"/> searches before its methods' table; emptied when its methods are gathered.
        /// </summary>
        public string?[] LookedUp { get; } = new string?[4];
        public WebLingoValue[] Found { get; } = new WebLingoValue[4];
        public int NextLookedUp { get; set; }
        /// <summary>
        /// Its methods, and its properties' getters, whose names the runtime knows by number (<see cref="WebLingoMember"/>),
        /// by that number, null for none; and its indexer's getter and setter, or null: each found without its name, as a
        /// kind of value's own members are (section 3.9). Gathered with its methods.
        /// </summary>
        public WebLingoValue[]? KnownMethods { get; set; }
        public WebLingoValue[]? KnownGetters { get; set; }
        public WebLingoValue IndexGetter { get; set; }
        public WebLingoValue IndexSetter { get; set; }
        public Dictionary<string, WebLingoValue> StaticMethods { get; init; } = new(StringComparer.Ordinal);
        /// <summary>
        /// The names of its static methods that take the class they are called on as their receiver, a native class's
        /// factories (section 3.7, "No sealed classes"), or null for none.
        /// </summary>
        public HashSet<string>? ClassMethods { get; set; }
        public Dictionary<string, WebLingoValue> StaticFields { get; init; } = new(StringComparer.Ordinal);
        /// <summary>
        /// The fields its instances have places for, by place (specification, section 9, "M0.21 parts", part 2): those its
        /// definition gave it, where its base's are their first, else its base's; and those its definition gave it, which a
        /// base it is given later is checked against again.
        /// </summary>
        public string[] Layout { get; set; } = [];
        public string[]? DeclaredLayout { get; set; }
        /// <summary>Whether it is being given its definition's members, which shadow no field an instance has assigned.</summary>
        public bool Making { get; set; }
        /// <summary>
        /// The definition it was made from, the VM's, which its instances' places are where its layout is its definition's;
        /// the methods its definition gave it, in their order; and whether it has been given or lost a method or a property,
        /// or been given a base anew, since (specification, section 9, "M0.21 parts", part 3).
        /// </summary>
        public object? Definition { get; set; }
        public int DefinitionId { get; set; }
        public object? LayoutDefinition { get; set; }
        public int LayoutDefinitionId { get; set; }
        public LayoutDescriptor LayoutInfo { get; set; } = s_emptyLayout;
        public bool PlaceSafe { get; set; }
        public List<WebLingoValue> Declared { get; } = [];
        public bool Changed { get; set; }
    }

    /// <summary>A class's units: one, and one for each method of its own and static member.</summary>
    private static int Size(ClassObject classObject) =>
        classObject.OwnMethods.Count + classObject.StaticMethods.Count + classObject.StaticFields.Count + 1;

    /// <summary>
    /// A module's instance: its name, and its exports' cells, by name (section 3.9); and, for a module a class extending
    /// <c>Module</c> made, that class and its fields (section 3.7, "No sealed classes").
    /// </summary>
    private sealed class ModuleObject(string name) : WebLingoHeapNode
    {
        public string Name { get; set; } = name;
        public Dictionary<string, WebLingoValue> Exports { get; } = new(StringComparer.Ordinal);
        public InstanceObject? Instance { get; set; }
    }

    private sealed class BoundMethodObject(WebLingoValue instance, WebLingoValue closure, bool disposes) : WebLingoHeapNode
    {
        public WebLingoValue Instance = instance;
        public WebLingoValue Closure = closure;
        public bool Disposes = disposes;
    }

    /// <summary>
    /// An instance: its class, and its fields, by name, in no defined order. Those its class has places for, its layout's,
    /// each in its place, missing until it is assigned (specification, section 9, "M0.21 parts", part 2); any other in an
    /// array, in the order they were first assigned, searched in order, with a dictionary of their positions only once it
    /// has more than <see cref="FieldsSearched"/>. Pooled inside <see cref="WebLingoHeap"/> to avoid per-object OS heap churn.
    /// </summary>
    private sealed class InstanceObject : WebLingoHeapNode
    {
        /// <summary>How many fields an instance searches in order before it keeps their positions in a dictionary.</summary>
        private const int FieldsSearched = 8;

        private (string Name, WebLingoValue Value)[]? _fields;
        private int _count;
        private Dictionary<string, int>? _positions;
        private int _placed;
        private WebLingoValue _class;
        private ClassObject? _classObj;
        private LayoutDescriptor _layout;
        private WebLingoValue _place0;
        private WebLingoValue _place1;
        private WebLingoValue _place2;
        private WebLingoValue _place3;
        private WebLingoValue[]? _overflowPlaces;
        private int _placeCount;

        public InstanceObject(WebLingoValue classValue, ClassObject? classObject, LayoutDescriptor layout, bool holds)
        {
            _class = classValue;
            _classObj = classObject;
            _layout = layout;
            Holds = holds;
            var count = layout.PlaceCount;
            _placeCount = count;
            if (count > 0)
            {
                _place0 = WebLingoValue.Missing;
                if (count > 1) _place1 = WebLingoValue.Missing;
                if (count > 2) _place2 = WebLingoValue.Missing;
                if (count > 3) _place3 = WebLingoValue.Missing;
                if (count > 4)
                {
                    var extra = count - 4;
                    _overflowPlaces = new WebLingoValue[extra];
                    for (var i = 0; i < extra; i++) _overflowPlaces[i] = WebLingoValue.Missing;
                }
            }
        }

        public void Reset(WebLingoValue classValue, ClassObject? classObject, LayoutDescriptor layout, bool holds)
        {
            _class = classValue;
            _classObj = classObject;
            _layout = layout;
            Holds = holds;
            Value = default;
            Disposed = false;
            _placed = 0;
            _count = 0;
            var count = layout.PlaceCount;
            _placeCount = count;
            if (count > 0)
            {
                _place0 = WebLingoValue.Missing;
                if (count > 1) _place1 = WebLingoValue.Missing;
                if (count > 2) _place2 = WebLingoValue.Missing;
                if (count > 3) _place3 = WebLingoValue.Missing;
                if (count > 4)
                {
                    var extra = count - 4;
                    if (_overflowPlaces is null || _overflowPlaces.Length < extra) _overflowPlaces = new WebLingoValue[extra];
                    for (var i = 0; i < extra; i++) _overflowPlaces[i] = WebLingoValue.Missing;
                }
            }
        }

        public void ClearForPool()
        {
            _classObj = null;
            _layout = s_emptyLayout;
            Value = default;
            if (_count > 0 && _fields is not null) Array.Clear(_fields, 0, _count);
            _count = 0;
            _placed = 0;
            _placeCount = 0;
            if (_positions is not null)
            {
                _positions.Free();
                _positions = null;
            }
        }

        public WebLingoValue Class => _class;
        public ClassObject? ClassObject => _classObj;
        public LayoutDescriptor LayoutInfo => _layout;
        public int PlaceCount => _placeCount;
        public WebLingoValue Place0 => _place0;
        public WebLingoValue Place1 => _place1;
        public WebLingoValue Place2 => _place2;
        public WebLingoValue Place3 => _place3;
        public WebLingoValue[]? OverflowPlaces => _overflowPlaces;
        /// <summary>Its class's places, by the names of their fields, as they were when it was made.</summary>
        public string[] Layout => _layout.Names;
        /// <summary>The definition its places are, where they are one's, as a member's cache knows them; else null.</summary>
        public object? Definition => _layout.Definition;

        private WebLingoValue GetPlaceSlot(int place) => place switch
        {
            0 => _place0,
            1 => _place1,
            2 => _place2,
            3 => _place3,
            _ => _overflowPlaces![place - 4]
        };

        private void SetPlaceSlot(int place, WebLingoValue value)
        {
            switch (place)
            {
                case 0: _place0 = value; return;
                case 1: _place1 = value; return;
                case 2: _place2 = value; return;
                case 3: _place3 = value; return;
                default: _overflowPlaces![place - 4] = value; return;
            }
        }

        /// <summary>Whether a field of that name has a place.</summary>
        public bool HasPlace(string name) => _placeCount > 0 && PlaceOf(name) >= 0;

        /// <summary>A field's place, where it has one and has assigned it; else -1.</summary>
        public int AssignedPlaceOf(string name)
        {
            if (_placeCount == 0) return -1;
            var place = PlaceOf(name);
            return place >= 0 && GetPlaceSlot(place).Kind != WebLingoValueKind.Missing ? place : -1;
        }

        public int Count => _placed + _count;
        public int OtherCount => _count;
        public WebLingoValue OtherAt(int position) => _fields![position].Value;

        /// <summary>A field's place in its layout, or -1: its name compared first by reference, then by its characters.</summary>
        private int PlaceOf(string name)
        {
            var layout = _layout.Names;
            for (var i = 0; i < _placeCount; i++)
            {
                if (ReferenceEquals(layout[i], name) || string.Equals(layout[i], name, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        public bool TryGetPlaceDirect(int place, out WebLingoValue value)
        {
            if ((uint)place < (uint)_placeCount)
            {
                value = place switch
                {
                    0 => _place0,
                    1 => _place1,
                    2 => _place2,
                    3 => _place3,
                    _ => _overflowPlaces![place - 4]
                };
                return value.Kind != WebLingoValueKind.Missing;
            }
            value = WebLingoValue.Null;
            return false;
        }

        public bool TrySetOrInitPlaceDirect(int place, WebLingoValue value, bool canInit, out bool initialized)
        {
            initialized = false;
            if ((uint)place >= (uint)_placeCount) return false;
            switch (place)
            {
                case 0:
                    if (_place0.Kind == WebLingoValueKind.Missing) { if (!canInit) return false; _placed++; initialized = true; }
                    _place0 = value;
                    return true;
                case 1:
                    if (_place1.Kind == WebLingoValueKind.Missing) { if (!canInit) return false; _placed++; initialized = true; }
                    _place1 = value;
                    return true;
                case 2:
                    if (_place2.Kind == WebLingoValueKind.Missing) { if (!canInit) return false; _placed++; initialized = true; }
                    _place2 = value;
                    return true;
                case 3:
                    if (_place3.Kind == WebLingoValueKind.Missing) { if (!canInit) return false; _placed++; initialized = true; }
                    _place3 = value;
                    return true;
                default:
                    if (_overflowPlaces![place - 4].Kind == WebLingoValueKind.Missing) { if (!canInit) return false; _placed++; initialized = true; }
                    _overflowPlaces[place - 4] = value;
                    return true;
            }
        }

        public bool TryGetPlaceById(int place, int nameId, out WebLingoValue value)
        {
            if ((uint)place < (uint)_placeCount)
            {
                switch (place)
                {
                    case 0:
                        if (_layout.NameId0 == nameId) { value = _place0; return value.Kind != WebLingoValueKind.Missing; }
                        break;
                    case 1:
                        if (_layout.NameId1 == nameId) { value = _place1; return value.Kind != WebLingoValueKind.Missing; }
                        break;
                    case 2:
                        if (_layout.NameId2 == nameId) { value = _place2; return value.Kind != WebLingoValueKind.Missing; }
                        break;
                    case 3:
                        if (_layout.NameId3 == nameId) { value = _place3; return value.Kind != WebLingoValueKind.Missing; }
                        break;
                    default:
                        if (_layout.NameIds[place] == nameId) { value = _overflowPlaces![place - 4]; return value.Kind != WebLingoValueKind.Missing; }
                        break;
                }
            }
            value = WebLingoValue.Null;
            return false;
        }

        public bool TrySetOrInitPlaceById(int place, int nameId, WebLingoValue value, bool canInit, out bool initialized)
        {
            initialized = false;
            if ((uint)place >= (uint)_placeCount) return false;
            switch (place)
            {
                case 0:
                    if (_layout.NameId0 != nameId) return false;
                    if (_place0.Kind == WebLingoValueKind.Missing) { if (!canInit) return false; _placed++; initialized = true; }
                    _place0 = value;
                    return true;
                case 1:
                    if (_layout.NameId1 != nameId) return false;
                    if (_place1.Kind == WebLingoValueKind.Missing) { if (!canInit) return false; _placed++; initialized = true; }
                    _place1 = value;
                    return true;
                case 2:
                    if (_layout.NameId2 != nameId) return false;
                    if (_place2.Kind == WebLingoValueKind.Missing) { if (!canInit) return false; _placed++; initialized = true; }
                    _place2 = value;
                    return true;
                case 3:
                    if (_layout.NameId3 != nameId) return false;
                    if (_place3.Kind == WebLingoValueKind.Missing) { if (!canInit) return false; _placed++; initialized = true; }
                    _place3 = value;
                    return true;
                default:
                    if (_layout.NameIds[place] != nameId) return false;
                    if (_overflowPlaces![place - 4].Kind == WebLingoValueKind.Missing) { if (!canInit) return false; _placed++; initialized = true; }
                    _overflowPlaces[place - 4] = value;
                    return true;
            }
        }

        public bool TryGetPlace(int place, string name, out WebLingoValue value)
        {
            if ((uint)place < (uint)_placeCount && ReferenceEquals(_layout.Names[place], name))
            {
                value = GetPlaceSlot(place);
                return value.Kind != WebLingoValueKind.Missing;
            }
            value = WebLingoValue.Null;
            return false;
        }

        public bool TrySetPlace(int place, string name, WebLingoValue value)
        {
            if ((uint)place >= (uint)_placeCount || !ReferenceEquals(_layout.Names[place], name)
                || GetPlaceSlot(place).Kind == WebLingoValueKind.Missing)
            {
                return false;
            }
            SetPlaceSlot(place, value);
            return true;
        }

        public bool TryInitPlace(int place, string name, WebLingoValue value)
        {
            if ((uint)place >= (uint)_placeCount || !ReferenceEquals(_layout.Names[place], name)
                || GetPlaceSlot(place).Kind != WebLingoValueKind.Missing)
            {
                return false;
            }
            SetPlaceSlot(place, value);
            _placed++;
            return true;
        }

        /// <summary>Whether it holds a value, as an instance of a class extending a kind of value does, and which (section 3.7).</summary>
        public bool Holds { get; set; }
        public WebLingoValue Value { get; set; }
        /// <summary>Whether its disposal has begun, which runs at most once (section 3.7).</summary>
        public bool Disposed { get; set; }

        /// <summary>
        /// A field's position, or -1: its name is most often the very string the program's names hold, compared first by
        /// reference, then by its characters.
        /// </summary>
        private int Find(string name)
        {
            if (_positions is not null) return _positions.TryGetValue(name, out var position) ? position : -1;
            if (_fields is not { } fields) return -1;
            for (var i = 0; i < _count; i++)
            {
                if (ReferenceEquals(fields[i].Name, name) || string.Equals(fields[i].Name, name, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        public bool TryGet(string name, out WebLingoValue value)
        {
            if (_placeCount > 0 && PlaceOf(name) is >= 0 and var place)
            {
                value = GetPlaceSlot(place);
                if (value.Kind != WebLingoValueKind.Missing) return true;
                value = WebLingoValue.Null;
                return false;
            }
            var position = Find(name);
            if (position >= 0)
            {
                value = _fields![position].Value;
                return true;
            }
            value = WebLingoValue.Null;
            return false;
        }

        public void Set(string name, WebLingoValue value)
        {
            if (_placeCount > 0 && PlaceOf(name) is >= 0 and var place)
            {
                if (GetPlaceSlot(place).Kind == WebLingoValueKind.Missing) _placed++;
                SetPlaceSlot(place, value);
                return;
            }
            var position = Find(name);
            if (position >= 0)
            {
                _fields![position] = (name, value);
                return;
            }
            if (_fields is null) _fields = new (string, WebLingoValue)[4];
            else if (_count == _fields.Length) Array.Resize(ref _fields, _count * 2);
            _fields[_count] = (name, value);
            if (_positions is not null) _positions.Add(name, _count);
            else if (_count == FieldsSearched)
            {
                _positions = new Dictionary<string, int>(_count + 1, StringComparer.Ordinal);
                for (var i = 0; i <= _count; i++) _positions.Add(_fields[i].Name, i);
            }
            _count++;
        }

        /// <summary>Its field at a position from 0 to its count − 1: its places assigned, in their order, then its others.</summary>
        public (string Name, WebLingoValue Value) At(int position)
        {
            if (position >= _placed) return _fields![position - _placed];
            for (var i = 0; i < _placeCount; i++)
            {
                var val = GetPlaceSlot(i);
                if (val.Kind == WebLingoValueKind.Missing) continue;
                if (position-- == 0) return (_layout.Names[i], val);
            }
            throw new ArgumentOutOfRangeException(nameof(position));
        }

        public void FreeInternal()
        {
            if (_positions is not null)
            {
                _positions.Free();
                _positions = null;
            }
        }
    }

    /// <summary>A map's key as the map compares it: a string by its text, anything else by its kind and payload.</summary>
    private readonly record struct MapKey(WebLingoValueKind Kind, long Bits, string? Text);

    /// <summary>
    /// A map's or a set's entries, in an array that a removal fills from its end, so that an entry is found by its key and
    /// visited by its position, in no defined order (section 3.6): searched in order, with a dedicated ordinal string
    /// dictionary for string keys and a secondary dictionary for non-string keys once it exceeds <see cref="EntriesSearched"/>.
    /// </summary>
    private sealed class MapObject : WebLingoHeapNode
    {
        /// <summary>How many entries a map searches in order before it keeps their positions in a hash table.</summary>
        private const int EntriesSearched = 8;

        private (MapKey Key, WebLingoValue KeyValue, WebLingoValue Value)[] _entries = [];
        private int _count;
        private bool _indexed;
        private int[]? _strBuckets;
        private int[]? _strNext;
        private uint[]? _strHashes;
        private string?[]? _strTexts;
        private int _strCount;
        private int _lastKeyHandle = -1;
        private int _lastPos = -1;
        private int _lastGen = -1;
        private Dictionary<MapKey, int>? _otherPositions;

        /// <summary>Its class and fields, if a class extending Map or Set made it (section 3.7).</summary>
        public InstanceObject? Instance { get; set; }

        public int Count => _count;

        public bool TryClearForPool()
        {
            if (_entries.Length > 256 || _indexed) return false;
            if (_count > 0) Array.Clear(_entries, 0, _count);
            _count = 0;
            _lastKeyHandle = -1;
            _lastPos = -1;
            _lastGen = -1;
            Instance = null;
            return true;
        }

        private static uint HashString(string s)
        {
            var h = 2166136261u;
            var len = s.Length;
            for (var i = 0; i < len; i++) h = (h ^ s[i]) * 16777619u;
            return h;
        }

        private static bool SameString(string a, string b)
        {
            if (ReferenceEquals(a, b)) return true;
            var len = a.Length;
            if (len != b.Length) return false;
            for (var i = 0; i < len; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private void EnsureStringTableCapacity(int requiredEntries)
        {
            if (_strNext is null || _strNext.Length < requiredEntries)
            {
                var nextLen = Math.Max(16, _entries.Length);
                while (nextLen < requiredEntries) nextLen *= 2;
                Array.Resize(ref _strNext, nextLen);
                Array.Resize(ref _strHashes, nextLen);
                Array.Resize(ref _strTexts, nextLen);
            }
            if (_strBuckets is null)
            {
                var bLen = 16;
                while (bLen < requiredEntries * 2) bLen *= 2;
                _strBuckets = new int[bLen];
                for (var i = 0; i < bLen; i++) _strBuckets[i] = -1;
            }
            else if ((_strCount + 1) * 4 > _strBuckets.Length * 3)
            {
                RehashStrings(_strBuckets.Length * 2);
            }
        }

        private void RehashStrings(int newBucketCount)
        {
            var buckets = new int[newBucketCount];
            for (var i = 0; i < newBucketCount; i++) buckets[i] = -1;
            var mask = (uint)(newBucketCount - 1);
            for (var i = 0; i < _count; i++)
            {
                if (_entries[i].Key.Kind != WebLingoValueKind.String) continue;
                var b = (int)(_strHashes![i] & mask);
                _strNext![i] = buckets[b];
                buckets[b] = i;
            }
            _strBuckets = buckets;
        }

        private void LinkStringEntry(int entryIndex, string text, uint hash)
        {
            EnsureStringTableCapacity(entryIndex + 1);
            var bucket = (int)(hash & (uint)(_strBuckets!.Length - 1));
            _strHashes![entryIndex] = hash;
            _strTexts![entryIndex] = text;
            _strNext![entryIndex] = _strBuckets[bucket];
            _strBuckets[bucket] = entryIndex;
            _strCount++;
        }

        private void UnlinkStringEntry(int entryIndex, uint hash)
        {
            if (_strBuckets is null) return;
            var bucket = (int)(hash & (uint)(_strBuckets.Length - 1));
            var prev = -1;
            var cur = _strBuckets[bucket];
            while (cur >= 0)
            {
                if (cur == entryIndex)
                {
                    if (prev < 0) _strBuckets[bucket] = _strNext![cur];
                    else _strNext![prev] = _strNext[cur];
                    _strCount--;
                    return;
                }
                prev = cur;
                cur = _strNext![cur];
            }
        }

        private void PromoteToIndexed()
        {
            _indexed = true;
            _strCount = 0;
            for (var i = 0; i < _count; i++)
            {
                var k = _entries[i].Key;
                if (k.Kind == WebLingoValueKind.String)
                {
                    var text = k.Text!;
                    LinkStringEntry(i, text, HashString(text));
                }
                else
                {
                    (_otherPositions ??= new Dictionary<MapKey, int>()).Add(k, i);
                }
            }
        }

        private int FindString(string text, out uint hash)
        {
            if (_indexed)
            {
                hash = HashString(text);
                if (_strBuckets is null) return -1;
                var mask = (uint)(_strBuckets.Length - 1);
                for (var i = _strBuckets[(int)(hash & mask)]; i >= 0; i = _strNext![i])
                {
                    if (_strHashes![i] == hash && SameString(_strTexts![i]!, text)) return i;
                }
                return -1;
            }
            hash = 0;
            for (var i = 0; i < _count; i++)
            {
                if (_entries[i].Key.Kind == WebLingoValueKind.String && SameString(_entries[i].Key.Text!, text))
                    return i;
            }
            return -1;
        }

        public bool TryGetLastHit(int keyHandle, int generation, out WebLingoValue value)
        {
            if (keyHandle == _lastKeyHandle && generation == _lastGen)
            {
                value = _entries[_lastPos].Value;
                return true;
            }
            value = WebLingoValue.Null;
            return false;
        }

        public bool TryGetStringCached(string text, int keyHandle, int generation, out WebLingoValue value)
        {
            var position = FindString(text, out _);
            if (position >= 0)
            {
                _lastKeyHandle = keyHandle;
                _lastPos = position;
                _lastGen = generation;
                value = _entries[position].Value;
                return true;
            }
            value = WebLingoValue.Null;
            return false;
        }

        public bool TryGetString(string text, out WebLingoValue value)
        {
            var position = FindString(text, out _);
            if (position >= 0)
            {
                value = _entries[position].Value;
                return true;
            }
            value = WebLingoValue.Null;
            return false;
        }

        public bool TryUpdateString(string text, WebLingoValue value, out uint hash)
        {
            var position = FindString(text, out hash);
            if (position < 0) return false;
            _entries[position].Value = value;
            return true;
        }

        public void AddNewStringWithHash(string text, WebLingoValue keyValue, WebLingoValue value, uint hash)
        {
            if (_count == _entries.Length) Array.Resize(ref _entries, Math.Max(4, _count * 2));
            var idx = _count;
            _entries[idx] = (new MapKey(WebLingoValueKind.String, 0, text), keyValue, value);
            if (_indexed)
            {
                LinkStringEntry(idx, text, hash);
                _count++;
            }
            else
            {
                _count++;
                if (_count > EntriesSearched) PromoteToIndexed();
            }
        }

        public void AddNewString(string text, WebLingoValue keyValue, WebLingoValue value) =>
            AddNewStringWithHash(text, keyValue, value, _indexed ? HashString(text) : 0);

        public void SetString(string text, WebLingoValue keyValue, WebLingoValue value)
        {
            var position = FindString(text, out var hash);
            if (position >= 0)
            {
                _entries[position].Value = value;
                return;
            }
            AddNewStringWithHash(text, keyValue, value, hash);
        }

        public bool RemoveString(string text)
        {
            var position = FindString(text, out var hash);
            if (position < 0) return false;
            if (_indexed) UnlinkStringEntry(position, hash);
            RemoveAtSwap(position);
            return true;
        }

        /// <summary>An entry's position, or -1: a key compared as the hash table compares it, by its kind, bits and text.</summary>
        private int Find(MapKey key)
        {
            if (key.Kind == WebLingoValueKind.String) return FindString(key.Text!, out _);
            if (_indexed)
            {
                return _otherPositions is not null && _otherPositions.TryGetValue(key, out var position) ? position : -1;
            }
            var entries = _entries;
            for (var i = 0; i < _count; i++)
            {
                var found = entries[i].Key;
                if (found.Kind == key.Kind && found.Bits == key.Bits && string.Equals(found.Text, key.Text, StringComparison.Ordinal))
                    return i;
            }
            return -1;
        }

        public bool TryGet(MapKey key, out WebLingoValue value)
        {
            var position = Find(key);
            if (position >= 0)
            {
                value = _entries[position].Value;
                return true;
            }
            value = WebLingoValue.Null;
            return false;
        }

        public void Set(MapKey key, WebLingoValue keyValue, WebLingoValue value)
        {
            if (key.Kind == WebLingoValueKind.String)
            {
                SetString(key.Text!, keyValue, value);
                return;
            }
            var position = Find(key);
            if (position >= 0)
            {
                _entries[position] = (key, _entries[position].KeyValue, value);
                return;
            }
            if (_count == _entries.Length) Array.Resize(ref _entries, Math.Max(4, _count * 2));
            _entries[_count] = (key, keyValue, value);
            if (_indexed)
            {
                (_otherPositions ??= new Dictionary<MapKey, int>()).Add(key, _count);
                _count++;
            }
            else
            {
                _count++;
                if (_count > EntriesSearched) PromoteToIndexed();
            }
        }

        public bool Remove(MapKey key)
        {
            if (key.Kind == WebLingoValueKind.String) return RemoveString(key.Text!);
            var position = Find(key);
            if (position < 0) return false;
            _otherPositions?.Remove(key);
            RemoveAtSwap(position);
            return true;
        }

        private void RemoveAtSwap(int position)
        {
            _lastKeyHandle = -1;
            _lastPos = -1;
            _lastGen = -1;
            var last = _count - 1;
            if (position != last)
            {
                if (_indexed)
                {
                    var moved = _entries[last].Key;
                    if (moved.Kind == WebLingoValueKind.String)
                    {
                        var movedHash = _strHashes![last];
                        var movedText = _strTexts![last]!;
                        UnlinkStringEntry(last, movedHash);
                        _entries[position] = _entries[last];
                        LinkStringEntry(position, movedText, movedHash);
                    }
                    else
                    {
                        _entries[position] = _entries[last];
                        if (_strTexts is not null) _strTexts[position] = null;
                        _otherPositions![moved] = position;
                    }
                }
                else
                {
                    _entries[position] = _entries[last];
                }
            }
            if (_strTexts is not null && last < _strTexts.Length) _strTexts[last] = null;
            _entries[last] = default; // So that nothing stays reachable through it.
            _count--;
        }

        public (WebLingoValue Key, WebLingoValue Value) At(int position) => (_entries[position].KeyValue, _entries[position].Value);

        public void FreeInternal()
        {
            _strBuckets = null;
            _strNext = null;
            _strHashes = null;
            _strTexts = null;
            _strCount = 0;
            _lastKeyHandle = -1;
            _lastPos = -1;
            _lastGen = -1;
            if (_otherPositions is not null)
            {
                _otherPositions.Free();
                _otherPositions = null;
            }
            _indexed = false;
        }
    }
}
