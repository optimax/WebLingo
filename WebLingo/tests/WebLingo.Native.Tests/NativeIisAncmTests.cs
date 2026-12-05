using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using WebLingo.Hosting;
using WebLingo.Hosting.DotNet;
using WebLingo.Hosting.Standalone;
using WebLingo.Wasp.Cli;
using Xunit;

namespace WebLingo.Native.Tests;

/// <summary>
/// End-to-end tests for IIS <c>AspNetCoreModuleV2</c> (<c>hostingModel="outofprocess"</c>) hosting
/// on WebLingo's own standalone HTTP/1.1 server: both in-process / CLR <c>wasp serve --host standalone</c>
/// and native <c>wasp.exe serve</c>.
/// </summary>
public sealed class NativeIisAncmTests
{
    private static readonly string DotNetWaspExe = Path.Combine(
        AppContext.BaseDirectory,
        OperatingSystem.IsWindows() ? "wasp.exe" : "wasp");

    [Fact]
    public void PathBaseNormalizationAndStrippingRespectSegmentBoundaries()
    {
        Assert.Null(WebLingoIisAncmOptions.NormalizePathBase(null));
        Assert.Null(WebLingoIisAncmOptions.NormalizePathBase(""));
        Assert.Null(WebLingoIisAncmOptions.NormalizePathBase("/"));
        Assert.Null(WebLingoIisAncmOptions.NormalizePathBase("///"));
        Assert.Equal("/subapp", WebLingoIisAncmOptions.NormalizePathBase("/subapp"));
        Assert.Equal("/subapp", WebLingoIisAncmOptions.NormalizePathBase("/subapp/"));
        Assert.Equal("/subapp", WebLingoIisAncmOptions.NormalizePathBase("subapp"));
        Assert.Equal("/a/b", WebLingoIisAncmOptions.NormalizePathBase("/a/b/"));

        Assert.Equal("/", WebLingoIisAncmOptions.StripPathBase("/subapp", "/subapp"));
        Assert.Equal("/", WebLingoIisAncmOptions.StripPathBase("/subapp/", "/subapp"));
        Assert.Equal("/hello.wasp", WebLingoIisAncmOptions.StripPathBase("/subapp/hello.wasp", "/subapp"));
        Assert.Equal("/hello.wasp", WebLingoIisAncmOptions.StripPathBase("/SUBAPP/hello.wasp", "/subapp"));
        Assert.Equal("/subapp2/hello.wasp", WebLingoIisAncmOptions.StripPathBase("/subapp2/hello.wasp", "/subapp"));
        Assert.Equal("/other", WebLingoIisAncmOptions.StripPathBase("/other", "/subapp"));
        Assert.Equal("/hello.wasp", WebLingoIisAncmOptions.StripPathBase("/hello.wasp", null));
    }

    [Fact]
    public async Task InProcessHttpServerEnforcesAncmTokenPathBaseForwardingAndShutdown()
    {
        var site = CreateTempAncmSite();
        try
        {
            var application = WebLingoWaspServer.Load(site, new Dictionary<string, string>(), WebLingoMode.Production,
                null, out _, out var mode, out var error);
            Assert.True(application is not null, error);
            Assert.Equal(WebLingoMode.Production, mode);

            using var workers = new WebLingoWorkerPool(2);
            using var stop = new CancellationTokenSource();
            using var listener = WebLingoHttpServer.Listen(IPAddress.Loopback, 0);
            int port = ((IPEndPoint)listener.LocalEndPoint!).Port;
            var shutdownCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            const string token = "ancm-secret-Token-123";

            var server = new WebLingoHttpServer(application!, workers)
            {
                IisAncm = new WebLingoIisAncmOptions
                {
                    Token = token,
                    PathBase = "/subapp/",
                    TrustForwardedHeaders = true,
                    OnShutdown = () => shutdownCalled.TrySetResult()
                }
            };
            var serving = server.ServeAsync(listener, stop.Token);

            try
            {
                using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(15) };

                // 1. Missing token -> 400 Bad Request, Content-Length: 0, page NOT executed
                using (var noToken = await http.GetAsync("/subapp/hit"))
                {
                    Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
                    Assert.Equal(0, noToken.Content.Headers.ContentLength);
                    Assert.Equal("", await noToken.Content.ReadAsStringAsync());
                }

                // 2. Wrong token (and wrong case: ordinal exact match) -> 400 Bad Request, page NOT executed
                using (var wrongCase = new HttpRequestMessage(HttpMethod.Get, "/subapp/hit"))
                {
                    wrongCase.Headers.Add("MS-ASPNETCORE-TOKEN", token.ToLowerInvariant());
                    using var resp = await http.SendAsync(wrongCase);
                    Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
                    Assert.Equal(0, resp.Content.Headers.ContentLength);
                }

                // 3. Duplicate token header -> 400 Bad Request, page NOT executed
                using (var dupToken = new HttpRequestMessage(HttpMethod.Get, "/subapp/hit"))
                {
                    dupToken.Headers.Add("MS-ASPNETCORE-TOKEN", [token, token]);
                    using var resp = await http.SendAsync(dupToken);
                    Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
                }

                // Confirm none of the rejected requests invoked the WebLingo application: first valid hit returns 1.
                using (var validHit = new HttpRequestMessage(HttpMethod.Get, "/subapp/hit"))
                {
                    validHit.Headers.Add("MS-ASPNETCORE-TOKEN", token);
                    using var resp = await http.SendAsync(validHit);
                    Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                    Assert.Equal("hits:1", (await resp.Content.ReadAsStringAsync()).Trim());
                }

                // 4. Unauthenticated shutdown -> 400 Bad Request, shutdown NOT invoked
                using (var badShutdown = new HttpRequestMessage(HttpMethod.Post, "/iisintegration"))
                {
                    badShutdown.Headers.Add("MS-ASPNETCORE-EVENT", "shutdown");
                    using var resp = await http.SendAsync(badShutdown);
                    Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
                    Assert.False(shutdownCalled.Task.IsCompleted);
                }

                // 5. Valid token + forwarded headers on /subapp/ -> path="/", scheme="https", clientAddress="203.0.113.42"
                using (var req = new HttpRequestMessage(HttpMethod.Get, "/subapp/"))
                {
                    req.Headers.Add("MS-ASPNETCORE-TOKEN", token);
                    req.Headers.Add("X-Forwarded-Proto", "https");
                    req.Headers.Add("X-Forwarded-For", "203.0.113.42:54321");
                    using var resp = await http.SendAsync(req);
                    Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                    Assert.Equal("index|/|https|203.0.113.42", (await resp.Content.ReadAsStringAsync()).Trim());
                }

                // 6. Exact path base /subapp without trailing slash -> path="/"
                using (var req = new HttpRequestMessage(HttpMethod.Get, "/subapp"))
                {
                    req.Headers.Add("MS-ASPNETCORE-TOKEN", token);
                    req.Headers.Add("X-Forwarded-Proto", "https");
                    using var resp = await http.SendAsync(req);
                    Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                    Assert.Equal("index|/|https|127.0.0.1", (await resp.Content.ReadAsStringAsync()).Trim());
                }

                // 7. Sub-page /subapp/hello -> path="/hello"
                using (var req = new HttpRequestMessage(HttpMethod.Get, "/subapp/hello"))
                {
                    req.Headers.Add("MS-ASPNETCORE-TOKEN", token);
                    req.Headers.Add("X-Forwarded-Proto", "https");
                    req.Headers.Add("X-Forwarded-For", "203.0.113.42");
                    using var resp = await http.SendAsync(req);
                    Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                    Assert.Equal("hello|/hello|https|203.0.113.42", (await resp.Content.ReadAsStringAsync()).Trim());
                }

                // 8. Non-matching prefix /subapp2/hello -> NOT stripped -> 404
                using (var req = new HttpRequestMessage(HttpMethod.Get, "/subapp2/hello"))
                {
                    req.Headers.Add("MS-ASPNETCORE-TOKEN", token);
                    using var resp = await http.SendAsync(req);
                    Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
                }

                // 9. POST /iisintegration with valid token but no MS-ASPNETCORE-EVENT: shutdown -> does NOT trigger shutdown
                using (var noEvent = new HttpRequestMessage(HttpMethod.Post, "/iisintegration"))
                {
                    noEvent.Headers.Add("MS-ASPNETCORE-TOKEN", token);
                    using var resp = await http.SendAsync(noEvent);
                    Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
                    Assert.False(shutdownCalled.Task.IsCompleted);
                }

                // 10. POST /iisintegration with valid token + MS-ASPNETCORE-EVENT: Shutdown -> 202 Accepted and callback fired
                using (var shutdown = new HttpRequestMessage(HttpMethod.Post, "/iisintegration"))
                {
                    shutdown.Headers.Add("MS-ASPNETCORE-TOKEN", token);
                    shutdown.Headers.Add("MS-ASPNETCORE-EVENT", "Shutdown");
                    using var resp = await http.SendAsync(shutdown);
                    Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
                    Assert.Equal(0, resp.Content.Headers.ContentLength);
                }

                await shutdownCalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                await stop.CancelAsync();
                listener.Dispose();
                await serving;
            }
        }
        finally
        {
            TryDeleteDir(site);
        }
    }

    [Fact]
    public async Task InProcessHttpServerHonorsCustomShutdownPath()
    {
        var site = CreateTempAncmSite();
        try
        {
            var application = WebLingoWaspServer.Load(site, new Dictionary<string, string>(), WebLingoMode.Production,
                null, out _, out _, out var error);
            Assert.True(application is not null, error);

            using var workers = new WebLingoWorkerPool(2);
            using var stop = new CancellationTokenSource();
            using var listener = WebLingoHttpServer.Listen(IPAddress.Loopback, 0);
            int port = ((IPEndPoint)listener.LocalEndPoint!).Port;
            var shutdownCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            const string token = "custom-shutdown-token";

            var server = new WebLingoHttpServer(application!, workers)
            {
                IisAncm = new WebLingoIisAncmOptions
                {
                    Token = token,
                    ShutdownPath = "/custom-ancm-shutdown",
                    OnShutdown = () => shutdownCalled.TrySetResult()
                }
            };
            var serving = server.ServeAsync(listener, stop.Token);

            try
            {
                using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(15) };

                // Default /iisintegration is NOT the shutdown path when overridden
                using (var wrongPath = new HttpRequestMessage(HttpMethod.Post, "/iisintegration"))
                {
                    wrongPath.Headers.Add("MS-ASPNETCORE-TOKEN", token);
                    wrongPath.Headers.Add("MS-ASPNETCORE-EVENT", "shutdown");
                    using var resp = await http.SendAsync(wrongPath);
                    Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
                    Assert.False(shutdownCalled.Task.IsCompleted);
                }

                // Custom shutdown path returns 202 Accepted and fires callback
                using (var custom = new HttpRequestMessage(HttpMethod.Post, "/custom-ancm-shutdown"))
                {
                    custom.Headers.Add("MS-ASPNETCORE-TOKEN", token);
                    custom.Headers.Add("MS-ASPNETCORE-EVENT", "shutdown");
                    using var resp = await http.SendAsync(custom);
                    Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
                }

                await shutdownCalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                await stop.CancelAsync();
                listener.Dispose();
                await serving;
            }
        }
        finally
        {
            TryDeleteDir(site);
        }
    }

    [Fact]
    public Task ClrWaspServeStandaloneRunsUnderSimulatedIisAncm() =>
        RunEndToEndAncmScenarioAsync(DotNetWaspExe, ["serve", "--host", "standalone"]);

    [NativeBinariesFact]
    public Task NativeWaspServeRunsUnderSimulatedIisAncm() =>
        RunEndToEndAncmScenarioAsync(NativeTestEnvironment.NativeWaspExe, ["serve"]);

    [NativeBinariesFact]
    public async Task NativeWaspServeUnderIisRejectsInvalidPortCleanly()
    {
        var site = CreateTempAncmSite();
        try
        {
            var env = new Dictionary<string, string>
            {
                ["ASPNETCORE_PORT"] = "not-a-port",
                ["ASPNETCORE_TOKEN"] = "tok",
                ["ASPNETCORE_IIS_PHYSICAL_PATH"] = "/LM/W3SVC/2/ROOT"
            };
            var (exitCode, _, stderr) = await RunToCompletionAsync(NativeTestEnvironment.NativeWaspExe, ["serve"], site, env);
            Assert.NotEqual(0, exitCode);
            Assert.Contains("ASPNETCORE_PORT", stderr, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDir(site);
        }
    }

    private static async Task RunEndToEndAncmScenarioAsync(string waspExe, string[] args)
    {
        Assert.True(File.Exists(waspExe), $"wasp executable not found at '{waspExe}'.");
        var site = CreateTempAncmSite();
        try
        {
            int port = FindFreePort();
            const string token = "iis-ancm-e2e-token-98765";
            var env = new Dictionary<string, string>
            {
                ["ASPNETCORE_PORT"] = port.ToString(CultureInfo.InvariantCulture),
                ["ASPNETCORE_TOKEN"] = token,
                ["ASPNETCORE_APPL_PATH"] = "/subapp",
                ["ASPNETCORE_IIS_PHYSICAL_PATH"] = "/LM/W3SVC/2/ROOT"
            };

            using var process = StartServer(waspExe, args, site, env, out var readyLine, out var errBuf);
            try
            {
                Assert.Equal("WASP serving under IIS (Production).", readyLine);

                using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(15) };

                // Missing token -> 400 Bad Request
                using (var missing = await http.GetAsync("/subapp/"))
                {
                    Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
                    Assert.Equal(0, missing.Content.Headers.ContentLength);
                }

                // Wrong token -> 400 Bad Request
                using (var wrong = new HttpRequestMessage(HttpMethod.Get, "/subapp/hello"))
                {
                    wrong.Headers.Add("MS-ASPNETCORE-TOKEN", "wrong-token");
                    using var resp = await http.SendAsync(wrong);
                    Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
                    Assert.Equal(0, resp.Content.Headers.ContentLength);
                }

                // Valid token + forwarded headers on /subapp/ -> index.wasp (path "/")
                using (var rootReq = new HttpRequestMessage(HttpMethod.Get, "/subapp/"))
                {
                    rootReq.Headers.Add("MS-ASPNETCORE-TOKEN", token);
                    rootReq.Headers.Add("X-Forwarded-Proto", "https");
                    rootReq.Headers.Add("X-Forwarded-For", "203.0.113.42");
                    using var resp = await http.SendAsync(rootReq);
                    string body = await resp.Content.ReadAsStringAsync();
                    Assert.True(resp.StatusCode == HttpStatusCode.OK, $"Expected 200, got {resp.StatusCode}:\n{body}\nSTDERR:\n{errBuf}");
                    Assert.Equal("index|/|https|203.0.113.42", body.Trim());
                }

                // Valid token + forwarded headers on /subapp/hello -> hello.wasp (path "/hello")
                using (var helloReq = new HttpRequestMessage(HttpMethod.Get, "/subapp/hello"))
                {
                    helloReq.Headers.Add("MS-ASPNETCORE-TOKEN", token);
                    helloReq.Headers.Add("X-Forwarded-Proto", "https");
                    helloReq.Headers.Add("X-Forwarded-For", "203.0.113.42");
                    using var resp = await http.SendAsync(helloReq);
                    string body = await resp.Content.ReadAsStringAsync();
                    Assert.True(resp.StatusCode == HttpStatusCode.OK, $"Expected 200, got {resp.StatusCode}:\n{body}\nSTDERR:\n{errBuf}");
                    Assert.Equal("hello|/hello|https|203.0.113.42", body.Trim());
                }

                // Graceful shutdown via POST /iisintegration + MS-ASPNETCORE-TOKEN + MS-ASPNETCORE-EVENT: shutdown
                using (var shutdownReq = new HttpRequestMessage(HttpMethod.Post, "/iisintegration"))
                {
                    shutdownReq.Headers.Add("MS-ASPNETCORE-TOKEN", token);
                    shutdownReq.Headers.Add("MS-ASPNETCORE-EVENT", "shutdown");
                    using var resp = await http.SendAsync(shutdownReq);
                    Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
                    Assert.Equal(0, resp.Content.Headers.ContentLength);
                }

                Assert.True(process.WaitForExit(15_000), $"wasp process did not exit cleanly after ANCM shutdown.\nSTDERR:\n{errBuf}");
                Assert.Equal(0, process.ExitCode);
            }
            finally
            {
                KillProcess(process);
            }
        }
        finally
        {
            TryDeleteDir(site);
        }
    }

    private static string CreateTempAncmSite()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"wasp-ancm-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "index.wasp"),
            "<% param request; %>index|<%= request.path %>|<%= request.scheme %>|<%= request.clientAddress %>");
        File.WriteAllText(Path.Combine(dir, "hello.wasp"),
            "<% param request; %>hello|<%= request.path %>|<%= request.scheme %>|<%= request.clientAddress %>");
        File.WriteAllText(Path.Combine(dir, "hit.wasp"),
            "<% import { Shared } from \"std:shared\"; %>hits:<%= Shared.add(\"hits\", 1) %>");
        return dir;
    }

    private static int FindFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static Process StartServer(string exe, string[] args, string workingDirectory,
        IReadOnlyDictionary<string, string> env, out string readyLine, out StringBuilder errBuf)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        foreach (var (key, value) in env) psi.Environment[key] = value;

        var process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start '{exe}'.");
        var errors = new StringBuilder();
        errBuf = errors;
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (errors) errors.AppendLine(e.Data); };
        process.BeginErrorReadLine();

        var readLine = process.StandardOutput.ReadLineAsync();
        if (!readLine.Wait(TimeSpan.FromSeconds(15)))
        {
            KillProcess(process);
            throw new TimeoutException($"Server '{exe} {string.Join(' ', args)}' did not print ready line within 15s.\nSTDERR:\n{errors}");
        }
        readyLine = readLine.Result ?? "";
        if (string.IsNullOrEmpty(readyLine))
        {
            process.WaitForExit(3000);
            throw new InvalidOperationException($"Server exited early (code {(process.HasExited ? process.ExitCode : -1)}).\nSTDERR:\n{errors}");
        }
        return process;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunToCompletionAsync(
        string exe, string[] args, string workingDirectory, IReadOnlyDictionary<string, string> env)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        foreach (var (key, value) in env) psi.Environment[key] = value;

        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start '{exe}'.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(15_000), $"Process timed out: {exe} {string.Join(' ', args)}");
        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    private static void KillProcess(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        try { process.WaitForExit(3000); } catch { }
    }

    private static void TryDeleteDir(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { }
    }
}
