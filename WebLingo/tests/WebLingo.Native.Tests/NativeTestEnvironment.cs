using Xunit;
namespace WebLingo.Native.Tests;

internal static class NativeTestEnvironment
{
    public static readonly string RepoRoot = FindRepoRoot();
    public static readonly string NativePublishDir = Path.Combine(RepoRoot, "WebLingo", "publish", "native");
    public static readonly string NativeWebLingoExe = Path.Combine(NativePublishDir, "weblingo.exe");
    public static readonly string NativeWebLingoWExe = Path.Combine(NativePublishDir, "weblingow.exe");
    public static readonly string NativeWaspExe = Path.Combine(NativePublishDir, "wasp.exe");
    public static readonly string ExamplesWlgDir = Path.Combine(RepoRoot, "Examples.wlg");
    public static readonly string ExamplesWaspDir = Path.Combine(RepoRoot, "Examples.wasp");

    public static bool HasNativeBinaries =>
        OperatingSystem.IsWindows()
        && File.Exists(NativeWebLingoExe)
        && File.Exists(NativeWebLingoWExe)
        && File.Exists(NativeWaspExe);

    public static string? SkipReason =>
        HasNativeBinaries ? null : "Native binaries not built; run WebLingo/build-native.ps1 on Windows first.";

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WebLingo", "WebLingo.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate WebLingo repository root.");
    }
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class NativeBinariesFactAttribute : FactAttribute
{
    public NativeBinariesFactAttribute()
    {
        if (NativeTestEnvironment.SkipReason is { } reason) Skip = reason;
    }
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class NativeBinariesTheoryAttribute : TheoryAttribute
{
    public NativeBinariesTheoryAttribute()
    {
        if (NativeTestEnvironment.SkipReason is { } reason) Skip = reason;
    }
}
