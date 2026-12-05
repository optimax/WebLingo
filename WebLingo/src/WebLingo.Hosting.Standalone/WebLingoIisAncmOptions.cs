namespace WebLingo.Hosting.Standalone;

/// <summary>
/// Options for running <see cref="WebLingoHttpServer"/> directly behind IIS's <c>AspNetCoreModuleV2</c>
/// (<c>hostingModel="outofprocess"</c>) with zero ASP.NET Core dependency: token authentication via
/// <c>MS-ASPNETCORE-TOKEN</c>, sub-application path base stripping via <c>ASPNETCORE_APPL_PATH</c>,
/// loopback proxy header trust, and graceful shutdown on <c>POST /iisintegration</c>.
/// </summary>
public sealed record WebLingoIisAncmOptions
{
    /// <summary>The default path IIS's <c>AspNetCoreModuleV2</c> posts shutdown notifications to.</summary>
    public const string DefaultShutdownPath = "/iisintegration";

    /// <summary>The shared token from <c>ASPNETCORE_TOKEN</c>; when non-empty, every request must match it in <c>MS-ASPNETCORE-TOKEN</c>.</summary>
    public string? Token { get; init; }

    /// <summary>The IIS application path base from <c>ASPNETCORE_APPL_PATH</c>; stripped from matching request paths before routing.</summary>
    public string? PathBase { get; init; }

    /// <summary>The graceful shutdown path from <c>ASPNETCORE_SHUTDOWN_PATH</c>; defaults to <see cref="DefaultShutdownPath"/>.</summary>
    public string ShutdownPath { get; init; } = DefaultShutdownPath;

    /// <summary>Whether to trust forwarding headers (<c>Forwarded</c>, <c>X-Forwarded-For</c>, <c>X-Forwarded-Proto</c>) from loopback peers.</summary>
    public bool TrustForwardedHeaders { get; init; } = true;

    /// <summary>Callback invoked once a valid ANCM graceful shutdown request has been acknowledged with <c>202 Accepted</c>.</summary>
    public Action? OnShutdown { get; init; }

    /// <summary>Normalizes a configured path base or shutdown path: leading <c>/</c>, no trailing <c>/</c>; null if empty or <c>"/"</c>.</summary>
    public static string? NormalizePathBase(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var trimmed = path.Trim();
        if (!trimmed.StartsWith('/')) trimmed = "/" + trimmed;
        trimmed = trimmed.TrimEnd('/');
        return trimmed.Length == 0 ? null : trimmed;
    }

    /// <summary>Strips <paramref name="normalizedPathBase"/> from <paramref name="path"/> on a segment boundary, turning an exact match into <c>"/"</c>.</summary>
    public static string StripPathBase(string path, string? normalizedPathBase)
    {
        if (string.IsNullOrEmpty(normalizedPathBase)) return path;
        if (path.Equals(normalizedPathBase, StringComparison.OrdinalIgnoreCase)) return "/";
        if (path.StartsWith(normalizedPathBase, StringComparison.OrdinalIgnoreCase)
            && path.Length > normalizedPathBase.Length
            && path[normalizedPathBase.Length] == '/')
        {
            return path[normalizedPathBase.Length..];
        }
        return path;
    }
}
