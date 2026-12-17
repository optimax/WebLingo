using WebLingo.Runtime;

namespace WebLingo.VM;

/// <summary>
/// A live register-VM execution and heap kept alive after top-level execution finishes so that a host can retain
/// script functions (closures, bound methods, callables) and invoke them later with full access to the script's
/// captured state and module globals. Dispose once no retained handles remain.
/// </summary>
public sealed class WebLingoVmSession : IDisposable
{
    private readonly Action _dispose;
    private readonly Func<WebLingoValue, int> _retain;
    private readonly Action<int> _release;
    private readonly Func<int, WebLingoValue> _getRetained;
    private readonly InvokeDelegate _invoke;
    private bool _disposed;

    internal delegate WebLingoExecutionResult InvokeDelegate(
        WebLingoValue callee,
        ReadOnlySpan<WebLingoValue> arguments,
        WebLingoExecutionContext callContext,
        string callName,
        out WebLingoValue returnValue);

    internal WebLingoVmSession(
        WebLingoHeap heap,
        Func<WebLingoValue, int> retain,
        Action<int> release,
        Func<int, WebLingoValue> getRetained,
        InvokeDelegate invoke,
        Action dispose)
    {
        Heap = heap;
        _retain = retain;
        _release = release;
        _getRetained = getRetained;
        _invoke = invoke;
        _dispose = dispose;
    }

    /// <summary>The execution's worker-local heap. Valid until <see cref="Dispose"/> is called.</summary>
    public WebLingoHeap Heap { get; }

    public bool IsDisposed => _disposed;

    /// <summary>Returns true if <paramref name="value"/> can be invoked by <see cref="Invoke"/>.</summary>
    public bool IsCallable(WebLingoValue value) =>
        !_disposed && (value.Kind is WebLingoValueKind.Function or WebLingoValueKind.BoundMethod or WebLingoValueKind.Builtin
            || (value.Kind == WebLingoValueKind.Instance && Heap.IsCallable(value)));

    /// <summary>Roots <paramref name="value"/> in the session's heap and returns its slot handle.</summary>
    public int Retain(WebLingoValue value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _retain(value);
    }

    /// <summary>Reads the rooted value at <paramref name="slot"/>, or <see cref="WebLingoValue.Null"/> if released.</summary>
    public WebLingoValue GetRetained(int slot) => _disposed ? WebLingoValue.Null : _getRetained(slot);

    /// <summary>Unroots the value at <paramref name="slot"/> so the VM collector can reclaim it.</summary>
    public void Release(int slot)
    {
        if (!_disposed) _release(slot);
    }

    /// <summary>
    /// Invokes <paramref name="callee"/> (either after top-level execution or re-entrantly during an active call)
    /// within <paramref name="callContext"/>'s limits and returns its outcome and return value.
    /// </summary>
    public WebLingoExecutionResult Invoke(
        WebLingoValue callee,
        ReadOnlySpan<WebLingoValue> arguments,
        WebLingoExecutionContext callContext,
        string callName,
        out WebLingoValue returnValue)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _invoke(callee, arguments, callContext, callName, out returnValue);
    }

    /// <summary>Tears down the execution and releases all objects on <see cref="Heap"/>.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _dispose();
    }
}
