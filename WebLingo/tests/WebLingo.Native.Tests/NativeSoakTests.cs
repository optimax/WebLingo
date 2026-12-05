using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace WebLingo.Native.Tests;

/// <summary>
/// Multi-thousand-request memory soak tests for Phase 3.2, verifying that native <c>-O2</c> <c>wasp.exe</c>
/// serves sustained HTTP (SQLite + layouts + components + static assets) and FastCGI traffic with bounded
/// private memory growth.
/// </summary>
public sealed class NativeSoakTests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string NativeDir = Path.Combine(RepoRoot, "WebLingo", "publish", "native");
    private static readonly string NativeWebLingo = Path.Combine(NativeDir, "weblingo.exe");
    private static readonly string NativeWasp = Path.Combine(NativeDir, "wasp.exe");
    private static readonly string Example2Dir = Path.Combine(NativeTestEnvironment.ExamplesWaspDir, "example2");

    [NativeBinariesFact]
    public async Task NativeWaspHttpSoakIsMemoryBounded()
    {
        Assert.True(File.Exists(NativeWasp), $"Native wasp.exe not found at '{NativeWasp}'.");
        Assert.True(File.Exists(NativeWebLingo), $"Native weblingo.exe not found at '{NativeWebLingo}'.");
        Assert.True(Directory.Exists(Example2Dir), $"Examples.wasp\\example2 not found at '{Example2Dir}'.");

        var tempBase = Path.Combine(Path.GetTempPath(), $"wasp-http-soak-{Guid.NewGuid():N}");
        CopyDirectory(Example2Dir, tempBase);
        try
        {
            var setupScript = Path.Combine(tempBase, "database", "setup.wlg");
            var setup = RunProcess(NativeWebLingo, ["run", setupScript], tempBase);
            Assert.True(setup.ExitCode == 0, $"example2 setup failed (exit {setup.ExitCode}):\n{setup.StdOut}\n{setup.StdErr}");

            var siteDir = Path.Combine(tempBase, "site");
            int port = GetFreeTcpPort();
            using var server = StartServer(NativeWasp, ["serve", "--root", siteDir, "--port", port.ToString()], tempBase);
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                await WaitForHttpReady(http, $"http://127.0.0.1:{port}/", server);

                // Warm up page compilation on all workers, SQLite caches, and regex cache for all soaked routes.
                string[] paths = ["/", "/fish", "/css/site.css", "/"];
                const int clients = 4;
                var warmup = new Task[clients];
                for (int c = 0; c < clients; c++)
                {
                    int clientId = c;
                    warmup[c] = Task.Run(async () =>
                    {
                        for (int i = 0; i < 40; i++)
                        {
                            string path = paths[(clientId + i) % paths.Length];
                            using var warm = await http.GetAsync($"http://127.0.0.1:{port}{path}");
                            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
                            _ = await warm.Content.ReadAsStringAsync();
                        }
                    });
                }
                await Task.WhenAll(warmup);

                server.Refresh();
                long memAfterWarmup = server.PrivateMemorySize64;

                // 2,000 requests across 4 concurrent clients (mix of dynamic SQLite pages + static CSS).
                const int perClient = 500;
                var workers = new Task[clients];
                for (int c = 0; c < clients; c++)
                {
                    int clientId = c;
                    workers[c] = Task.Run(async () =>
                    {
                        for (int i = 0; i < perClient; i++)
                        {
                            string path = paths[(clientId + i) % paths.Length];
                            using var resp = await http.GetAsync($"http://127.0.0.1:{port}{path}");
                            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                            string body = await resp.Content.ReadAsStringAsync();
                            Assert.NotEmpty(body);
                        }
                    });
                }
                await Task.WhenAll(workers);

                server.Refresh();
                long memAfterSoak = server.PrivateMemorySize64;
                double deltaMb = (memAfterSoak - memAfterWarmup) / (1024.0 * 1024.0);
                // Pre-audit baseline leaked ~612 MB over 1,900 requests (~322 KB/req on '/' alone).
                // With per-request reclamation and regex caching, 2,000 concurrent requests across '/', '/fish' (14 components),
                // and '/css/site.css' stay well under 100 MB steady-state delta.
                Assert.True(deltaMb < 100.0,
                    $"HTTP soak grew PrivateMemory by {deltaMb:F2} MB ({memAfterWarmup / (1024.0 * 1024.0):F2} MB -> {memAfterSoak / (1024.0 * 1024.0):F2} MB).");
            }
            finally
            {
                StopServer(server);
            }
        }
        finally
        {
            try { Directory.Delete(tempBase, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public async Task NativeWaspFastCgiSoakIsMemoryBounded()
    {
        Assert.True(File.Exists(NativeWasp), $"Native wasp.exe not found at '{NativeWasp}'.");

        var tempSite = Path.Combine(Path.GetTempPath(), $"wasp-fcgi-soak-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempSite);
        try
        {
            File.WriteAllText(Path.Combine(tempSite, "index.wasp"),
                "<% param request; var n = request.query?[\"n\"] ?? \"0\"; %>FastCGI soak #<%= n %>");

            int port = GetFreeTcpPort();
            using var server = StartServer(NativeWasp, ["fastcgi", "--root", tempSite, "--port", port.ToString()], tempSite);
            try
            {
                await WaitForTcpReady(port, server);

                // Warm up 50 requests.
                for (int i = 0; i < 50; i++)
                {
                    string reply = await SendFastCgiGetAsync(port, $"?n={i}");
                    Assert.Contains($"FastCGI soak #{i}", reply);
                }

                server.Refresh();
                long memAfterWarmup = server.PrivateMemorySize64;

                // 500 FastCGI requests.
                for (int i = 0; i < 500; i++)
                {
                    string reply = await SendFastCgiGetAsync(port, $"?n={i}");
                    Assert.Contains("Status: 200 OK", reply);
                    Assert.Contains($"FastCGI soak #{i}", reply);
                }

                server.Refresh();
                long memAfterSoak = server.PrivateMemorySize64;
                double deltaMb = (memAfterSoak - memAfterWarmup) / (1024.0 * 1024.0);
                Assert.True(deltaMb < 25.0,
                    $"FastCGI soak grew PrivateMemory by {deltaMb:F2} MB ({memAfterWarmup / (1024.0 * 1024.0):F2} MB -> {memAfterSoak / (1024.0 * 1024.0):F2} MB).");
            }
            finally
            {
                StopServer(server);
            }
        }
        finally
        {
            try { Directory.Delete(tempSite, recursive: true); } catch { }
        }
    }

    private static async Task<string> SendFastCgiGetAsync(int port, string queryString)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        using var stream = tcp.GetStream();

        var req = new MemoryStream();
        // FCGI_BEGIN_REQUEST (type=1, id=1, role=Responder(1), flags=0)
        WriteFcgiRecord(req, 1, 1, [0, 1, 0, 0, 0, 0, 0, 0]);
        var paramsBuf = new MemoryStream();
        WriteFcgiParam(paramsBuf, "REQUEST_METHOD", "GET");
        WriteFcgiParam(paramsBuf, "REQUEST_URI", "/" + queryString);
        WriteFcgiParam(paramsBuf, "QUERY_STRING", queryString.TrimStart('?'));
        WriteFcgiParam(paramsBuf, "SERVER_NAME", "localhost");
        WriteFcgiParam(paramsBuf, "REMOTE_ADDR", "127.0.0.1");
        WriteFcgiRecord(req, 4, 1, paramsBuf.ToArray()); // FCGI_PARAMS
        WriteFcgiRecord(req, 4, 1, []);                  // FCGI_PARAMS end
        WriteFcgiRecord(req, 5, 1, []);                  // FCGI_STDIN end
        await stream.WriteAsync(req.ToArray());
        await stream.FlushAsync();

        var stdout = new MemoryStream();
        var header = new byte[8];
        while (true)
        {
            int got = await ReadExactAsync(stream, header, 8);
            if (got < 8) break;
            byte type = header[1];
            int contentLen = (header[4] << 8) | header[5];
            int paddingLen = header[6];
            byte[] content = contentLen > 0 ? new byte[contentLen] : [];
            if (contentLen > 0) await ReadExactAsync(stream, content, contentLen);
            if (paddingLen > 0) await ReadExactAsync(stream, new byte[paddingLen], paddingLen);
            if (type == 6 && contentLen > 0) stdout.Write(content, 0, contentLen);
            if (type == 3) break; // FCGI_END_REQUEST
        }
        return Encoding.UTF8.GetString(stdout.ToArray());
    }

    private static async Task<int> ReadExactAsync(Stream s, byte[] buf, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = await s.ReadAsync(buf.AsMemory(total, count - total));
            if (n <= 0) return total;
            total += n;
        }
        return total;
    }

    private static void WriteFcgiRecord(Stream s, byte type, ushort reqId, byte[] content)
    {
        int pad = (8 - (content.Length % 8)) % 8;
        s.WriteByte(1);
        s.WriteByte(type);
        s.WriteByte((byte)(reqId >> 8));
        s.WriteByte((byte)(reqId & 0xFF));
        s.WriteByte((byte)(content.Length >> 8));
        s.WriteByte((byte)(content.Length & 0xFF));
        s.WriteByte((byte)pad);
        s.WriteByte(0);
        if (content.Length > 0) s.Write(content, 0, content.Length);
        for (int i = 0; i < pad; i++) s.WriteByte(0);
    }

    private static void WriteFcgiParam(Stream s, string name, string value)
    {
        byte[] nb = Encoding.ASCII.GetBytes(name);
        byte[] vb = Encoding.ASCII.GetBytes(value);
        s.WriteByte((byte)nb.Length);
        s.WriteByte((byte)vb.Length);
        s.Write(nb, 0, nb.Length);
        s.Write(vb, 0, vb.Length);
    }

    private static Process StartServer(string exe, string[] args, string workingDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var proc = Process.Start(psi)!;
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        return proc;
    }

    private static void StopServer(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(5000);
            }
        }
        catch { }
    }

    private static async Task WaitForHttpReady(HttpClient http, string url, Process server)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            Assert.False(server.HasExited, $"wasp.exe exited prematurely with code {(server.HasExited ? server.ExitCode : -1)}.");
            try
            {
                using var r = await http.GetAsync(url);
                if (r.StatusCode == HttpStatusCode.OK) return;
            }
            catch { }
            await Task.Delay(100);
        }
        Assert.Fail($"Timed out waiting for wasp.exe at {url}.");
    }

    private static async Task WaitForTcpReady(int port, Process server)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            Assert.False(server.HasExited, $"wasp.exe fastcgi exited prematurely with code {(server.HasExited ? server.ExitCode : -1)}.");
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, port);
                return;
            }
            catch { }
            await Task.Delay(100);
        }
        Assert.Fail($"Timed out waiting for wasp.exe fastcgi on port {port}.");
    }

    private static int GetFreeTcpPort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunProcess(string exe, string[] args, string workingDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(30000);
        return (proc.ExitCode, stdout, stderr);
    }

    private static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "implementation.md"))
                && Directory.Exists(Path.Combine(dir.FullName, "WebLingo")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate WebLingo.Native repository root.");
    }
}
