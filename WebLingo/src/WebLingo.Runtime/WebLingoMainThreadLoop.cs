namespace WebLingo.Runtime;

/// <summary>
/// Lock-free hook in the portable core letting a host adapter (such as <c>WebLingoCommandThread</c>) receive main-thread
/// (OS thread 0) work items from native GUI modules on platforms like macOS where AppKit requires thread 0.
/// </summary>
public static class WebLingoMainThreadLoop
{
    private static Func<Action, bool>? _poster;

    /// <summary>Registers or clears the host adapter's thread-0 poster while a command runs.</summary>
    public static void SetPoster(Func<Action, bool>? poster) => _poster = poster;

    /// <summary>Posts <paramref name="work"/> to run on thread 0 if the active host supports it; false otherwise.</summary>
    public static bool TryPost(Action work) => _poster is { } poster && poster(work);
}
