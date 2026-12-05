using System.Globalization;
using System.Net;
using System.Net.Sockets;
#if !NATIVE_CSHARP
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
#endif
using WebLingo.Hosting;
using WebLingo.Hosting.DotNet;
using WebLingo.Hosting.Standalone;
using WebLingo.VM;
namespace WebLingo.Wasp.Cli;

/// <summary>
/// <c>wasp serve</c>'s servers (specification, section 9, "M0.23 parts", parts 2 and 6; the owner's answer, A2 (c) of "M0.23:
/// A Standalone HTTP Host"): WebLingo's own HTTP server, without ASP.NET Core, its default since part 5 proved it, a site
/// loaded as ASP.NET Core's loads it, reloaded as its files change, on the local machine only; and ASP.NET Core's,
/// <c>--host aspnetcore</c>, which IIS runs.
/// </summary>
public static class WebLingoWaspStandalone
{
    /// <summary>The hosts <c>wasp serve --host</c> names: ASP.NET Core's, and WebLingo's own, its default but under IIS.</summary>
#if NATIVE_CSHARP
    public static readonly string[] Hosts = ["standalone"];
#else
    public static readonly string[] Hosts = ["aspnetcore", "standalone"];
#endif

    /// <summary>
    /// The server for the application at <paramref name="root"/> on <paramref name="host"/>, one of <see cref="Hosts"/>, on
    /// <paramref name="port"/> of the local machine, 0 for one the system chooses; null, with why, if the application cannot be
    /// loaded. Under IIS's <c>AspNetCoreModuleV2</c> (<c>hostingModel="outofprocess"</c>), <c>standalone</c> listens on
    /// <c>127.0.0.1:&lt;ASPNETCORE_PORT&gt;</c>, defaults to <see cref="WebLingoMode.Production"/>, resolves the site folder via
    /// <see cref="WebLingoWaspServer.SiteFolder"/>, enforces <c>MS-ASPNETCORE-TOKEN</c>, strips <c>ASPNETCORE_APPL_PATH</c>,
    /// trusts loopback forwarding headers, and invokes <paramref name="onShutdown"/> on ANCM graceful shutdown.
    /// </summary>
    public static IWebLingoWaspServer? Create(string host, string? root, int port, IReadOnlyDictionary<string, string> givenSchemes,
        out string? error, out WebLingoMode mode, TextWriter? log = null, IWebLingoDebuggerThreads? debugger = null,
        Action? onShutdown = null)
    {
#if NATIVE_CSHARP
        if (host != "standalone")
        {
            mode = WebLingoMode.Development;
            error = $"'{host}' is not supported natively: use --host standalone (or wasp fastcgi).";
            return null;
        }
#else
        if (host != "standalone")
        {
            var server = WebLingoWaspServer.Create(root, port, givenSchemes, out error, out mode, log, debugger);
            return server is null ? null : new AspNetCoreServer(server);
        }
#endif
        var underIis = WebLingoWaspServer.UnderIis && debugger is null;
        var defaultMode = underIis ? WebLingoMode.Production : WebLingoMode.Development;
        mode = defaultMode;
        WebLingoIisAncmOptions? ancm = null;
        if (underIis)
        {
            var rawPort = Environment.GetEnvironmentVariable("ASPNETCORE_PORT");
            if (string.IsNullOrWhiteSpace(rawPort)
                || !int.TryParse(rawPort, NumberStyles.None, CultureInfo.InvariantCulture, out var iisPort)
                || iisPort is <= 0 or >= 65536)
            {
                error = $"Under IIS, ASPNETCORE_PORT must be a valid TCP port (1-65535); got '{rawPort ?? ""}'.";
                return null;
            }
            port = iisPort;
            var shutdownPath = Environment.GetEnvironmentVariable("ASPNETCORE_SHUTDOWN_PATH");
            ancm = new WebLingoIisAncmOptions
            {
                Token = Environment.GetEnvironmentVariable("ASPNETCORE_TOKEN"),
                PathBase = Environment.GetEnvironmentVariable("ASPNETCORE_APPL_PATH"),
                ShutdownPath = string.IsNullOrWhiteSpace(shutdownPath) ? WebLingoIisAncmOptions.DefaultShutdownPath : shutdownPath,
                TrustForwardedHeaders = true,
                OnShutdown = onShutdown
            };
        }
        var site = underIis
            ? WebLingoWaspServer.SiteFolder(Environment.GetEnvironmentVariable("ASPNETCORE_IIS_PHYSICAL_PATH"), Directory.GetCurrentDirectory())
            : Directory.GetCurrentDirectory();
        var full = Path.GetFullPath(Path.Combine(site, root ?? "."));
        var application = WebLingoWaspServer.Load(full, givenSchemes, defaultMode, log, out var workers, out mode, out error, debugger);
        return application is null ? null : new StandaloneServer(application, full, port, workers, ancm);
    }

#if !NATIVE_CSHARP
    /// <summary>ASP.NET Core's server, its address the first it gives.</summary>
    private sealed class AspNetCoreServer(WebApplication server) : IWebLingoWaspServer
    {
        public string Address => server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault() ?? "";

        public Task StartAsync() => server.StartAsync();

        public Task StopAsync() => server.StopAsync();

        public ValueTask DisposeAsync() => server.DisposeAsync();
    }
#endif

    /// <summary>
    /// WebLingo's own server: listening on the local machine's IPv4 address, and its IPv6 one, as <c>localhost</c> is either,
    /// on the port given, or on 127.0.0.1 alone where the system chooses the port or when running behind IIS ANCM; its workers
    /// and its reloads its own.
    /// </summary>
    private sealed class StandaloneServer(WebLingoApplication application, string root, int port, int workers, WebLingoIisAncmOptions? ancm)
        : IWebLingoWaspServer
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly List<Socket> _listeners = [];
        private readonly List<Task> _serving = [];
        private WebLingoWorkerPool? _pool;
        private IDisposable? _reloader;

        public string Address { get; private set; } = "";

        public Task StartAsync()
        {
            _pool = new WebLingoWorkerPool(workers);
            _reloader = WebLingoWaspServer.Reloader(application, root);
            var server = new WebLingoHttpServer(application, _pool) { IisAncm = ancm };
            var first = WebLingoHttpServer.Listen(IPAddress.Loopback, port);
            _listeners.Add(first);
            var chosen = ((IPEndPoint)first.LocalEndPoint!).Port;
            Address = $"http://127.0.0.1:{chosen}";
            if (ancm is null && port != 0 && Socket.OSSupportsIPv6)
            {
                try
                {
                    _listeners.Add(WebLingoHttpServer.Listen(IPAddress.IPv6Loopback, chosen));
                }
                catch (SocketException)
                {
                    // No IPv6 here: IPv4's is enough.
                }
            }
            foreach (var listener in _listeners) _serving.Add(server.ServeAsync(listener, _stop.Token));
            return Task.CompletedTask;
        }

        public async Task StopAsync()
        {
            await _stop.CancelAsync();
            foreach (var listener in _listeners) listener.Dispose();
            await Task.WhenAll(_serving);
            _reloader?.Dispose();
            _pool?.Dispose();
            (application.Log as IDisposable)?.Dispose(); // Its log's file closed.
        }

        public async ValueTask DisposeAsync()
        {
            if (!_stop.IsCancellationRequested) await StopAsync();
            _stop.Dispose();
        }
    }
}
