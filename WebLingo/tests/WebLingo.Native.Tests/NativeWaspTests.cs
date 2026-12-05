using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace WebLingo.Native.Tests;

/// <summary>
/// End-to-end native verification tests for Phase 2.3: <c>weblingow.exe</c> (Windows GUI subsystem)
/// and <c>wasp.exe</c> (template run/check, Standalone HTTP server, and FastCGI server over TCP).
/// </summary>
public sealed class NativeWaspTests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string NativeDir = Path.Combine(RepoRoot, "WebLingo", "publish", "native");
    private static readonly string NativeWeBlingoW = Path.Combine(NativeDir, "weblingow.exe");
    private static readonly string NativeWaspExe = Path.Combine(NativeDir, "wasp.exe");
    private static readonly string DotNetWaspExe = Path.Combine(AppContext.BaseDirectory, "wasp.exe");
    private static readonly string Example1Root = Path.Combine(NativeTestEnvironment.ExamplesWaspDir, "example1");

    [NativeBinariesFact]
    public void NativeWindowedCliHasWindowsSubsystemAndRuns()
    {
        Assert.True(File.Exists(NativeWeBlingoW), $"Native weblingow.exe not found at '{NativeWeBlingoW}'.");
        byte[] pe = File.ReadAllBytes(NativeWeBlingoW);
        int peOffset = BitConverter.ToInt32(pe, 0x3C);
        ushort subsystem = BitConverter.ToUInt16(pe, peOffset + 24 + 68);
        Assert.Equal(2, subsystem); // IMAGE_SUBSYSTEM_WINDOWS_GUI

        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingow-native-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var script = Path.Combine(tempDir, "write_out.wlg");
            var outFile = Path.Combine(tempDir, "result.txt");
            File.WriteAllText(script, """
                import fs from "std:fs";
                fs.writeText("result.txt", "windowed-ok:42");
                """);
            var run = RunProcess(NativeWeBlingoW, ["run", script], tempDir);
            Assert.True(run.ExitCode == 0, $"weblingow exit {run.ExitCode}\nSTDOUT:\n{run.StdOut}\nSTDERR:\n{run.StdErr}");
            Assert.True(File.Exists(outFile), "weblingow.exe did not create result.txt.");
            Assert.Equal("windowed-ok:42", File.ReadAllText(outFile));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeWaspCliVersionCheckAndRunMatchDotNet()
    {
        Assert.True(File.Exists(NativeWaspExe), $"Native wasp.exe not found at '{NativeWaspExe}'.");
        Assert.True(Directory.Exists(Example1Root), $"Examples.wasp\\example1 not found at '{Example1Root}'.");

        var version = RunProcess(NativeWaspExe, ["--version"], RepoRoot);
        Assert.True(version.ExitCode == 0, $"wasp --version exit {version.ExitCode}: {version.StdErr}");
        Assert.StartsWith("WASP 0.26", version.StdOut, StringComparison.Ordinal);

        foreach (var page in new[] { "index.wasp", "about.wasp", "brewing.wasp", Path.Combine("teas", "index.wasp") })
        {
            var fullPage = Path.Combine(Example1Root, page);
            var nativeCheck = RunProcess(NativeWaspExe, ["check", "--root", Example1Root, fullPage], Example1Root);
            Assert.True(nativeCheck.ExitCode == 0, $"native wasp check {page} failed: {nativeCheck.StdErr}");

            var nativeRun = RunProcess(NativeWaspExe, ["run", "--root", Example1Root, fullPage], Example1Root);
            var dotnetRun = RunProcess(DotNetWaspExe, ["run", "--root", Example1Root, fullPage], Example1Root);
            Assert.True(dotnetRun.ExitCode == 0, $"dotnet wasp run {page} failed: {dotnetRun.StdErr}");
            Assert.True(nativeRun.ExitCode == 0, $"native wasp run {page} failed: {nativeRun.StdErr}");
            // Normalize YYYY-MM-DD HH:MM timestamps so a minute rollover between the two runs does not flake.
            string normDotNet = System.Text.RegularExpressions.Regex.Replace(dotnetRun.StdOut, @"\d{4}-\d{2}-\d{2} \d{2}:\d{2}", "<TIME>");
            string normNative = System.Text.RegularExpressions.Regex.Replace(nativeRun.StdOut, @"\d{4}-\d{2}-\d{2} \d{2}:\d{2}", "<TIME>");
            Assert.Equal(normDotNet, normNative);
        }
    }

    [NativeBinariesFact]
    public async Task NativeWaspServeStandaloneServesExample1AndDynamicSite()
    {
        Assert.True(File.Exists(NativeWaspExe), $"Native wasp.exe not found at '{NativeWaspExe}'.");
        Assert.True(Directory.Exists(Example1Root), $"Examples.wasp\\example1 not found at '{Example1Root}'.");

        int port = FindFreePort();
        using var server = StartServer(NativeWaspExe, ["serve", "--root", Example1Root, "--port", port.ToString()], Example1Root, out var readyLine);
        try
        {
            Assert.Contains($"http://localhost:{port}/", readyLine, StringComparison.Ordinal);

            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(15) };

            using (var home = await http.GetAsync("/"))
            {
                Assert.Equal(HttpStatusCode.OK, home.StatusCode);
                Assert.Equal("text/html", home.Content.Headers.ContentType?.MediaType);
                Assert.Contains("nosniff", home.Headers.GetValues("X-Content-Type-Options").First());
                string html = await home.Content.ReadAsStringAsync();
                Assert.Contains("<!doctype html>", html, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Sencha", html, StringComparison.Ordinal);
            }

            using (var teas = await http.GetAsync("/teas/"))
            {
                Assert.Equal(HttpStatusCode.OK, teas.StatusCode);
                string html = await teas.Content.ReadAsStringAsync();
                Assert.Contains("Sencha", html, StringComparison.Ordinal);
            }

            using (var css = await http.GetAsync("/css/site.css"))
            {
                Assert.Equal(HttpStatusCode.OK, css.StatusCode);
                Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);
                string body = await css.Content.ReadAsStringAsync();
                Assert.True(body.Length > 50);
            }

            using (var missing = await http.GetAsync("/does-not-exist"))
            {
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            }
        }
        finally
        {
            KillProcess(server);
        }

        // Dynamic site test: POST form + memory session cookie round-trip + JSON API
        var tempSite = Path.Combine(Path.GetTempPath(), $"wasp-native-dyn-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempSite);
        try
        {
            File.WriteAllText(Path.Combine(tempSite, "wasp.config"), """{ "mode": "development" }""");
            File.WriteAllText(Path.Combine(tempSite, "set.wasp"), """
                <%
                param request;
                param response;
                var form = await request.form();
                request.session["user"] = form["name"];
                response.status = 201;
                %>saved:<%= form["name"] %>
                """);
            File.WriteAllText(Path.Combine(tempSite, "who.wasp"), """
                <% param request; %>who:<%= request.session["user"] ?? "none" %>
                """);
            Directory.CreateDirectory(Path.Combine(tempSite, "api"));
            File.WriteAllText(Path.Combine(tempSite, "api", "echo.wlg"), """
                import { Json } from "std:json";
                export function get(request, response) {
                    response.headers["Content-Type"] = "application/json; charset=utf-8";
                    response.write(Json.stringify({ method: request.method, q: request.query?["k"] ?? "" }));
                }
                """);

            int dynPort = FindFreePort();
            using var dynServer = StartServer(NativeWaspExe, ["serve", "--root", tempSite, "--port", dynPort.ToString()], tempSite, out var dynReady);
            try
            {
                Assert.Contains($"http://localhost:{dynPort}/", dynReady, StringComparison.Ordinal);
                var cookies = new CookieContainer();
                using var handler = new HttpClientHandler { CookieContainer = cookies };
                using var http = new HttpClient(handler) { BaseAddress = new Uri($"http://127.0.0.1:{dynPort}"), Timeout = TimeSpan.FromSeconds(15) };

                using (var post = await http.PostAsync("/set", new FormUrlEncodedContent([new KeyValuePair<string, string>("name", "Alice")])))
                {
                    string body = await post.Content.ReadAsStringAsync();
                    Assert.True(post.StatusCode == HttpStatusCode.Created, $"Expected 201, got {post.StatusCode}:\n{body}");
                    Assert.Equal("saved:Alice", body.Trim());
                }

                using (var who = await http.GetAsync("/who"))
                {
                    Assert.Equal(HttpStatusCode.OK, who.StatusCode);
                    Assert.Equal("who:Alice", (await who.Content.ReadAsStringAsync()).Trim());
                }

                using (var api = await http.GetAsync("/api/echo?k=hello"))
                {
                    string json = await api.Content.ReadAsStringAsync();
                    Assert.True(api.StatusCode == HttpStatusCode.OK, $"Expected 200, got {api.StatusCode}:\n{json}");
                    Assert.Equal("application/json", api.Content.Headers.ContentType?.MediaType);
                    Assert.Contains("\"method\":\"GET\"", json, StringComparison.Ordinal);
                    Assert.Contains("\"q\":\"hello\"", json, StringComparison.Ordinal);
                }
            }
            finally
            {
                KillProcess(dynServer);
            }
        }
        finally
        {
            try { Directory.Delete(tempSite, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public async Task NativeWaspFastCgiServesExample1OverTcp()
    {
        Assert.True(File.Exists(NativeWaspExe), $"Native wasp.exe not found at '{NativeWaspExe}'.");
        Assert.True(Directory.Exists(Example1Root), $"Examples.wasp\\example1 not found at '{Example1Root}'.");

        int port = FindFreePort();
        using var server = StartServer(NativeWaspExe, ["fastcgi", "--root", Example1Root, "--port", port.ToString()], Example1Root, out var readyLine);
        try
        {
            Assert.Contains($"127.0.0.1:{port}", readyLine, StringComparison.Ordinal);

            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            using var stream = tcp.GetStream();

            var parameters = new Dictionary<string, string>
            {
                ["REQUEST_METHOD"] = "GET",
                ["REQUEST_URI"] = "/",
                ["QUERY_STRING"] = "",
                ["SCRIPT_NAME"] = "/",
                ["SERVER_NAME"] = "localhost",
                ["SERVER_PROTOCOL"] = "HTTP/1.1",
                ["REMOTE_ADDR"] = "127.0.0.1"
            };

            // FCGI_BEGIN_REQUEST (type 1): role=FCGI_RESPONDER (1), flags=0
            await WriteFcgiRecordAsync(stream, 1, 1, [0, 1, 0, 0, 0, 0, 0, 0]);
            await WriteFcgiRecordAsync(stream, 4, 1, EncodeFcgiParams(parameters));
            await WriteFcgiRecordAsync(stream, 4, 1, []);
            await WriteFcgiRecordAsync(stream, 5, 1, []);

            var stdout = new MemoryStream();
            bool gotEnd = false;
            while (!gotEnd)
            {
                var (type, _, content) = await ReadFcgiRecordAsync(stream);
                if (type == 6) stdout.Write(content, 0, content.Length); // FCGI_STDOUT
                else if (type == 3) gotEnd = true; // FCGI_END_REQUEST
            }

            string response = Encoding.UTF8.GetString(stdout.ToArray());
            int split = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            Assert.True(split > 0, $"FastCGI response missing header/body split:\n{response}");
            string head = response[..split];
            string body = response[(split + 4)..];
            Assert.Contains("Status: 200 OK", head, StringComparison.Ordinal);
            Assert.Contains("Content-Type: text/html; charset=utf-8", head, StringComparison.Ordinal);
            Assert.Contains("<!doctype html>", body, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Sencha", body, StringComparison.Ordinal);
        }
        finally
        {
            KillProcess(server);
        }
    }

    private static byte[] EncodeFcgiParams(Dictionary<string, string> parameters)
    {
        using var ms = new MemoryStream();
        foreach (var (k, v) in parameters)
        {
            byte[] kb = Encoding.UTF8.GetBytes(k);
            byte[] vb = Encoding.UTF8.GetBytes(v);
            WriteFcgiLength(ms, kb.Length);
            WriteFcgiLength(ms, vb.Length);
            ms.Write(kb);
            ms.Write(vb);
        }
        return ms.ToArray();
    }

    private static void WriteFcgiLength(Stream s, int len)
    {
        if (len < 128) { s.WriteByte((byte)len); return; }
        uint v = (uint)len | 0x80000000u;
        s.WriteByte((byte)(v >> 24));
        s.WriteByte((byte)(v >> 16));
        s.WriteByte((byte)(v >> 8));
        s.WriteByte((byte)v);
    }

    private static async Task WriteFcgiRecordAsync(Stream s, byte type, ushort requestId, byte[] content)
    {
        byte[] header = [1, type, (byte)(requestId >> 8), (byte)requestId, (byte)(content.Length >> 8), (byte)content.Length, 0, 0];
        await s.WriteAsync(header);
        if (content.Length > 0) await s.WriteAsync(content);
        await s.FlushAsync();
    }

    private static async Task<(byte Type, ushort RequestId, byte[] Content)> ReadFcgiRecordAsync(Stream s)
    {
        byte[] header = new byte[8];
        await s.ReadExactlyAsync(header);
        byte type = header[1];
        ushort id = (ushort)((header[2] << 8) | header[3]);
        int len = (header[4] << 8) | header[5];
        int pad = header[6];
        byte[] content = len > 0 ? new byte[len] : [];
        if (len > 0) await s.ReadExactlyAsync(content);
        if (pad > 0)
        {
            byte[] skip = new byte[pad];
            await s.ReadExactlyAsync(skip);
        }
        return (type, id, content);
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
