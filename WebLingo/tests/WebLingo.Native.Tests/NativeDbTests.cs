using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace WebLingo.Native.Tests;

/// <summary>
/// End-to-end native verification tests for Phase 3.1 (<c>std:db</c> over native <c>e_sqlite3.dll</c>):
/// parameterized queries, types (decimal/bool/date/blob), row streaming cursors, transactions, <c>wasp sessions create</c>,
/// <c>Examples.wasp\example2</c> (Fish Store), and <c>Examples.wasp\WebLingoForum</c> running on native <c>weblingo.exe</c>
/// and <c>wasp.exe</c>.
/// </summary>
public sealed class NativeDbTests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string NativeDir = Path.Combine(RepoRoot, "WebLingo", "publish", "native");
    private static readonly string NativeWeBlingo = Path.Combine(NativeDir, "weblingo.exe");
    private static readonly string NativeWasp = Path.Combine(NativeDir, "wasp.exe");
    private static readonly string DotNetWeBlingo = Path.Combine(AppContext.BaseDirectory, "weblingo.exe");
    private static readonly string ExamplesWaspRoot = NativeTestEnvironment.ExamplesWaspDir;

    [NativeBinariesFact]
    public void NativeSqliteCursorTypesAndTransactionsMatchDotNet()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-native-db-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var script = Path.Combine(tempDir, "db_check.wlg");
            File.WriteAllText(script, """
                import { writeLn } from "std:console";
                import { Database } from "std:db";
                import { Bytes } from "std:bytes";

                using (var db = await Database.open("sqlite::memory:")) {
                    writeLn($"provider={db.provider}|ver={db.serverVersion.startsWith("3.")}");
                    await db.execute("CREATE TABLE Items (Id INTEGER PRIMARY KEY, Name TEXT, Price DECIMAL(10,2), Active BOOL, Data BLOB)");
                    await db.transaction(async () => {
                        await db.execute("INSERT INTO Items (Name, Price, Active, Data) VALUES (@n, @p, @a, @d)",
                            { n: "Widget", p: 19.95m, a: true, d: Bytes.from("abc") });
                        await db.execute("INSERT INTO Items (Name, Price, Active, Data) VALUES (@n, @p, @a, @d)",
                            { n: "Gadget", p: 5.50m, a: false, d: Bytes.from("xyz") });
                    });

                    var count = 0;
                    using (var cursor = await db.rows("SELECT Name, Price, Active, Data FROM Items ORDER BY Id")) {
                        var row = await cursor.next();
                        while (row != null) {
                            writeLn($"{row["Name"]}|{row["Price"]:F2}|{row["Active"]}|{row["Data"].text()}");
                            count++;
                            row = await cursor.next();
                        }
                    }
                    writeLn($"streamed={count}");
                }
                """);

            var native = RunProcess(NativeWeBlingo, ["run", script], tempDir);
            var dotnet = RunProcess(DotNetWeBlingo, ["run", script], tempDir);

            Assert.True(dotnet.ExitCode == 0, $"dotnet exit {dotnet.ExitCode}\nSTDOUT:\n{dotnet.StdOut}\nSTDERR:\n{dotnet.StdErr}");
            Assert.True(native.ExitCode == 0, $"native exit {native.ExitCode}\nSTDOUT:\n{native.StdOut}\nSTDERR:\n{native.StdErr}");
            Assert.Equal(dotnet.StdOut, native.StdOut);
            Assert.Contains("Widget|19.95|true|abc", native.StdOut, StringComparison.Ordinal);
            Assert.Contains("Gadget|5.50|false|xyz", native.StdOut, StringComparison.Ordinal);
            Assert.Contains("streamed=2", native.StdOut, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeWaspSessionsCreateWorksOnSqlite()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"wasp-native-sessions-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "wasp.config"), """
                {
                    "databases": { "main": "sqlite:sessions.db" },
                    "sessions": { "store": "database", "database": "main", "table": "wasp_sessions" }
                }
                """);

            var create = RunProcess(NativeWasp, ["sessions", "create", "--root", tempDir], tempDir);
            Assert.True(create.ExitCode == 0, $"wasp sessions create failed ({create.ExitCode}):\n{create.StdOut}\n{create.StdErr}");
            Assert.Contains("made the table of sessions 'wasp_sessions'", create.StdOut, StringComparison.Ordinal);

            var again = RunProcess(NativeWasp, ["sessions", "create", "--root", tempDir], tempDir);
            Assert.True(again.ExitCode == 0, $"wasp sessions create (2nd) failed ({again.ExitCode}):\n{again.StdOut}\n{again.StdErr}");
            Assert.Contains("already", again.StdOut, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public async Task NativeWaspServesExample2FishStoreOnSqlite()
    {
        var srcExample2 = Path.Combine(ExamplesWaspRoot, "example2");
        Assert.True(Directory.Exists(srcExample2), $"Examples.wasp\\example2 not found at '{srcExample2}'.");

        var tempDir = Path.Combine(Path.GetTempPath(), $"wasp-native-example2-{Guid.NewGuid():N}");
        CopyDirectory(srcExample2, tempDir);
        try
        {
            var dbDir = Path.Combine(tempDir, "database");
            var setup = RunProcess(NativeWeBlingo, ["run", Path.Combine(dbDir, "setup.wlg")], dbDir);
            Assert.True(setup.ExitCode == 0, $"example2 setup.wlg failed ({setup.ExitCode}):\n{setup.StdOut}\n{setup.StdErr}");

            var siteDir = Path.Combine(tempDir, "site");
            int port = FindFreePort();
            using var server = StartServer(NativeWasp, ["serve", "--root", siteDir, "--port", port.ToString()], siteDir, out var ready);
            try
            {
                Assert.Contains($"http://localhost:{port}/", ready, StringComparison.Ordinal);
                using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(15) };

                using (var home = await http.GetAsync("/"))
                {
                    string html = await home.Content.ReadAsStringAsync();
                    Assert.True(home.StatusCode == HttpStatusCode.OK, $"example2 GET / -> {home.StatusCode}:\n{html}");
                    Assert.Contains("Fish from rivers and reefs.", html, StringComparison.Ordinal);
                }

                using (var fish = await http.GetAsync("/fish/"))
                {
                    string html = await fish.Content.ReadAsStringAsync();
                    Assert.True(fish.StatusCode == HttpStatusCode.OK, $"example2 GET /fish/ -> {fish.StatusCode}:\n{html}");
                    Assert.Contains("Neon tetra", html, StringComparison.Ordinal);
                }

                using (var api = await http.GetAsync("/api/fish"))
                {
                    string json = await api.Content.ReadAsStringAsync();
                    Assert.True(api.StatusCode == HttpStatusCode.OK, $"example2 GET /api/fish -> {api.StatusCode}:\n{json}");
                    Assert.Contains("neon-tetra", json, StringComparison.Ordinal);
                }
            }
            finally
            {
                KillProcess(server);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public async Task NativeWaspServesWebLingoForumOnSqlite()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"wasp-native-forum-{Guid.NewGuid():N}");
        foreach (var name in new[] { "WebLingoForum.Base", "WebLingoForum", "WebLingoForum2" })
        {
            var src = Path.Combine(ExamplesWaspRoot, name);
            Assert.True(Directory.Exists(src), $"Examples.wasp\\{name} not found at '{src}'.");
            CopyDirectory(src, Path.Combine(tempDir, name));
        }
        try
        {
            foreach (var (name, expectedTitle, expectedMarker) in new[]
            {
                ("WebLingoForum", "<title>Boards · WASP Forum</title>", "<table class=\"list\">"),
                ("WebLingoForum2", "<title>Discussions · Web Lingo Forum 2</title>", "<div class=\"f2-board-grid\">")
            })
            {
                var forumDir = Path.Combine(tempDir, name);
                var setupDir = Path.Combine(forumDir, "setup");
                var setup = RunProcess(NativeWeBlingo, ["run", Path.Combine(setupDir, "setup.wlg"), "name=Admin", "email=admin@example.com", "password=SecretPassword123!"], setupDir);
                Assert.True(setup.ExitCode == 0, $"{name} setup.wlg failed ({setup.ExitCode}):\n{setup.StdOut}\n{setup.StdErr}");

                var siteDir = Path.Combine(forumDir, "site");
                int port = FindFreePort();
                using var server = StartServer(NativeWasp, ["serve", "--root", siteDir, "--port", port.ToString()], siteDir, out var ready);
                try
                {
                    Assert.Contains($"http://localhost:{port}/", ready, StringComparison.Ordinal);
                    using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(15) };

                    using var home = await http.GetAsync("/");
                    string html = await home.Content.ReadAsStringAsync();
                    Assert.True(home.StatusCode == HttpStatusCode.OK, $"{name} GET / -> {home.StatusCode}:\n{html}");
                    Assert.Contains("<!doctype html>", html, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains(expectedTitle, html, StringComparison.Ordinal);
                    Assert.Contains(expectedMarker, html, StringComparison.Ordinal);
                }
                finally
                {
                    KillProcess(server);
                }
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            var ext = Path.GetExtension(file);
            if (ext.Equals(".db", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".db-wal", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".db-shm", StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var dir in Directory.GetDirectories(source))
        {
            var name = Path.GetFileName(dir);
            if (name.Equals("bin", StringComparison.OrdinalIgnoreCase) || name.Equals("obj", StringComparison.OrdinalIgnoreCase)) continue;
            CopyDirectory(dir, Path.Combine(destination, name));
        }
    }

    private static int FindFreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static Process StartServer(string exe, string[] args, string workingDirectory, out string readyLine)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start '{exe}'.");
        var errBuf = new StringBuilder();
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (errBuf) errBuf.AppendLine(e.Data); };
        process.BeginErrorReadLine();
        var readLine = process.StandardOutput.ReadLineAsync();
        if (!readLine.Wait(TimeSpan.FromSeconds(15)))
        {
            KillProcess(process);
            throw new TimeoutException($"Server '{exe} {string.Join(' ', args)}' did not print ready line within 15s.\nSTDERR:\n{errBuf}");
        }
        readyLine = readLine.Result ?? "";
        if (string.IsNullOrEmpty(readyLine))
        {
            process.WaitForExit(3000);
            throw new InvalidOperationException($"Server exited early (code {(process.HasExited ? process.ExitCode : -1)}).\nSTDERR:\n{errBuf}");
        }
        return process;
    }

    private static void KillProcess(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        try { process.WaitForExit(3000); } catch { }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunProcess(string fileName, string[] args, string workingDirectory)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start '{fileName}'.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(30_000), $"Process timed out: {fileName} {string.Join(' ', args)}");
        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WebLingo", "WebLingo.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate WebLingo.Native repository root.");
    }
}
