using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Xunit;

namespace WebLingo.Native.Tests;

/// <summary>
/// Differential and end-to-end tests comparing the Native C# (<c>ncs</c>-compiled) <c>weblingo.exe</c>
/// against the .NET 10 dual-build <c>weblingo.exe</c> across all Phase 1 standard modules, workers,
/// GC churn, CLI commands, and the Phase 1 <c>Examples.wlg</c> suite.
/// </summary>
public sealed class NativeDifferentialTests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string NativeExe = Path.Combine(RepoRoot, "WebLingo", "publish", "native", "weblingo.exe");
    private static readonly string DotNetExe = Path.Combine(AppContext.BaseDirectory, "weblingo.exe");

    private static readonly string[] Phase1Examples =
    [
        "01-hello.wlg",
        "02-values.wlg",
        "03-strict-by-design.wlg",
        "04-variables.wlg",
        "05-strings.wlg",
        "06-regular-expressions.wlg",
        "07-collections.wlg",
        "08-functions.wlg",
        "09-control-flow.wlg",
        "10-classes.wlg",
        "11-classes-of-values.wlg",
        "12-building-classes.wlg",
        "13-errors.wlg",
        "14-disposal.wlg",
        "15-async.wlg",
        "16-modules.wlg",
        "16a-modules.wlg",
        "17-parameters.wlg",
        "18-files.wlg",
        "19-bytes-json-dates.wlg",
        "20-crypto.wlg",
        "21-database.wlg",
        "22-environment.wlg",
        "24-com.wlg",
        "25-limits.wlg"
    ];

    public static TheoryData<string> Phase1ExampleScripts()
    {
        var data = new TheoryData<string>();
        foreach (var script in Phase1Examples) data.Add(script);
        return data;
    }

    [NativeBinariesFact]
    public void NativeBinaryExistsAndReportsVersion()
    {
        Assert.True(File.Exists(NativeExe), $"Native binary not found at '{NativeExe}'. Run build-native.ps1 first.");
        var result = RunProcess(NativeExe, ["--version"], RepoRoot);
        Assert.Equal(0, result.ExitCode);
        Assert.StartsWith("WebLingo ", result.StdOut, StringComparison.Ordinal);
        Assert.Equal("", result.StdErr);
    }

    [NativeBinariesTheory]
    [MemberData(nameof(Phase1ExampleScripts))]
    public void Phase1ExampleMatchesDotNet(string scriptName)
    {
        Assert.True(File.Exists(NativeExe), $"Native binary not found at '{NativeExe}'.");
        var examplesDir = NativeTestEnvironment.ExamplesWlgDir;
        if (!Directory.Exists(examplesDir)) return;
        var scriptPath = Path.Combine(examplesDir, scriptName);
        Assert.True(File.Exists(scriptPath), $"Example script not found: '{scriptPath}'.");

        var native = RunProcess(NativeExe, ["run", scriptPath], examplesDir);
        var dotnet = RunProcess(DotNetExe, ["run", scriptPath], examplesDir);

        Assert.Equal(dotnet.ExitCode, native.ExitCode);
        Assert.Equal(dotnet.StdOut, native.StdOut);
        Assert.Equal(dotnet.StdErr, native.StdErr);
    }

    [NativeBinariesFact]
    public void AllPhase1StdModulesAndGcChurnMatchDotNet()
    {
        Assert.True(File.Exists(NativeExe), $"Native binary not found at '{NativeExe}'.");
        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-native-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "worker.wlg"), """
                export function compute(x) {
                    return x * x + 1;
                }
                """);
            File.WriteAllText(Path.Combine(tempDir, "echo_worker.wlg"), """
                import { parent } from "std:workers";
                var x = await parent.receive();
                parent.post(x + 1);
                """);
            var smokePath = Path.Combine(tempDir, "smoke.wlg");
            File.WriteAllText(smokePath, """
                import { Bytes } from "std:bytes";
                import { writeLn } from "std:console";
                import math from "std:math";
                import path from "std:path";
                import csv from "std:csv";
                import { Random } from "std:random";
                import { Environment } from "std:env";
                import fs from "std:fs";
                import proc from "std:process";
                import tasks from "std:tasks";
                import { gzip, gunzip, zip, unzip } from "std:compression";
                import url from "std:url";
                import log from "std:log";
                import { Shared } from "std:shared";
                import workers from "std:workers";
                import { Worker } from "std:workers";

                writeLn($"math:{math.abs(-5)}:{math.floor(3.7)}:{math.ceiling(3.2)}:{math.round(3.5)}:{math.sqrt(16)}");
                writeLn($"path:{path.basename(path.join("dir", "sub", "file.txt"))}:{path.extension("file.txt")}");
                var rows = csv.parse("a,b\n1,2\n3,4");
                writeLn($"csv:{rows.length}:{csv.stringify(rows).trim().replace("\r\n", "|").replace("\n", "|")}");
                var rng = new Random(12345);
                writeLn($"random:{rng.nextInt(1, 10)}");
                writeLn($"env:{Environment.variable("OS") != null}");

                var tmpFile = "fs-smoke-tmp.txt";
                await fs.writeText(tmpFile, "hello-fs");
                writeLn($"fs:{fs.existsSync(tmpFile)}:{await fs.readText(tmpFile)}");
                await fs.remove(tmpFile);

                var raw = Bytes.from("Hello native WebLingo compression! Hello native WebLingo compression!");
                var gz = gunzip(gzip(raw), 1024);
                writeLn($"gzip:{gz.text() == raw.text()}");
                var files = new Map();
                files["a.txt"] = raw;
                files["dir/b.txt"] = Bytes.from("second");
                var extracted = unzip(zip(files), 4096);
                writeLn($"zip:{extracted.length}:{extracted["dir/b.txt"].text()}");

                var u = url.parse("https://example.com:8443/a/b?x=1&y=hello+world#top");
                var q = url.parseQuery("x=1&y=hello+world");
                writeLn($"url:{u["scheme"]}:{u["host"]}:{u["port"]}:{q.length}:{url.formatQuery([["k", "a b"]])}");

                Shared.set("greeting", "from-shared");
                writeLn($"shared:{Shared.get("greeting")}");

                var pr = await proc.run("cmd.exe", ["/c", "echo", "native-proc-ok"]);
                writeLn($"proc:{pr["exitCode"]}:{pr["stdout"].trim()}");

                async function computeAsync(v) { return v * 2; }
                var resAll = await tasks.all([computeAsync(10), computeAsync(11)]);
                writeLn($"tasks:{resAll[0]}:{resAll[1]}");

                var w = new Worker("echo_worker.wlg");
                w.post(41);
                var w1 = await w.receive();
                w.dispose();
                var w2 = await workers.run("worker.wlg", "compute", [7]);
                writeLn($"workers:{w1}:{w2}");

                class Box {
                    constructor(x) { this.v = x; }
                }
                var acc = 0;
                for (var i = 0; i < 4000; i = i + 1) {
                    var b = new Box(i);
                    var arr = [b, i, $"s{i}"];
                    var m = new Map();
                    m["k"] = arr;
                    var fn = function() { return b.v; };
                    acc = acc + fn() + m["k"][1];
                }
                writeLn($"gc:{acc}");
                log.info("smoke-done");
                """);

            var native = RunProcess(NativeExe, ["run", smokePath], tempDir);
            var dotnet = RunProcess(DotNetExe, ["run", smokePath], tempDir);

            Assert.True(dotnet.ExitCode == 0, $"dotnet exit {dotnet.ExitCode}\nSTDOUT:\n{dotnet.StdOut}\nSTDERR:\n{dotnet.StdErr}");
            Assert.True(native.ExitCode == 0, $"native exit {native.ExitCode}\nSTDOUT:\n{native.StdOut}\nSTDERR:\n{native.StdErr}");
            Assert.Equal(dotnet.StdOut, native.StdOut);
            Assert.Contains(" INFO smoke-done", native.StdErr, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeCliCommandsWorkEndToEnd()
    {
        Assert.True(File.Exists(NativeExe), $"Native binary not found at '{NativeExe}'.");
        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-native-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var script = Path.Combine(tempDir, "app.wlg");
            var bytecode = Path.Combine(tempDir, "app.wlb");
            var testScript = Path.Combine(tempDir, "app_test.wlg");
            File.WriteAllText(script, """
                import { writeLn } from "std:console";
                writeLn("cli-ok:" + "42");
                """);
            File.WriteAllText(testScript, """
                import { assertEqual } from "std:test";
                export class BasicTests {
                    testMath() { assertEqual(6 * 7, 42); }
                }
                """);

            var check = RunProcess(NativeExe, ["check", script], tempDir);
            Assert.Equal(0, check.ExitCode);

            var compile = RunProcess(NativeExe, ["compile", "--debug", script], tempDir);
            Assert.Equal(0, compile.ExitCode);
            Assert.True(File.Exists(bytecode));

            var runWlb = RunProcess(NativeExe, ["run", bytecode], tempDir);
            Assert.Equal(0, runWlb.ExitCode);
            Assert.Equal("cli-ok:42", runWlb.StdOut.Trim());

            var disasm = RunProcess(NativeExe, ["disasm", bytecode], tempDir);
            Assert.Equal(0, disasm.ExitCode);
            Assert.Contains("function main", disasm.StdOut, StringComparison.Ordinal);

            var test = RunProcess(NativeExe, ["test", testScript], tempDir);
            Assert.Equal(0, test.ExitCode);
            Assert.Contains("1 passed, 0 failed.", test.StdOut, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public async Task NativeNetAndHttpMatchDotNet()
    {
        Assert.True(File.Exists(NativeExe), $"Native binary not found at '{NativeExe}'.");
        var examplesDir = NativeTestEnvironment.ExamplesWlgDir;
        if (Directory.Exists(examplesDir))
        {
            var check23 = RunProcess(NativeExe, ["check", Path.Combine(examplesDir, "23-network.wlg")], examplesDir);
            Assert.Equal(0, check23.ExitCode);
        }

        // Start a tiny local loopback HTTP + raw TCP echo server for deterministic offline testing.
        var httpListener = new TcpListener(IPAddress.Loopback, 0);
        httpListener.Start();
        int httpPort = ((IPEndPoint)httpListener.LocalEndpoint).Port;

        var tcpListener = new TcpListener(IPAddress.Loopback, 0);
        tcpListener.Start();
        int tcpPort = ((IPEndPoint)tcpListener.LocalEndpoint).Port;

        using var stop = new CancellationTokenSource();
        var httpTask = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = httpListener.AcceptTcpClient(); } catch { break; }
                using (client)
                using (var ns = client.GetStream())
                {
                    using var ms = new MemoryStream();
                    var reqBuf = new byte[4096];
                    int headerEnd = -1;
                    int contentLength = 0;
                    while (true)
                    {
                        int read = ns.Read(reqBuf, 0, reqBuf.Length);
                        if (read <= 0) break;
                        ms.Write(reqBuf, 0, read);
                        string soFar = Encoding.UTF8.GetString(ms.ToArray());
                        if (headerEnd < 0)
                        {
                            int idx = soFar.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                            if (idx >= 0)
                            {
                                headerEnd = idx + 4;
                                foreach (var line in soFar[..idx].Split("\r\n"))
                                {
                                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                        int.TryParse(line["Content-Length:".Length..].Trim(), out contentLength);
                                }
                            }
                        }
                        if (headerEnd >= 0 && ms.Length >= headerEnd + contentLength) break;
                    }
                    if (ms.Length == 0) continue;
                    string req = Encoding.UTF8.GetString(ms.ToArray());
                    string firstLine = req.Split("\r\n")[0];
                    string resp;
                    if (firstLine.StartsWith("GET /redir ", StringComparison.Ordinal))
                    {
                        resp = "HTTP/1.1 302 Found\r\nLocation: /other\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                    }
                    else if (firstLine.StartsWith("POST /echo ", StringComparison.Ordinal))
                    {
                        int bodyStart = req.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        string body = bodyStart >= 0 ? req[(bodyStart + 4)..] : "";
                        bool hasCustom = req.Contains("X-Test: native", StringComparison.OrdinalIgnoreCase);
                        string payload = $"post:{hasCustom}:{body}";
                        byte[] pb = Encoding.UTF8.GetBytes(payload);
                        resp = $"HTTP/1.1 201 Created\r\nContent-Type: text/plain; charset=utf-8\r\nX-Reply: ok\r\nContent-Length: {pb.Length}\r\nConnection: close\r\n\r\n{payload}";
                    }
                    else
                    {
                        string payload = "hello-http";
                        resp = $"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n{payload}";
                    }
                    byte[] respBytes = Encoding.UTF8.GetBytes(resp);
                    ns.Write(respBytes, 0, respBytes.Length);
                }
            }
        });

        var tcpTask = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = tcpListener.AcceptTcpClient(); } catch { break; }
                using (client)
                using (var ns = client.GetStream())
                {
                    var buf = new byte[256];
                    int n = ns.Read(buf, 0, buf.Length);
                    if (n > 0)
                    {
                        byte[] reply = Encoding.UTF8.GetBytes("tcp:" + Encoding.UTF8.GetString(buf, 0, n));
                        ns.Write(reply, 0, reply.Length);
                    }
                }
            }
        });

        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-native-net-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var script = Path.Combine(tempDir, "net_test.wlg");
            File.WriteAllText(script, $$"""
                import { writeLn } from "std:console";
                import http from "std:http";
                import { Socket } from "std:net";

                var r1 = await http.get("http://127.0.0.1:{{httpPort}}/hello");
                writeLn($"get:{r1["status"]}:{r1["headers"]["content-type"]}:{r1["body"]}");

                var r2 = await http.post("http://127.0.0.1:{{httpPort}}/echo", "ping-body", { "X-Test": "native" });
                writeLn($"post:{r2["status"]}:{r2["headers"]["x-reply"]}:{r2["body"]}");

                var r3 = await http.get("http://127.0.0.1:{{httpPort}}/redir");
                writeLn($"redir:{r3["status"]}:{r3["headers"]["location"]}");

                using (var sock = await Socket.connect("127.0.0.1", {{tcpPort}})) {
                    await sock.write("raw-tcp");
                    var data = await sock.read();
                    writeLn($"net:{data.text()}");
                }
                """);

            var native = RunProcess(NativeExe, ["run", script], tempDir);
            var dotnet = RunProcess(DotNetExe, ["run", script], tempDir);

            Assert.True(dotnet.ExitCode == 0, $"dotnet exit {dotnet.ExitCode}\nSTDOUT:\n{dotnet.StdOut}\nSTDERR:\n{dotnet.StdErr}");
            Assert.True(native.ExitCode == 0, $"native exit {native.ExitCode}\nSTDOUT:\n{native.StdOut}\nSTDERR:\n{native.StdErr}");
            Assert.Equal(dotnet.StdOut, native.StdOut);
            Assert.Equal(dotnet.StdErr, native.StdErr);
        }
        finally
        {
            stop.Cancel();
            httpListener.Stop();
            tcpListener.Stop();
            try { await Task.WhenAny(Task.WhenAll(httpTask, tcpTask), Task.Delay(2000)); } catch { }
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public async Task NativeMailSmtpStartTlsMatchesDotNet()
    {
        Assert.True(File.Exists(NativeExe), $"Native binary not found at '{NativeExe}'.");
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var rawCert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var serverCert = X509CertificateLoader.LoadPkcs12(
            rawCert.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
        string thumbprint = serverCert.GetCertHashString(HashAlgorithmName.SHA256);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var receivedBodies = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var stop = new CancellationTokenSource();
        var smtpTask = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); } catch { break; }
                using (client)
                {
                    Stream stream = client.GetStream();
                    try
                    {
                        var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                        var writer = new StreamWriter(stream, Encoding.ASCII, 1024, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
                        writer.WriteLine("220 localhost ESMTP ready");
                        while (true)
                        {
                            string? line = reader.ReadLine();
                            if (line is null) break;
                            if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase))
                            {
                                writer.WriteLine("250-localhost");
                                writer.WriteLine("250-STARTTLS");
                                writer.WriteLine("250 AUTH PLAIN");
                            }
                            else if (line.Equals("STARTTLS", StringComparison.OrdinalIgnoreCase))
                            {
                                writer.WriteLine("220 Ready to start TLS");
                                var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                                ssl.AuthenticateAsServer(serverCert, false, SslProtocols.Tls12 | SslProtocols.Tls13, false);
                                stream = ssl;
                                reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                                writer = new StreamWriter(stream, Encoding.ASCII, 1024, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
                            }
                            else if (line.StartsWith("AUTH PLAIN", StringComparison.OrdinalIgnoreCase))
                            {
                                writer.WriteLine("235 Authentication succeeded");
                            }
                            else if (line.StartsWith("MAIL FROM:", StringComparison.OrdinalIgnoreCase)
                                || line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
                            {
                                writer.WriteLine("250 OK");
                            }
                            else if (line.Equals("DATA", StringComparison.OrdinalIgnoreCase))
                            {
                                writer.WriteLine("354 End data with <CR><LF>.<CR><LF>");
                                var sb = new StringBuilder();
                                while (true)
                                {
                                    string? d = reader.ReadLine();
                                    if (d is null || d == ".") break;
                                    sb.AppendLine(d);
                                }
                                receivedBodies.Enqueue(sb.ToString());
                                writer.WriteLine("250 Message accepted");
                            }
                            else if (line.Equals("QUIT", StringComparison.OrdinalIgnoreCase))
                            {
                                writer.WriteLine("221 Bye");
                                break;
                            }
                            else
                            {
                                writer.WriteLine("500 Unknown command");
                            }
                        }
                    }
                    catch { }
                    finally { stream.Dispose(); }
                }
            }
        });

        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-native-mail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var script = Path.Combine(tempDir, "mail_test.wlg");
            File.WriteAllText(script, $$"""
                import { writeLn } from "std:console";
                import mail from "std:mail";

                var id = await mail.send({
                    from: "sender@example.com",
                    to: "dest@example.com",
                    subject: "Native STARTTLS Test",
                    text: "Hello from WebLingo.Native over Schannel TLS!"
                }, {
                    host: "127.0.0.1",
                    port: {{port}},
                    user: "alice",
                    password: "secret",
                    tls: "starttls",
                    thumbprint: "{{thumbprint}}"
                });
                writeLn($"sent:{id.endsWith("@example.com")}:{id.length > 20}");
                """);

            var native = RunProcess(NativeExe, ["run", script], tempDir);
            var dotnet = RunProcess(DotNetExe, ["run", script], tempDir);

            Assert.True(dotnet.ExitCode == 0, $"dotnet exit {dotnet.ExitCode}\nSTDOUT:\n{dotnet.StdOut}\nSTDERR:\n{dotnet.StdErr}");
            Assert.True(native.ExitCode == 0, $"native exit {native.ExitCode}\nSTDOUT:\n{native.StdOut}\nSTDERR:\n{native.StdErr}");
            Assert.Equal(dotnet.StdOut, native.StdOut);
            Assert.Equal("sent:true:true", native.StdOut.Trim());
            Assert.Equal(2, receivedBodies.Count);
            foreach (var mime in receivedBodies)
            {
                Assert.Contains("Subject: Native STARTTLS Test", mime, StringComparison.Ordinal);
                Assert.Contains("Hello from WebLingo.Native over Schannel TLS!", mime, StringComparison.Ordinal);
            }
        }
        finally
        {
            stop.Cancel();
            listener.Stop();
            try { await Task.WhenAny(smtpTask, Task.Delay(2000)); } catch { }
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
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
