using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Xunit;

namespace WebLingo.Native.Tests;

/// <summary>
/// Phase 3.3 end-to-end native verification tests:
/// - <c>wasp.exe --debug-adapter</c> and <c>weblingo.exe --debug-adapter</c> (DAP launch, breakpoints, locals, continue, exit)
/// - <c>wasp.exe fastcgi --stdin</c> over an inherited Windows named pipe handle (IIS / mod_fcgid model).
/// </summary>
public sealed class NativePhase3Tests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string NativeDir = Path.Combine(RepoRoot, "WebLingo", "publish", "native");
    private static readonly string NativeWebLingo = Path.Combine(NativeDir, "weblingo.exe");
    private static readonly string NativeWasp = Path.Combine(NativeDir, "wasp.exe");

    [NativeBinariesFact]
    public async Task NativeWaspDebugAdapterStopsAtBreakpointAndInspectsLocals()
    {
        Assert.True(File.Exists(NativeWasp), $"Native wasp.exe not found at '{NativeWasp}'.");
        var tempRoot = Path.Combine(Path.GetTempPath(), $"wasp-dap-native-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var page = Path.Combine(tempRoot, "index.wasp");
            File.WriteAllText(page,
                "<% param name = \"world\"; %>\n" +
                "<% var greeting = \"Hello, \" + name; %>\n" +
                "<% var shout = greeting.toUpper(); %>\n" +
                "<p><%= shout %></p>\n");

            using var dap = new NativeDapClient(NativeWasp);
            await dap.RequestAsync("initialize", new { adapterID = "wasp", linesStartAt1 = true, columnsStartAt1 = true, pathFormat = "path" });
            await dap.RequestAsync("launch", new { program = page, stopOnEntry = false, args = new[] { "name=Ada" }, root = tempRoot });
            await dap.WaitForEventAsync("initialized");

            await dap.RequestAsync("setBreakpoints", new { source = new { path = page }, breakpoints = new[] { new { line = 3 } } });
            await dap.RequestAsync("configurationDone", new { });

            var stopped = await dap.WaitForEventAsync("stopped");
            Assert.Equal("breakpoint", stopped.GetProperty("reason").GetString());

            var stack = await dap.RequestAsync("stackTrace", new { threadId = 1 });
            var top = stack.GetProperty("stackFrames")[0];
            Assert.Equal(3, top.GetProperty("line").GetInt32());
            Assert.Equal(Path.GetFullPath(page), Path.GetFullPath(top.GetProperty("source").GetProperty("path").GetString()!), StringComparer.OrdinalIgnoreCase);

            int frameId = top.GetProperty("id").GetInt32();
            var scopes = await dap.RequestAsync("scopes", new { frameId });
            int varsRef = scopes.GetProperty("scopes")[0].GetProperty("variablesReference").GetInt32();
            var varsResp = await dap.RequestAsync("variables", new { variablesReference = varsRef });
            var locals = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var v in varsResp.GetProperty("variables").EnumerateArray())
                locals[v.GetProperty("name").GetString()!] = v.GetProperty("value").GetString()!;

            Assert.Equal("\"Ada\"", locals["name"]);
            Assert.Equal("\"Hello, Ada\"", locals["greeting"]);

            await dap.RequestAsync("continue", new { threadId = 1 });
            var exited = await dap.WaitForEventAsync("exited");
            Assert.Equal(0, exited.GetProperty("exitCode").GetInt32());
            await dap.WaitForEventAsync("terminated");
            await dap.RequestAsync("disconnect", new { });
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public async Task NativeWebLingoDebugAdapterStopsAtBreakpointAndInspectsLocals()
    {
        Assert.True(File.Exists(NativeWebLingo), $"Native weblingo.exe not found at '{NativeWebLingo}'.");
        var tempRoot = Path.Combine(Path.GetTempPath(), $"weblingo-dap-native-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var script = Path.Combine(tempRoot, "calc.wlg");
            File.WriteAllText(script,
                "var a = 19;\n" +
                "var b = 23;\n" +
                "var total = a + b;\n" +
                "var doubled = total * 2;\n");

            using var dap = new NativeDapClient(NativeWebLingo);
            await dap.RequestAsync("initialize", new { adapterID = "weblingo", linesStartAt1 = true, columnsStartAt1 = true, pathFormat = "path" });
            await dap.RequestAsync("launch", new { program = script, stopOnEntry = false, args = Array.Empty<string>() });
            await dap.WaitForEventAsync("initialized");

            await dap.RequestAsync("setBreakpoints", new { source = new { path = script }, breakpoints = new[] { new { line = 4 } } });
            await dap.RequestAsync("configurationDone", new { });

            var stopped = await dap.WaitForEventAsync("stopped");
            Assert.Equal("breakpoint", stopped.GetProperty("reason").GetString());

            var stack = await dap.RequestAsync("stackTrace", new { threadId = 1 });
            var top = stack.GetProperty("stackFrames")[0];
            Assert.Equal(4, top.GetProperty("line").GetInt32());

            int frameId = top.GetProperty("id").GetInt32();
            var scopes = await dap.RequestAsync("scopes", new { frameId });
            int varsRef = scopes.GetProperty("scopes")[0].GetProperty("variablesReference").GetInt32();
            var varsResp = await dap.RequestAsync("variables", new { variablesReference = varsRef });
            var locals = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var v in varsResp.GetProperty("variables").EnumerateArray())
                locals[v.GetProperty("name").GetString()!] = v.GetProperty("value").GetString()!;

            Assert.Equal("42", locals["total"]);

            await dap.RequestAsync("continue", new { threadId = 1 });
            var exited = await dap.WaitForEventAsync("exited");
            Assert.Equal(0, exited.GetProperty("exitCode").GetInt32());
            await dap.WaitForEventAsync("terminated");
            await dap.RequestAsync("disconnect", new { });
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public async Task NativeWaspFastCgiNamedPipeStdinServesMultipleConnections()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.True(File.Exists(NativeWasp), $"Native wasp.exe not found at '{NativeWasp}'.");

        var tempSite = Path.Combine(Path.GetTempPath(), $"wasp-pipe-native-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempSite);
        string pipeName = "weblingo-native-fcgi-" + Guid.NewGuid().ToString("N");
        string fullPipePath = @"\\.\pipe\" + pipeName;

        nint hPipe = 0;
        nint hProcess = 0;
        nint hThread = 0;
        try
        {
            File.WriteAllText(Path.Combine(tempSite, "index.wasp"),
                "<% param request; var who = request.query?[\"who\"] ?? \"pipe\"; %><h1>Pipe Hello, <%= who %>!</h1>");

            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = 1 };
            hPipe = CreateNamedPipeW(fullPipePath, PIPE_ACCESS_DUPLEX, PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT,
                1, 65536, 65536, 0, ref sa);
            Assert.NotEqual((nint)(-1), hPipe);

            var si = new STARTUPINFOW
            {
                cb = Marshal.SizeOf<STARTUPINFOW>(),
                dwFlags = STARTF_USESTDHANDLES,
                hStdInput = hPipe,
                hStdOutput = GetStdHandle(STD_OUTPUT_HANDLE),
                hStdError = GetStdHandle(STD_ERROR_HANDLE)
            };
            string cmdLine = $"\"{NativeWasp}\" fastcgi --stdin --root \"{tempSite}\"";
            bool started = CreateProcessW(null, cmdLine, 0, 0, 1, CREATE_NO_WINDOW, 0, tempSite, ref si, out var pi);
            Assert.True(started, $"CreateProcessW failed with Win32 error {Marshal.GetLastWin32Error()}.");
            hProcess = pi.hProcess;
            hThread = pi.hThread;

            // Close our copy of the server handle so only wasp.exe owns it.
            CloseHandle(hPipe);
            hPipe = 0;

            // Send two sequential requests across two separate named-pipe connections
            // (verifies WaitForConnection -> FastCGI -> Disconnect -> next WaitForConnection).
            foreach (var who in new[] { "first", "second" })
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
                await client.ConnectAsync(10000);

                var req = new MemoryStream();
                WriteFcgiRecord(req, 1, 1, [0, 1, 0, 0, 0, 0, 0, 0]); // FCGI_BEGIN_REQUEST (Responder, no keep-conn)
                var paramsBuf = new MemoryStream();
                WriteFcgiParam(paramsBuf, "REQUEST_METHOD", "GET");
                WriteFcgiParam(paramsBuf, "REQUEST_URI", $"/?who={who}");
                WriteFcgiParam(paramsBuf, "QUERY_STRING", $"who={who}");
                WriteFcgiParam(paramsBuf, "SERVER_NAME", "localhost");
                WriteFcgiParam(paramsBuf, "REMOTE_ADDR", "127.0.0.1");
                WriteFcgiRecord(req, 4, 1, paramsBuf.ToArray()); // FCGI_PARAMS
                WriteFcgiRecord(req, 4, 1, []);                  // FCGI_PARAMS end
                WriteFcgiRecord(req, 5, 1, []);                  // FCGI_STDIN end
                await client.WriteAsync(req.ToArray());
                await client.FlushAsync();

                var stdout = new MemoryStream();
                var header = new byte[8];
                while (true)
                {
                    int got = await ReadExactAsync(client, header, 8);
                    if (got < 8) break;
                    byte type = header[1];
                    int contentLen = (header[4] << 8) | header[5];
                    int paddingLen = header[6];
                    byte[] content = contentLen > 0 ? new byte[contentLen] : [];
                    if (contentLen > 0) await ReadExactAsync(client, content, contentLen);
                    if (paddingLen > 0) await ReadExactAsync(client, new byte[paddingLen], paddingLen);
                    if (type == 6 && contentLen > 0) stdout.Write(content, 0, contentLen);
                    if (type == 3) break; // FCGI_END_REQUEST
                }
                string reply = Encoding.UTF8.GetString(stdout.ToArray());
                Assert.Contains("Status: 200 OK", reply);
                Assert.Contains($"<h1>Pipe Hello, {who}!</h1>", reply);
            }
        }
        finally
        {
            if (hPipe != 0 && hPipe != (nint)(-1)) CloseHandle(hPipe);
            if (hProcess != 0)
            {
                TerminateProcess(hProcess, 0);
                WaitForSingleObject(hProcess, 5000);
                CloseHandle(hProcess);
            }
            if (hThread != 0) CloseHandle(hThread);
            try { Directory.Delete(tempSite, recursive: true); } catch { }
        }
    }

    private sealed class NativeDapClient : IDisposable
    {
        private readonly Process _process;
        private readonly Stream _to;
        private readonly Stream _from;
        private readonly Queue<JsonElement> _events = new();
        private readonly StringBuilder _stderr = new();
        private int _seq;

        public NativeDapClient(string exePath)
        {
            _process = Process.Start(new ProcessStartInfo(exePath, ["--debug-adapter"])
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            _process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (_stderr) _stderr.AppendLine(e.Data); };
            _process.BeginErrorReadLine();
            _to = _process.StandardInput.BaseStream;
            _from = _process.StandardOutput.BaseStream;
        }

        public async Task<JsonElement> RequestAsync(string command, object arguments)
        {
            int seq = ++_seq;
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new { seq, type = "request", command, arguments });
            byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {payload.Length}\r\n\r\n");
            await _to.WriteAsync(header);
            await _to.WriteAsync(payload);
            await _to.FlushAsync();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                var msg = await ReadMessageAsync(cts.Token);
                string? type = msg.GetProperty("type").GetString();
                if (type == "event")
                {
                    _events.Enqueue(msg);
                    continue;
                }
                if (type == "response" && msg.GetProperty("request_seq").GetInt32() == seq)
                {
                    Assert.True(msg.GetProperty("success").GetBoolean(), $"DAP '{command}' failed: {msg}");
                    return msg.TryGetProperty("body", out var body) ? body : default;
                }
            }
        }

        public async Task<JsonElement> WaitForEventAsync(string eventName)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                while (_events.Count > 0)
                {
                    var queued = _events.Dequeue();
                    if (queued.GetProperty("event").GetString() == eventName)
                        return queued.TryGetProperty("body", out var b) ? b : default;
                }
                var msg = await ReadMessageAsync(cts.Token);
                if (msg.GetProperty("type").GetString() == "event")
                {
                    if (msg.GetProperty("event").GetString() == eventName)
                        return msg.TryGetProperty("body", out var b) ? b : default;
                    _events.Enqueue(msg);
                }
            }
        }

        private async Task<JsonElement> ReadMessageAsync(CancellationToken ct)
        {
            int contentLength = -1;
            var lineBuf = new List<byte>();
            var one = new byte[1];
            while (true)
            {
                int n = await _from.ReadAsync(one, ct);
                if (n <= 0)
                {
                    _process.WaitForExit(1000);
                    string err;
                    lock (_stderr) err = _stderr.ToString();
                    string exitInfo = _process.HasExited ? $"0x{_process.ExitCode:X} ({_process.ExitCode})" : "still running";
                    Assert.Fail($"Debug adapter closed stdout unexpectedly. ExitCode={exitInfo}, StdErr={err}");
                }
                if (one[0] == '\n')
                {
                    int len = lineBuf.Count > 0 && lineBuf[^1] == '\r' ? lineBuf.Count - 1 : lineBuf.Count;
                    string line = Encoding.ASCII.GetString(lineBuf.ToArray(), 0, len);
                    lineBuf.Clear();
                    if (line.Length == 0) break;
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        contentLength = int.Parse(line["Content-Length:".Length..].Trim());
                }
                else
                {
                    lineBuf.Add(one[0]);
                }
            }
            Assert.True(contentLength > 0, "Missing Content-Length header in DAP message.");
            var body = new byte[contentLength];
            int offset = 0;
            while (offset < contentLength)
            {
                int n = await _from.ReadAsync(body.AsMemory(offset, contentLength - offset), ct);
                Assert.True(n > 0, "Unexpected EOF reading DAP payload.");
                offset += n;
            }
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.Clone();
        }

        public void Dispose()
        {
            try
            {
                if (!_process.HasExited)
                {
                    if (!_process.WaitForExit(3000)) _process.Kill(entireProcessTree: true);
                }
            }
            catch { }
            _process.Dispose();
        }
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

    private const uint PIPE_ACCESS_DUPLEX = 0x00000003;
    private const uint PIPE_TYPE_BYTE = 0x00000000;
    private const uint PIPE_READMODE_BYTE = 0x00000000;
    private const uint PIPE_WAIT = 0x00000000;
    private const uint STARTF_USESTDHANDLES = 0x00000100;
    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const int STD_OUTPUT_HANDLE = -11;
    private const int STD_ERROR_HANDLE = -12;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public nint lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public uint dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public nint lpReserved2;
        public nint hStdInput;
        public nint hStdOutput;
        public nint hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public nint hProcess;
        public nint hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateNamedPipeW(string lpName, uint dwOpenMode, uint dwPipeMode,
        uint nMaxInstances, uint nOutBufferSize, uint nInBufferSize, uint nDefaultTimeOut, ref SECURITY_ATTRIBUTES lpSecurityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string? lpApplicationName, string lpCommandLine,
        nint lpProcessAttributes, nint lpThreadAttributes, int bInheritHandles, uint dwCreationFlags,
        nint lpEnvironment, string lpCurrentDirectory, ref STARTUPINFOW lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(nint hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);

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
