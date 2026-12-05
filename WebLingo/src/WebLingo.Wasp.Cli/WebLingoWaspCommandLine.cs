#if !NATIVE_CSHARP
using Microsoft.Extensions.Hosting;
#endif
using WebLingo.Cli;
using WebLingo.Compiler;
using WebLingo.Core;
using WebLingo.Hosting;
using WebLingo.StdLib;
using WebLingo.Templates;
namespace WebLingo.Wasp.Cli;

/// <summary>
/// <c>wasp</c>, WASP's command line (specification, section 13, "Contracts"): <c>run</c>, which compiles a page
/// (a <c>.wasp</c>) with the template compiler and writes it to standard output, <c>check</c>, and <c>--version</c>, with
/// <c>weblingo</c>'s diagnostics, errors and exit codes (<see cref="WebLingoCommandLine"/>); <c>--root &lt;folder&gt;</c>,
/// before the page, names the application's root, which an include's path starting with <c>/</c> is from, the page's
/// folder when it is left out; and the page's folder's <c>wasp.config</c> gives its schemes. It is the host: it registers
/// the standard library's built-ins and the ones a page calls
/// (<see cref="WebLingoTemplateBuiltins"/>), and finds the templates a page includes (<see cref="WebLingoTemplateFileResolver"/>).
/// </summary>
public static class WebLingoWaspCommandLine
{
    /// <summary>
    /// What <c>wasp --version</c> prints, and <c>wasp</c> first without arguments: <c>WASP 0.26 (2026.11.28.846-841150b)</c>,
    /// the solution's version and the build's number, its commit after it.
    /// </summary>
    public static string Version { get; } = "WASP " + WebLingoCommandLine.VersionAndBuild;

    /// <summary><c>wasp</c>: pages, <c>.wasp</c> files, compiled by the template compiler, with the application's root given, or not.</summary>
    public static WebLingoCommandLineProgram Pages(string? root) =>
        new("wasp", Version, ".wasp", WebLingoTemplateBuiltins.Create, (page, options) => Compile(page, options, root))
        {
            Configuration = WebLingoRouteTable.ConfigurationFile,
            ReachesAnyHost = false,
            ReachesAnyFile = false,
            ReachesAllEnvironment = false,
            HasConsole = false,
            Root = root,
            Options = "[--root <folder>] ",
            MoreCommands = ["serve", "fastcgi", "sessions"],
            OptionsHelp =
            [
                "  --root the application's root, which an include's path starting with / is from; the page's folder when left out",
                $"  serve     wasp serve [--root <folder>] [--port <port>] [--host aspnetcore|standalone] [--scheme <name>=<folder> …] serves the application at the root, "
                + $"the current folder by default, on port {WebLingoWaspServer.DefaultPort}",
                $"  fastcgi   wasp fastcgi [--root <folder>] [--port <port> | --socket <path> | --stdin] [--scheme <name>=<folder> …] serves "
                + $"the application to a web server through FastCGI, on port {WebLingoWaspFastCgi.DefaultPort} by default",
                "  sessions  wasp sessions create [--root <folder>] [--database <name>] [--table <name>] [--sql] makes the site's table of "
                + "sessions in its database, or prints the SQL that does"
            ]
        };

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length >= 1 && args[0] == "serve") return Serve(args, output, error);
        if (args.Length >= 1 && args[0] == "fastcgi") return WebLingoWaspFastCgi.Run(args, output, error);
        if (args.Length >= 1 && args[0] == "sessions") return WebLingoWaspSessions.Run(args, output, error);
        // wasp run|check [--root <folder>] [--scheme name=folder]… <page.wasp> …: --root taken out, among the options before
        // the page, the rest what weblingo's command line takes.
        string? root = null;
        var rest = new List<string>(args);
        for (var at = 1; args.Length >= 2 && args[0] is "run" or "check" && at < rest.Count && rest[at].StartsWith("--", StringComparison.Ordinal);)
        {
            if (rest[at] != "--root")
            {
                at += 2;
                continue;
            }
            if (root is not null || at + 2 >= rest.Count)
            {
                return WebLingoCommandLine.ReportMisuse(Pages(null), root is not null ? "--root may be given only once."
                    : at + 1 == rest.Count ? "--root requires a folder."
                    : $"{args[0]} requires the file to {args[0]} after its options.", output, error);
            }
            root = rest[at + 1];
            rest.RemoveRange(at, 2);
        }
        return WebLingoCommandLine.Run(Pages(root), [.. rest], output, error);
    }

    /// <summary>
    /// <c>wasp serve [--root &lt;folder&gt;] [--port &lt;port&gt;] [--host aspnetcore|standalone] [--scheme name=folder]…</c>: the
    /// application at the root, the current folder by default, served until the process is stopped, by WebLingo's own server
    /// (<see cref="WebLingoWaspStandalone"/>), or by ASP.NET Core's, <c>--host aspnetcore</c> (<see cref="WebLingoWaspServer"/>),
    /// which IIS runs whatever is given (section 9, "M0.23 parts", part 6).
    /// </summary>
    private static int Serve(string[] args, TextWriter output, TextWriter error)
    {
        string? root = null;
        string? host = null;
        var port = WebLingoWaspServer.DefaultPort;
        var schemes = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var at = 1; at < args.Length; at += 2)
        {
            var value = at + 1 < args.Length ? args[at + 1] : null;
            var equals = value?.IndexOf('=', StringComparison.Ordinal) ?? -1;
            var given = (args[at], value) switch
            {
                ("--root", { } folder) when root is null => (root = folder) is not null,
                ("--port", { } number) => int.TryParse(number, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out port) && port is > 0 and < 65536,
                ("--scheme", { } scheme) => equals > 0 && WebLingoSchemes.IsName(scheme[..equals]) && equals + 1 < scheme.Length
                                            && schemes.TryAdd(scheme[..equals], scheme[(equals + 1)..]),
                ("--host", { } named) when host is null => WebLingoWaspStandalone.Hosts.Contains(host = named),
                _ => false
            };
            if (given) continue;
            error.WriteLine($"'{args[at]}{(value is null ? "" : " " + value)}' is not --root <folder>, --port <port>, --host aspnetcore|standalone "
                            + "or --scheme <name>=<folder>, or is given twice.");
            output.WriteLine("Usage: wasp serve [--root <folder>] [--port <port>] [--host aspnetcore|standalone] [--scheme <name>=<folder> …]");
            return WebLingoCommandLine.UsageError;
        }
#if NATIVE_CSHARP
        return ServeStandalone(root, port, schemes, output, error);
#else
        // WebLingo's own server by default, but under IIS, whose ASP.NET Core Module talks to ASP.NET Core's.
        host ??= WebLingoWaspServer.UnderIis ? "aspnetcore" : "standalone";
        if (host == "standalone") return ServeStandalone(root, port, schemes, output, error);
        var server = WebLingoWaspServer.Create(root, port, schemes, out var why, out var environment, output);
        if (server is null)
        {
            error.WriteLine(why);
            return WebLingoCommandLine.FileUnreadable;
        }
        // Said once the server listens, as the standalone server's line is, so that a client reading it may connect.
        server.Start();
        output.WriteLine(WebLingoWaspServer.UnderIis
            ? $"WASP serving under IIS ({environment})."
            : $"WASP serving http://localhost:{port}/ ({environment}), on ASP.NET Core's server; Ctrl+C stops it.");
        output.Flush();
        server.WaitForShutdown();
        return WebLingoCommandLine.Success;
#endif
    }

    /// <summary><c>wasp serve</c>: the site served by WebLingo's own HTTP server until Ctrl+C, ANCM shutdown, or the process's end.</summary>
    private static int ServeStandalone(string? root, int port, Dictionary<string, string> schemes, TextWriter output, TextWriter error)
    {
        var underIis = WebLingoWaspServer.UnderIis;
        var stopping = new ManualResetEventSlim();
        Action signalStop = () =>
        {
            try
            {
                stopping.Set();
            }
            catch (ObjectDisposedException)
            {
                // Already stopping or stopped.
            }
        };
        var server = WebLingoWaspStandalone.Create("standalone", root, port, schemes, out var why, out var environment, output,
            onShutdown: signalStop);
        if (server is null)
        {
            stopping.Dispose();
            error.WriteLine(why);
            return WebLingoCommandLine.FileUnreadable;
        }
        try
        {
            server.StartAsync().GetAwaiter().GetResult();
        }
        catch (System.Net.Sockets.SocketException failure)
        {
            stopping.Dispose();
            var listenPort = underIis
                ? Environment.GetEnvironmentVariable("ASPNETCORE_PORT") ?? ""
                : port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            error.WriteLine($"WASP cannot serve on port {listenPort}: {failure.Message}");
            return WebLingoCommandLine.FileUnreadable;
        }
        ConsoleCancelEventHandler cancel = (_, pressed) =>
        {
            pressed.Cancel = true;
            signalStop();
        };
        EventHandler processExit = (_, _) => signalStop();
        try
        {
            Console.CancelKeyPress += cancel;
            AppDomain.CurrentDomain.ProcessExit += processExit;
            output.WriteLine(underIis
                ? $"WASP serving under IIS ({environment})."
                : $"WASP serving http://localhost:{port}/ ({environment}); Ctrl+C stops it.");
            output.Flush();
            stopping.Wait();
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
            AppDomain.CurrentDomain.ProcessExit -= processExit;
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
            stopping.Dispose();
        }
        return WebLingoCommandLine.Success;
    }

    private static WebLingoCommandLineCompilation Compile(WebLingoSourceText page, WebLingoCompilerOptions options, string? root)
    {
        var rootFull = Path.GetFullPath(root ?? Path.GetDirectoryName(Path.GetFullPath(page.Name)) ?? ".");
        options = options with { Resolver = options.Resolver is { } modules ? new FromRoot(modules, rootFull) : null };
        var compiler = new WebLingoTemplateCompiler(options, new WebLingoTemplateFileResolver(page.Name, root));
        var result = new WebLingoCommandLineCompilation(compiler.Compile(page)) { Components = compiler.Components };
        return result with
        {
            Locate = compiler.Sources.Locate, TextOf = compiler.Sources.TextOf
        };
    }

    /// <summary>
    /// The modules a page imports, as <c>wasp serve</c> finds them (specification, section 6.12): a path starting with
    /// <c>/</c> from the application's root, as an include's is, not from the drive's, so that a page imports the same
    /// files whichever command runs it; any other as a script's import, from the importing file's folder.
    /// </summary>
    private sealed class FromRoot(IWebLingoSourceResolver modules, string root) : IWebLingoSourceResolver
    {
        public bool TryResolve(string importer, string path, out string name, out string source, out string? error) =>
            path.StartsWith('/')
                ? modules.TryResolve(Path.Combine(root, "index.wasp"), "./" + path.TrimStart('/'), out name, out source, out error)
                : modules.TryResolve(importer, path, out name, out source, out error);
    }
}
