using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using WebLingo.Data.Native;
using WebLingo.Platform.Abstractions;
using Xunit;

namespace WebLingo.Native.Tests;

/// <summary>
/// Wire-protocol and end-to-end verification tests for <see cref="NativeSqlServer"/> (<c>sqlserver:</c>) against an
/// in-process TDS 7.4 mock server on loopback (<c>127.0.0.1:0</c>), exercising both direct CLR calls via
/// <see cref="NativeDatabases"/> and native <c>weblingo.exe</c> / <c>wasp.exe</c> binaries.
/// </summary>
public sealed class NativeSqlServerTests
{
    private static readonly string NativeWeBlingo = NativeTestEnvironment.NativeWebLingoExe;
    private static readonly string NativeWasp = NativeTestEnvironment.NativeWaspExe;

    [Fact]
    public void ConnectionStringValidationAndGateContracts()
    {
        using var server = new MockTdsServer();
        string csTwo = $"sqlserver:Server=127.0.0.1,{server.Port};Database=Shop;User ID=sa;Password=Secret!1;Encrypt=false;Max Pool Size=2";
        string csNoPool = $"sqlserver:Server=127.0.0.1,{server.Port};Database=Shop;User ID=sa;Password=Secret!1;Encrypt=false;Pooling=false";
        string csBadPort = "sqlserver:Server=127.0.0.1,1;Database=Missing;User ID=sa;Password=x;Encrypt=false;Connect Timeout=1;Max Pool Size=2";

        var databases = new NativeDatabases(new Dictionary<string, string>
        {
            ["two"] = csTwo,
            ["nopool"] = csNoPool,
            ["missing"] = csBadPort,
            ["local"] = "sqlite::memory:"
        }, Path.GetTempPath());

        // Missing server validation matches DotNetDatabases contract exactly
        var missingServer = Assert.Throws<WebLingoDatabaseException>(() => databases.Open("sqlserver:Database=Shop;User ID=sa"));
        Assert.Equal(WebLingoDatabaseErrorKind.Invalid, missingServer.Kind);
        Assert.Equal("a SQL Server connection string names its server, as Server=name does", missingServer.Message);

        // Unknown keyword rejected as Invalid
        var badKey = Assert.Throws<WebLingoDatabaseException>(() => databases.Open("sqlserver:Server=localhost;BogusOption=1"));
        Assert.Equal(WebLingoDatabaseErrorKind.Invalid, badKey.Kind);
        Assert.Contains("Keyword not supported", badKey.Message, StringComparison.Ordinal);

        // Gate semantics: null for sqlite, shared per name for sqlserver
        Assert.Null(databases.Gate("sqlite::memory:"));
        Assert.Null(databases.Gate("local"));
        var gate = databases.Gate("two")!;
        Assert.Same(gate, databases.Gate("two"));
        Assert.Equal(int.MaxValue, gate.Room);

        int freed = 0;
        gate.WhenFreed(() => Interlocked.Increment(ref freed));

        Assert.True(gate.TryEnter());
        var first = databases.Open("two", gate);
        Assert.Equal(1, gate.Room);
        var second = databases.Open("two");
        Assert.Equal(0, gate.Room);
        Assert.False(gate.TryEnter());
        first.Dispose();
        first.Dispose(); // idempotent
        Assert.Equal((1, 1), (gate.Room, freed));
        second.Dispose();
        Assert.Equal((2, 2), (gate.Room, freed));

        // Pooling=false -> int.MaxValue room
        var noPoolGate = databases.Gate("nopool")!;
        using (var c = databases.Open("nopool"))
        {
            Assert.Equal(int.MaxValue, noPoolGate.Room);
            Assert.Equal("sqlserver", c.Provider);
        }

        // Failed open still learns Max Pool Size and releases gate
        var missing = databases.Gate("missing")!;
        Assert.True(missing.TryEnter());
        Assert.Throws<WebLingoDatabaseException>(() => databases.Open("missing", missing));
        Assert.Equal(2, missing.Room);
        Assert.Throws<ArgumentException>(() => databases.Open("two", missing));
    }

    [Fact]
    public void Login7SqlAuthDeobfuscatesPasswordAndNegotiatesServerVersionAndPooling()
    {
        using var server = new MockTdsServer();
        string cs = $"sqlserver:Server=127.0.0.1,{server.Port};Database=Inventory;User ID=admin;Password=P@ssw0rd!;Encrypt=false;Pooling=true;Max Pool Size=4";
        var dbs = new NativeDatabases(new Dictionary<string, string> { ["inv"] = cs }, Path.GetTempPath());

        using (var conn = dbs.Open("inv"))
        {
            Assert.Equal("sqlserver", conn.Provider);
            Assert.Equal("16.00.1000", conn.ServerVersion);
            var rows = conn.Query("SELECT 1 AS ok", [], null);
            Assert.Single(rows.Rows);
            Assert.Equal(1L, rows.Rows[0][0]);
        }

        // Pooled connection reuse: second open should reuse existing TCP session (only 1 connection accepted)
        using (var conn2 = dbs.Open("inv"))
        {
            var rows = conn2.Query("SELECT 1 AS ok", [], null);
            Assert.Single(rows.Rows);
            Assert.Equal(1L, rows.Rows[0][0]);
        }

        Assert.Equal(1, server.AcceptedConnections);
        Assert.Equal("admin", server.LastLoginUser);
        Assert.Equal("P@ssw0rd!", server.LastLoginPassword);
        Assert.Equal("Inventory", server.LastLoginDatabase);
    }

    [Fact]
    public void TdsFramedTlsEncryptMandatoryAndTrustServerCertificate()
    {
        // Mandatory encryption against plaintext server fails clearly
        using (var plainServer = new MockTdsServer(supportTls: false))
        {
            var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
            var ex = Assert.Throws<WebLingoDatabaseException>(() =>
                dbs.Open($"sqlserver:Server=127.0.0.1,{plainServer.Port};Database=Shop;User ID=sa;Password=pw;Encrypt=mandatory;Pooling=false"));
            Assert.Equal(WebLingoDatabaseErrorKind.Failed, ex.Kind);
            Assert.Contains("encryption", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        // Mandatory encryption with self-signed cert + TrustServerCertificate=true succeeds over TdsTlsStream
        using var tlsServer = new MockTdsServer(supportTls: true);
        var tlsDbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
        using (var conn = tlsDbs.Open(
            $"sqlserver:Server=127.0.0.1,{tlsServer.Port};Database=SecureDb;User ID=sa;Password=TlsPass99;Encrypt=true;TrustServerCertificate=true;Pooling=false"))
        {
            Assert.Equal("sqlserver", conn.Provider);
            Assert.Equal("16.00.1000", conn.ServerVersion);
            var res = conn.Query("SELECT 1 AS ok", [], null);
            Assert.Equal(1L, res.Rows[0][0]);
        }
        Assert.True(tlsServer.UsedTls);
        Assert.Equal("TlsPass99", tlsServer.LastLoginPassword);
    }

    [Fact]
    public void WindowsIntegratedSecuritySspiTokenExchange()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var server = new MockTdsServer();
        var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
        using var conn = dbs.Open(
            $"sqlserver:Server=127.0.0.1,{server.Port};Database=CorpDb;Integrated Security=SSPI;Encrypt=false;Pooling=false");

        Assert.Equal("sqlserver", conn.Provider);
        Assert.Equal("16.00.1000", conn.ServerVersion);
        Assert.True(server.SawIntegratedSecurity);
        Assert.True(server.SawSspiInitialBlob);
        Assert.True(server.SawSspiFollowUpPacket);
        Assert.Equal("CorpDb", server.LastLoginDatabase);

        var res = conn.Query("SELECT 1 AS ok", [], null);
        Assert.Equal(1L, res.Rows[0][0]);
    }

    [Fact]
    public void AllDataTypesRpcSpExecuteSqlPlpNbcRowAndOutputInserted()
    {
        using var server = new MockTdsServer();
        var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
        using var conn = dbs.Open(
            $"sqlserver:Server=127.0.0.1,{server.Port};Database=Shop;User ID=sa;Password=pw;Encrypt=false;Pooling=false");

        var dueLocal = new DateTimeOffset(new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Local));
        var addedUtc = new DateTimeOffset(2026, 11, 16, 9, 30, 0, TimeSpan.Zero);
        var photo = Encoding.UTF8.GetBytes("hi");

        // Parameterized RPC sp_executesql with OUTPUT INSERTED.Id
        var inserted = conn.Query(
            "INSERT INTO Items (Title, Price, Done, Due, Added, Photo, Score, Rank, Note) OUTPUT INSERTED.Id " +
            "VALUES (@title, @price, @done, @due, @added, @photo, @score, @rank, @note)",
            [
                new("title", "Café"),
                new("price", 2.50m),
                new("done", false),
                new("due", dueLocal),
                new("added", addedUtc),
                new("photo", photo),
                new("score", 0.5),
                new("rank", 3L),
                new("note", null)
            ],
            null);

        Assert.Equal(["Id"], inserted.Columns);
        Assert.Single(inserted.Rows);
        Assert.Equal(1L, inserted.Rows[0][0]);

        // Verify RPC decoded parameters on server side
        Assert.Equal("Café", server.LastRpcParams["@title"]);
        Assert.Equal(2.50m, server.LastRpcParams["@price"]);
        Assert.Equal(false, server.LastRpcParams["@done"]);
        Assert.Equal(addedUtc, server.LastRpcParams["@added"]);
        Assert.Equal(photo, server.LastRpcParams["@photo"]);
        Assert.Equal(0.5, server.LastRpcParams["@score"]);
        Assert.Equal(3L, server.LastRpcParams["@rank"]);
        Assert.Null(server.LastRpcParams["@note"]);

        // Execute row count via DONEINPROC / DONE
        long count = conn.Execute(
            "INSERT INTO Items (Title, Done) VALUES (@a, 1), (@b, 0)",
            [new("a", "Tea"), new("b", "Cake")],
            null);
        Assert.Equal(2L, count);

        // Query returning every TDS data type (including PLP NVARCHAR(MAX)/VARBINARY(MAX), DATE, DATETIMEOFFSET, UNIQUEIDENTIFIER)
        var allTypes = conn.Query("SELECT_ALL_TYPES", [], null);
        Assert.Equal(12, allTypes.Columns.Count);
        Assert.Single(allTypes.Rows);
        var r = allTypes.Rows[0];
        Assert.Equal("Café", r[0]); // NVARCHAR
        Assert.Equal(2.50m, r[1]); // DECIMALN
        Assert.Equal(false, r[2]); // BIT
        Assert.Equal(dueLocal, r[3]); // DATE -> local midnight
        Assert.Equal(addedUtc, r[4]); // DATETIMEOFFSET -> exact UTC offset
        Assert.Equal(photo, r[5]); // VARBINARY(MAX) PLP
        Assert.Equal(0.5, r[6]); // FLOAT
        Assert.Equal(3L, r[7]); // TINYINT -> int64
        Assert.Equal("11223344-5566-7788-99aa-bbccddeeff00", r[8]); // UNIQUEIDENTIFIER
        Assert.Null(r[9]); // NULL
        Assert.Equal(new string('é', 5000), r[10]); // Multi-packet NVARCHAR(MAX) PLP
        Assert.Equal(123.45m, r[11]); // MONEYN

        // NBCROW null bitmap (10 columns -> 2-byte bitmap!)
        var nbc = conn.Query("SELECT_NBCROW", [], null);
        Assert.Equal(10, nbc.Columns.Count);
        Assert.Single(nbc.Rows);
        var nr = nbc.Rows[0];
        Assert.Equal(42L, nr[0]);
        Assert.Null(nr[1]);
        Assert.Equal("ok", nr[2]);
        Assert.Null(nr[3]);
        Assert.Equal(true, nr[4]);
        Assert.Null(nr[5]);
        Assert.Equal(9.75m, nr[6]);
        Assert.Null(nr[7]);
        Assert.Equal("col8", nr[8]);
        Assert.Null(nr[9]);
    }

    [Fact]
    public void TransactionsIsolationLevelsErrorTokensAndStreamingCursors()
    {
        using var server = new MockTdsServer();
        var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
        using var conn = (IWebLingoStreamingDatabaseConnection)dbs.Open(
            $"sqlserver:Server=127.0.0.1,{server.Port};Database=Shop;User ID=sa;Password=pw;Encrypt=false;Pooling=false");

        // Begin(serializable) -> ENVCHANGE(8) txDescriptor propagated to subsequent statements -> Commit -> ENVCHANGE(9) clears to 0
        conn.Begin("serializable");
        Assert.Equal("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRANSACTION", server.LastBatchSql);
        conn.Execute("INSERT INTO T VALUES (10)", [], null);
        Assert.NotEqual(0UL, server.LastRequestTxDescriptor);
        conn.Commit();
        Assert.Equal("COMMIT TRANSACTION", server.LastBatchSql);
        Assert.Equal(0UL, server.CurrentServerTxDescriptor);

        // Snapshot isolation + Rollback
        conn.Begin("snapshot");
        Assert.Equal("SET TRANSACTION ISOLATION LEVEL SNAPSHOT; BEGIN TRANSACTION", server.LastBatchSql);
        conn.Execute("INSERT INTO T VALUES (20)", [], null);
        Assert.NotEqual(0UL, server.LastRequestTxDescriptor);
        conn.Rollback();
        Assert.Equal("ROLLBACK TRANSACTION", server.LastBatchSql);
        Assert.Equal(0UL, server.CurrentServerTxDescriptor);

        // Invalid isolation throws Invalid
        var badIso = Assert.Throws<WebLingoDatabaseException>(() => conn.Begin("bogus"));
        Assert.Equal(WebLingoDatabaseErrorKind.Invalid, badIso.Kind);

        // ERROR token raises WebLingoDatabaseException(Failed) and leaves connection synchronized
        var err = Assert.Throws<WebLingoDatabaseException>(() => conn.Query("SELECT * FROM Nowhere", [], null));
        Assert.Equal(WebLingoDatabaseErrorKind.Failed, err.Kind);
        Assert.Equal("Invalid object name 'Nowhere'.", err.Message);

        // Streaming cursor: full read
        using (var cursor = conn.OpenRows("SELECT_STREAM", [], null))
        {
            Assert.Equal(["Id", "Title"], cursor.Columns);
            var seen = new List<string>();
            while (cursor.Next() is { } row)
            {
                seen.Add($"{row[0]}:{row[1]}");
            }
            Assert.Equal(["1:Alpha", "2:Beta", "3:Gamma"], seen);
        }

        // Streaming cursor: early dispose drains remaining rows cleanly so next query works
        using (var cursor2 = conn.OpenRows("SELECT_STREAM", [], null))
        {
            var first = cursor2.Next();
            Assert.NotNull(first);
            Assert.Equal(1L, first![0]);
            // Disposing before exhaustion must drain remaining rows cleanly
        }

        var afterCursor = conn.Query("SELECT 1 AS ok", [], null);
        Assert.Equal(1L, afterCursor.Rows[0][0]);
    }

    [NativeBinariesFact]
    public void NativeWebLingoExecutesSqlServerTypesTransactionsCursorsAndErrors()
    {
        using var server = new MockTdsServer();
        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-native-mssql-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string cs = $"sqlserver:Server=127.0.0.1,{server.Port};Database=Shop;User ID=sa;Password=Secret!1;Encrypt=false;Max Pool Size=4";
            File.WriteAllText(Path.Combine(tempDir, "weblingo.config"),
                $$"""{ "databases": { "shop": "{{cs.Replace("\\", "\\\\")}}" } }""");

            var script = Path.Combine(tempDir, "mssql_check.wlg");
            File.WriteAllText(script, """
                import { writeLn } from "std:console";
                import { Database } from "std:db";
                import { Bytes } from "std:bytes";
                import { DateTime } from "std:datetime";

                using (var db = await Database.open("shop")) {
                    writeLn($"provider={db.provider}|ver={db.serverVersion}");

                    var id = (await db.query(
                        "INSERT INTO Items (Title, Price, Done, Due, Added, Photo, Score, Rank) OUTPUT INSERTED.Id VALUES (@title, @price, @done, @due, @added, @photo, @score, @rank)",
                        { title: "Café", price: 2.50m, done: false, due: DateTime.local(2026, 11, 20), added: DateTime.utc(2026, 11, 16, 9, 30), photo: Bytes.from("hi"), score: 0.5, rank: 3 }))[0]["Id"];
                    writeLn($"insertedId={id}");

                    var count = await db.execute("INSERT INTO Items (Title, Done) VALUES (@a, 1), (@b, 0)", { a: "Tea", b: "Cake" });
                    writeLn($"affected={count}");

                    var row = (await db.query("SELECT_ALL_TYPES"))[0];
                    writeLn($"{row["Title"]}|{row["Price"]:F2}|{row["Done"]}|{row["Due"] == DateTime.local(2026, 11, 20)}|{row["Added"]}|{row["Photo"].text()}|{row["Score"]}|{row["Rank"]}|{row["Guid"]}|{row["Empty"] == null}|{row["BigText"].length}|{row["Money"]:F2}");

                    var nbc = (await db.query("SELECT_NBCROW"))[0];
                    writeLn($"nbc={nbc["c0"]}|{nbc["c1"] == null}|{nbc["c2"]}|{nbc["c4"]}|{nbc["c6"]:F2}|{nbc["c8"]}|{nbc["c9"] == null}");

                    await db.transaction(async () => {
                        await db.execute("INSERT INTO T VALUES (3)");
                    }, { isolation: "serializable" });

                    await db.transaction(async () => {
                        await db.execute("INSERT INTO T VALUES (4)");
                    }, { isolation: "snapshot" });

                    try {
                        await db.transaction(async () => {
                            await db.execute("INSERT INTO T VALUES (5)");
                            await db.query("SELECT * FROM Nowhere");
                        });
                    } catch (DatabaseError e) {
                        writeLn($"txErr={e.code}|{e.message}");
                    }

                    var streamed = 0;
                    using (var cursor = await db.rows("SELECT_STREAM")) {
                        var cur = await cursor.next();
                        while (cur != null) {
                            streamed++;
                            cur = await cursor.next();
                        }
                    }
                    writeLn($"streamed={streamed}");
                }
                """, new UTF8Encoding(false));

            var native = RunProcess(NativeWeBlingo, ["run", script], tempDir);
            Assert.True(native.ExitCode == 0, $"native exit {native.ExitCode}\nSTDOUT:\n{native.StdOut}\nSTDERR:\n{native.StdErr}");
            Assert.Contains("provider=sqlserver|ver=16.00.1000", native.StdOut, StringComparison.Ordinal);
            Assert.Contains("insertedId=1", native.StdOut, StringComparison.Ordinal);
            Assert.Contains("affected=2", native.StdOut, StringComparison.Ordinal);
            Assert.Contains("Café|2.50|false|true|DateTime:2026-11-16T09:30:00Z|hi|0.5|3|11223344-5566-7788-99aa-bbccddeeff00|true|5000|123.45", native.StdOut, StringComparison.Ordinal);
            Assert.Contains("nbc=42|true|ok|true|9.75|col8|true", native.StdOut, StringComparison.Ordinal);
            Assert.Contains("txErr=WL3015|Invalid object name 'Nowhere'.", native.StdOut, StringComparison.Ordinal);
            Assert.Contains("streamed=3", native.StdOut, StringComparison.Ordinal);
            Assert.Equal("Secret!1", server.LastLoginPassword);
            Assert.Equal("Shop", server.LastLoginDatabase);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeWebLingoSupportsSqlServerSspiAndTls()
    {
        using var tlsServer = new MockTdsServer(supportTls: true);
        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-native-mssql-sspi-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var script = Path.Combine(tempDir, "sspi_tls.wlg");
            File.WriteAllText(script, $$"""
                import { writeLn } from "std:console";
                import { Database } from "std:db";

                using (var db = await Database.open("sqlserver:Server=127.0.0.1,{{tlsServer.Port}};Database=Corp;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Pooling=false")) {
                    var r = await db.query("SELECT 1 AS ok");
                    writeLn($"{db.provider}|{db.serverVersion}|{r[0]["ok"]}");
                }
                """);

            var native = RunProcess(NativeWeBlingo, ["run", script], tempDir);
            Assert.True(native.ExitCode == 0, $"native exit {native.ExitCode}\nSTDOUT:\n{native.StdOut}\nSTDERR:\n{native.StdErr}");
            Assert.Contains("sqlserver|16.00.1000|1", native.StdOut, StringComparison.Ordinal);
            Assert.True(tlsServer.UsedTls);
            Assert.True(tlsServer.SawIntegratedSecurity);
            Assert.True(tlsServer.SawSspiFollowUpPacket);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeWaspSessionsCreateWorksOnSqlServer()
    {
        using var server = new MockTdsServer();
        var tempDir = Path.Combine(Path.GetTempPath(), $"wasp-native-mssql-sessions-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string cs = $"sqlserver:Server=127.0.0.1,{server.Port};Database=WaspApp;User ID=sa;Password=pw;Encrypt=false;Pooling=false";
            File.WriteAllText(Path.Combine(tempDir, "wasp.config"), $$"""
                {
                    "databases": { "main": "{{cs}}" },
                    "sessions": { "store": "database", "database": "main", "table": "wasp_sessions" }
                }
                """);

            var create = RunProcess(NativeWasp, ["sessions", "create", "--root", tempDir], tempDir);
            Assert.True(create.ExitCode == 0, $"wasp sessions create failed ({create.ExitCode}):\n{create.StdOut}\n{create.StdErr}");
            Assert.Contains("made the table of sessions 'wasp_sessions'", create.StdOut, StringComparison.Ordinal);
            Assert.True(server.SessionsTableCreated);

            var again = RunProcess(NativeWasp, ["sessions", "create", "--root", tempDir], tempDir);
            Assert.True(again.ExitCode == 0, $"wasp sessions create (2nd) failed ({again.ExitCode}):\n{again.StdOut}\n{again.StdErr}");
            Assert.Contains("already", again.StdOut, StringComparison.Ordinal);
        }
        finally
        {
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
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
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

    /// <summary>
    /// Minimal faithful in-process TDS 7.4 server over loopback TCP (with optional TDS-framed TLS and real Windows
    /// SSPI server-side Negotiate handshake) for exercising every wire-protocol feature of <see cref="NativeSqlServer"/>.
    /// </summary>
    private sealed class MockTdsServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private readonly bool _supportTls;
        private readonly X509Certificate2? _cert;
        private int _acceptedConnections;
        private ulong _nextTxDesc = 0x0001000200030004UL;

        public int Port { get; }
        public int AcceptedConnections => Volatile.Read(ref _acceptedConnections);
        public bool UsedTls { get; private set; }
        public string LastLoginUser { get; private set; } = "";
        public string LastLoginPassword { get; private set; } = "";
        public string LastLoginDatabase { get; private set; } = "";
        public bool SawIntegratedSecurity { get; private set; }
        public bool SawSspiInitialBlob { get; private set; }
        public bool SawSspiFollowUpPacket { get; private set; }
        public string LastBatchSql { get; private set; } = "";
        public ulong LastRequestTxDescriptor { get; private set; }
        public ulong CurrentServerTxDescriptor { get; private set; }
        public ConcurrentDictionary<string, object?> LastRpcParams { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string LastServerError { get; private set; } = "";
        public bool SessionsTableCreated { get; private set; }

        public MockTdsServer(bool supportTls = false)
        {
            _supportTls = supportTls;
            if (supportTls) _cert = CreateSelfSignedCert();
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch
                {
                    break;
                }
                Interlocked.Increment(ref _acceptedConnections);
                _ = Task.Run(() => HandleClient(client));
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            using (var net = client.GetStream())
            {
                Stream stream = net;
                SslStream? ssl = null;
                ServerTdsTlsStream? tlsWrapper = null;
                ulong connTxDesc = 0;

                try
                {
                    // 1. PRELOGIN
                    var (preType, prePayload) = ReadTdsMessage(stream);
                    if (preType != 0x12) return;
                    byte clientEncrypt = ParsePreLoginEncrypt(prePayload);
                    byte replyEncrypt = _supportTls && clientEncrypt != 0x02 ? (byte)0x01 : (byte)0x02;
                    SendTdsMessage(stream, 0x04, BuildPreLoginResponse(replyEncrypt));

                    // 2. Optional TDS-framed TLS handshake
                    if (replyEncrypt == 0x01 && _cert is not null)
                    {
                        tlsWrapper = new ServerTdsTlsStream(net);
                        ssl = new SslStream(tlsWrapper, leaveInnerStreamOpen: true);
                        ssl.AuthenticateAsServer(_cert, clientCertificateRequired: false,
                            enabledSslProtocols: SslProtocols.Tls12, checkCertificateRevocation: false);
                        tlsWrapper.HandshakeComplete = true;
                        stream = ssl;
                        UsedTls = true;
                    }

                    // 3. LOGIN7 (+ optional SSPI exchange)
                    var (loginType, loginPayload) = ReadTdsMessage(stream);
                    if (loginType != 0x14) return;
                    ParseLogin7(loginPayload, out bool isSspi, out byte[] sspiBlob);

                    if (isSspi)
                    {
                        SawIntegratedSecurity = true;
                        SawSspiInitialBlob = sspiBlob.Length > 0;
                        using var sspiServer = new SspiServerAcceptor();
                        byte[] challenge = sspiServer.Accept(sspiBlob, out bool complete);
                        if (!complete && challenge.Length > 0)
                        {
                            SendTdsMessage(stream, 0x04, BuildSspiToken(challenge));
                            var (sspiType, sspiResp) = ReadTdsMessage(stream);
                            if (sspiType != 0x11) return;
                            SawSspiFollowUpPacket = sspiResp.Length > 0;
                            sspiServer.Accept(sspiResp, out _);
                        }
                    }

                    SendTdsMessage(stream, 0x04, BuildLoginAckAndDone(LastLoginDatabase));

                    // 4. Command loop (SQL_BATCH 0x01 and RPC_REQUEST 0x03)
                    while (!_cts.IsCancellationRequested)
                    {
                        byte msgType;
                        byte[] payload;
                        try
                        {
                            (msgType, payload) = ReadTdsMessage(stream);
                        }
                        catch
                        {
                            break;
                        }
                        if (msgType == 0) break;

                        if (msgType == 0x01)
                        {
                            var (txDesc, sql) = ParseSqlBatch(payload);
                            LastRequestTxDescriptor = txDesc;
                            LastBatchSql = sql;
                            byte[] resp = HandleStatement(sql, ref connTxDesc, isRpc: false);
                            CurrentServerTxDescriptor = connTxDesc;
                            SendTdsMessage(stream, 0x04, resp);
                        }
                        else if (msgType == 0x03)
                        {
                            var (txDesc, sql, rpcParams) = ParseRpcExecuteSql(payload);
                            LastRequestTxDescriptor = txDesc;
                            LastRpcParams.Clear();
                            foreach (var kv in rpcParams) LastRpcParams[kv.Key] = kv.Value;
                            byte[] resp = HandleStatement(sql, ref connTxDesc, isRpc: true);
                            CurrentServerTxDescriptor = connTxDesc;
                            SendTdsMessage(stream, 0x04, resp);
                        }
                    }
                }
                catch (Exception ex)
                {
                    LastServerError = ex.ToString();
                }
                finally
                {
                    try { ssl?.Dispose(); } catch { }
                    try { tlsWrapper?.Dispose(); } catch { }
                }
            }
        }

        private byte[] HandleStatement(string sql, ref ulong connTxDesc, bool isRpc)
        {
            string trimmed = sql.Trim();

            if (trimmed.Contains("BEGIN TRANSACTION", StringComparison.OrdinalIgnoreCase))
            {
                connTxDesc = Interlocked.Increment(ref _nextTxDesc);
                var w = new Buf();
                WriteEnvChangeBytes(w, 8, BitConverter.GetBytes(connTxDesc), []);
                WriteDone(w, 0xFD, 0x0000, 0);
                return w.ToArray();
            }

            if (trimmed.Equals("COMMIT TRANSACTION", StringComparison.OrdinalIgnoreCase))
            {
                byte[] oldDesc = BitConverter.GetBytes(connTxDesc);
                connTxDesc = 0;
                var w = new Buf();
                WriteEnvChangeBytes(w, 9, [], oldDesc);
                WriteDone(w, 0xFD, 0x0000, 0);
                return w.ToArray();
            }

            if (trimmed.Equals("ROLLBACK TRANSACTION", StringComparison.OrdinalIgnoreCase))
            {
                byte[] oldDesc = BitConverter.GetBytes(connTxDesc);
                connTxDesc = 0;
                var w = new Buf();
                WriteEnvChangeBytes(w, 10, [], oldDesc);
                WriteDone(w, 0xFD, 0x0000, 0);
                return w.ToArray();
            }

            if (trimmed.Contains("FROM Nowhere", StringComparison.OrdinalIgnoreCase))
            {
                var w = new Buf();
                WriteError(w, 208, 1, 16, "Invalid object name 'Nowhere'.");
                WriteDone(w, 0xFD, 0x0002, 0);
                return w.ToArray();
            }

            if (trimmed.StartsWith("SELECT data FROM wasp_sessions", StringComparison.OrdinalIgnoreCase))
            {
                var w = new Buf();
                if (!SessionsTableCreated)
                {
                    WriteError(w, 208, 1, 16, "Invalid object name 'wasp_sessions'.");
                    WriteDone(w, isRpc ? (byte)0xFE : (byte)0xFD, 0x0002, 0);
                }
                else
                {
                    WriteColMetaSingleNVarChar(w, "data");
                    w.WriteByte(0xD1); // ROW
                    WriteNVarCharValue(w, "{\"schema\": 1}");
                    WriteDone(w, isRpc ? (byte)0xFF : (byte)0xFD, 0x0010, 1);
                    if (isRpc)
                    {
                        WriteReturnStatus(w, 0);
                        WriteDone(w, 0xFE, 0x0000, 0);
                    }
                }
                return w.ToArray();
            }

            if (trimmed.StartsWith("CREATE TABLE wasp_sessions", StringComparison.OrdinalIgnoreCase))
            {
                SessionsTableCreated = true;
                var w = new Buf();
                WriteDone(w, 0xFD, 0x0000, 0);
                return w.ToArray();
            }

            if (trimmed.StartsWith("CREATE INDEX ", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("INSERT INTO wasp_sessions", StringComparison.OrdinalIgnoreCase))
            {
                var w = new Buf();
                WriteDone(w, 0xFD, 0x0010, 1);
                return w.ToArray();
            }

            if (trimmed.Contains("OUTPUT INSERTED.Id", StringComparison.OrdinalIgnoreCase))
            {
                var w = new Buf();
                // COLMETADATA: 1 column "Id" INT (0x38)
                w.WriteByte(0x81);
                w.WriteUInt16LE(1);
                w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x38); WriteBVarChar(w, "Id");
                // ROW: 1
                w.WriteByte(0xD1);
                w.WriteInt32LE(1);
                WriteDone(w, 0xFF, 0x0010, 1);
                WriteReturnStatus(w, 0);
                WriteDone(w, 0xFE, 0x0000, 0);
                return w.ToArray();
            }

            if (trimmed.Contains("VALUES (@a, 1), (@b, 0)", StringComparison.OrdinalIgnoreCase))
            {
                var w = new Buf();
                WriteDone(w, 0xFF, 0x0010, 2);
                WriteReturnStatus(w, 0);
                WriteDone(w, 0xFE, 0x0000, 0);
                return w.ToArray();
            }

            if (trimmed.Equals("SELECT_ALL_TYPES", StringComparison.OrdinalIgnoreCase))
            {
                return BuildAllTypesResponse();
            }

            if (trimmed.Equals("SELECT_NBCROW", StringComparison.OrdinalIgnoreCase))
            {
                return BuildNbcRowResponse();
            }

            if (trimmed.Equals("SELECT_STREAM", StringComparison.OrdinalIgnoreCase))
            {
                return BuildStreamResponse();
            }

            if (trimmed.Equals("SELECT 1 AS ok", StringComparison.OrdinalIgnoreCase))
            {
                var w = new Buf();
                w.WriteByte(0x81);
                w.WriteUInt16LE(1);
                w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x38); WriteBVarChar(w, "ok");
                w.WriteByte(0xD1);
                w.WriteInt32LE(1);
                WriteDone(w, 0xFD, 0x0010, 1);
                return w.ToArray();
            }

            // Default DML response (1 row affected)
            var def = new Buf();
            WriteDone(def, isRpc ? (byte)0xFF : (byte)0xFD, 0x0010, 1);
            if (isRpc)
            {
                WriteReturnStatus(def, 0);
                WriteDone(def, 0xFE, 0x0000, 0);
            }
            return def.ToArray();
        }

        private static byte[] BuildAllTypesResponse()
        {
            var w = new Buf();
            byte[] coll = [0x09, 0x04, 0xD0, 0x00, 0x34];
            w.WriteByte(0x81); // COLMETADATA
            w.WriteUInt16LE(12);

            // 0: Title NVARCHAR(100)
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0xE7); w.WriteUInt16LE(200); w.WriteBytes(coll); WriteBVarChar(w, "Title");
            // 1: Price DECIMALN(10, 2)
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x6A); w.WriteByte(9); w.WriteByte(10); w.WriteByte(2); WriteBVarChar(w, "Price");
            // 2: Done BIT
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x32); WriteBVarChar(w, "Done");
            // 3: Due DATE
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x28); WriteBVarChar(w, "Due");
            // 4: Added DATETIMEOFFSET(7)
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x2B); w.WriteByte(7); WriteBVarChar(w, "Added");
            // 5: Photo VARBINARY(MAX) PLP
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0xA5); w.WriteUInt16LE(0xFFFF); WriteBVarChar(w, "Photo");
            // 6: Score FLOAT
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x3E); WriteBVarChar(w, "Score");
            // 7: Rank TINYINT
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x30); WriteBVarChar(w, "Rank");
            // 8: Guid UNIQUEIDENTIFIER
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x24); w.WriteByte(16); WriteBVarChar(w, "Guid");
            // 9: Empty INTN(4) NULL
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x26); w.WriteByte(4); WriteBVarChar(w, "Empty");
            // 10: BigText NVARCHAR(MAX) PLP (forces multi-packet TDS response!)
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0xE7); w.WriteUInt16LE(0xFFFF); w.WriteBytes(coll); WriteBVarChar(w, "BigText");
            // 11: Money MONEYN(8)
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x6E); w.WriteByte(8); WriteBVarChar(w, "Money");

            // ROW
            w.WriteByte(0xD1);
            // 0: "Café"
            WriteNVarCharValue(w, "Café");
            // 1: 2.50m (scale=2, mantissa=250, positive=1)
            w.WriteByte(5); w.WriteByte(1); w.WriteInt32LE(250);
            // 2: false
            w.WriteByte(0);
            // 3: DATE 2026-11-20
            int dueDays = (int)(new DateTime(2026, 11, 20).Ticks / TimeSpan.TicksPerDay);
            w.WriteByte(3); w.WriteVarUIntLE((ulong)dueDays, 3);
            // 4: DATETIMEOFFSET 2026-11-16T09:30:00Z
            var added = new DateTime(2026, 11, 16, 9, 30, 0, DateTimeKind.Utc);
            long addedDays = added.Date.Ticks / TimeSpan.TicksPerDay;
            long addedTime = added.TimeOfDay.Ticks;
            w.WriteByte(10); w.WriteVarUIntLE((ulong)addedTime, 5); w.WriteVarUIntLE((ulong)addedDays, 3); w.WriteInt16LE(0);
            // 5: Photo "hi" PLP
            WritePlp(w, Encoding.UTF8.GetBytes("hi"));
            // 6: Score 0.5
            w.WriteInt64LE(BitConverter.DoubleToInt64Bits(0.5));
            // 7: Rank 3
            w.WriteByte(3);
            // 8: Guid 11223344-5566-7788-99aa-bbccddeeff00
            var guid = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");
            w.WriteByte(16); w.WriteBytes(guid.ToByteArray());
            // 9: NULL INTN
            w.WriteByte(0);
            // 10: BigText 5000x 'é' (10,000 bytes -> spans 3 TDS packets!)
            WritePlp(w, Encoding.Unicode.GetBytes(new string('é', 5000)));
            // 11: Money 123.45m (raw = 1234500, hi=0, lo=1234500)
            w.WriteByte(8); w.WriteInt32LE(0); w.WriteInt32LE(1234500);

            WriteDone(w, 0xFD, 0x0010, 1);
            return w.ToArray();
        }

        private static byte[] BuildNbcRowResponse()
        {
            var w = new Buf();
            byte[] coll = [0x09, 0x04, 0xD0, 0x00, 0x34];
            w.WriteByte(0x81);
            w.WriteUInt16LE(10);
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x26); w.WriteByte(4); WriteBVarChar(w, "c0");
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x26); w.WriteByte(4); WriteBVarChar(w, "c1");
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0xE7); w.WriteUInt16LE(100); w.WriteBytes(coll); WriteBVarChar(w, "c2");
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0xE7); w.WriteUInt16LE(100); w.WriteBytes(coll); WriteBVarChar(w, "c3");
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x68); w.WriteByte(1); WriteBVarChar(w, "c4");
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x68); w.WriteByte(1); WriteBVarChar(w, "c5");
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x6A); w.WriteByte(9); w.WriteByte(10); w.WriteByte(2); WriteBVarChar(w, "c6");
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x6A); w.WriteByte(9); w.WriteByte(10); w.WriteByte(2); WriteBVarChar(w, "c7");
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0xE7); w.WriteUInt16LE(100); w.WriteBytes(coll); WriteBVarChar(w, "c8");
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0xE7); w.WriteUInt16LE(100); w.WriteBytes(coll); WriteBVarChar(w, "c9");

            // NBCROW: null columns are c1(bit1), c3(bit3), c5(bit5), c7(bit7), c9(byte1 bit1)
            w.WriteByte(0xD2);
            w.WriteByte(0b1010_1010); // c1,c3,c5,c7 null
            w.WriteByte(0b0000_0010); // c9 null
            // Non-null values in order: c0, c2, c4, c6, c8
            w.WriteByte(4); w.WriteInt32LE(42);
            WriteNVarCharValue(w, "ok");
            w.WriteByte(1); w.WriteByte(1);
            w.WriteByte(5); w.WriteByte(1); w.WriteInt32LE(975);
            WriteNVarCharValue(w, "col8");

            WriteDone(w, 0xFD, 0x0010, 1);
            return w.ToArray();
        }

        private static byte[] BuildStreamResponse()
        {
            var w = new Buf();
            byte[] coll = [0x09, 0x04, 0xD0, 0x00, 0x34];
            w.WriteByte(0x81);
            w.WriteUInt16LE(2);
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0x38); WriteBVarChar(w, "Id");
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0xE7); w.WriteUInt16LE(100); w.WriteBytes(coll); WriteBVarChar(w, "Title");

            string[] names = ["Alpha", "Beta", "Gamma"];
            for (int i = 0; i < names.Length; i++)
            {
                w.WriteByte(0xD1);
                w.WriteInt32LE(i + 1);
                WriteNVarCharValue(w, names[i]);
            }
            WriteDone(w, 0xFD, 0x0010, names.Length);
            return w.ToArray();
        }

        private void ParseLogin7(byte[] data, out bool isSspi, out byte[] sspiBlob)
        {
            byte opt2 = data[25];
            isSspi = (opt2 & 0x80) != 0;

            ushort offUser = ReadUInt16LE(data, 40), cchUser = ReadUInt16LE(data, 42);
            ushort offPass = ReadUInt16LE(data, 44), cchPass = ReadUInt16LE(data, 46);
            ushort offDb = ReadUInt16LE(data, 68), cchDb = ReadUInt16LE(data, 70);
            ushort offSspi = ReadUInt16LE(data, 78), cbSspi = ReadUInt16LE(data, 80);
            uint cbSspiLong = ReadUInt32LE(data, 90);

            LastLoginUser = Encoding.Unicode.GetString(data, offUser, cchUser * 2);
            byte[] rawPass = new byte[cchPass * 2];
            Buffer.BlockCopy(data, offPass, rawPass, 0, rawPass.Length);
            for (int i = 0; i < rawPass.Length; i++)
            {
                byte x = (byte)(rawPass[i] ^ 0xA5);
                rawPass[i] = (byte)((x << 4) | (x >> 4));
            }
            LastLoginPassword = Encoding.Unicode.GetString(rawPass);
            LastLoginDatabase = Encoding.Unicode.GetString(data, offDb, cchDb * 2);

            int sspiLen = cbSspi == 0xFFFF ? (int)cbSspiLong : cbSspi;
            sspiBlob = new byte[sspiLen];
            if (sspiLen > 0) Buffer.BlockCopy(data, offSspi, sspiBlob, 0, sspiLen);
        }

        private static (ulong TxDesc, string Sql) ParseSqlBatch(byte[] payload)
        {
            int pos = 0;
            ulong txDesc = ParseAllHeaders(payload, ref pos);
            string sql = Encoding.Unicode.GetString(payload, pos, payload.Length - pos);
            return (txDesc, sql);
        }

        private static (ulong TxDesc, string Sql, Dictionary<string, object?> Params) ParseRpcExecuteSql(byte[] payload)
        {
            int pos = 0;
            ulong txDesc = ParseAllHeaders(payload, ref pos);
            ushort nameLen = ReadUInt16LE(payload, pos); pos += 2;
            if (nameLen == 0xFFFF)
            {
                pos += 2; // ProcID (10)
            }
            else
            {
                pos += nameLen * 2;
            }
            pos += 2; // OptionFlags

            // Param 1: @stmt
            string sql = (string)(ReadRpcParam(payload, ref pos, out _) ?? "");
            // Param 2: @params
            _ = ReadRpcParam(payload, ref pos, out _);

            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            while (pos < payload.Length)
            {
                object? val = ReadRpcParam(payload, ref pos, out string pName);
                dict[pName] = val;
            }
            return (txDesc, sql, dict);
        }

        private static object? ReadRpcParam(byte[] buf, ref int pos, out string name)
        {
            byte nameChars = buf[pos++];
            name = nameChars > 0 ? Encoding.Unicode.GetString(buf, pos, nameChars * 2) : "";
            pos += nameChars * 2;
            pos++; // statusFlags
            byte typeId = buf[pos++];
            switch (typeId)
            {
                case 0xE7: // NVARCHAR
                {
                    ushort maxLen = ReadUInt16LE(buf, pos); pos += 2;
                    pos += 5; // collation
                    if (maxLen == 0xFFFF)
                    {
                        byte[]? raw = ReadPlpFromBuf(buf, ref pos);
                        return raw is null ? null : Encoding.Unicode.GetString(raw);
                    }
                    ushort len = ReadUInt16LE(buf, pos); pos += 2;
                    if (len == 0xFFFF) return null;
                    string s = Encoding.Unicode.GetString(buf, pos, len);
                    pos += len;
                    return s;
                }
                case 0x68: // BITN
                {
                    pos++; // maxLen
                    byte len = buf[pos++];
                    if (len == 0) return null;
                    return buf[pos++] != 0;
                }
                case 0x26: // INTN
                {
                    pos++; // maxLen
                    byte len = buf[pos++];
                    if (len == 0) return null;
                    long v = len == 8 ? BitConverter.ToInt64(buf, pos) : BitConverter.ToInt32(buf, pos);
                    pos += len;
                    return v;
                }
                case 0x6D: // FLTN
                {
                    pos++; // maxLen
                    byte len = buf[pos++];
                    if (len == 0) return null;
                    double d = BitConverter.ToDouble(buf, pos);
                    pos += len;
                    return d;
                }
                case 0x6A: // DECIMALN
                {
                    pos++; // maxLen
                    pos++; // prec
                    byte scale = buf[pos++];
                    byte len = buf[pos++];
                    if (len == 0) return null;
                    bool neg = buf[pos++] == 0;
                    int lo = BitConverter.ToInt32(buf, pos);
                    int mid = BitConverter.ToInt32(buf, pos + 4);
                    int hi = BitConverter.ToInt32(buf, pos + 8);
                    pos += len - 1;
                    return new decimal(lo, mid, hi, neg, scale);
                }
                case 0xA5: // BIGVARBIN
                {
                    ushort maxLen = ReadUInt16LE(buf, pos); pos += 2;
                    if (maxLen == 0xFFFF) return ReadPlpFromBuf(buf, ref pos);
                    ushort len = ReadUInt16LE(buf, pos); pos += 2;
                    if (len == 0xFFFF) return null;
                    byte[] b = new byte[len];
                    Buffer.BlockCopy(buf, pos, b, 0, len);
                    pos += len;
                    return b;
                }
                case 0x2B: // DATETIMEOFFSETN
                {
                    byte scale = buf[pos++];
                    byte len = buf[pos++];
                    if (len == 0) return null;
                    int timeLen = len - 5;
                    ulong t = 0;
                    for (int i = 0; i < timeLen; i++) t |= ((ulong)buf[pos++]) << (i * 8);
                    ulong days = 0;
                    for (int i = 0; i < 3; i++) days |= ((ulong)buf[pos++]) << (i * 8);
                    short offsetMin = (short)(buf[pos] | (buf[pos + 1] << 8));
                    pos += 2;
                    long mult = scale == 7 ? 1 : (long)Math.Pow(10, 7 - scale);
                    long utcTicks = (long)days * TimeSpan.TicksPerDay + (long)t * mult;
                    var offset = TimeSpan.FromMinutes(offsetMin);
                    return new DateTimeOffset(utcTicks + offset.Ticks, offset);
                }
                default:
                    throw new InvalidOperationException($"Mock server unexpected RPC param type 0x{typeId:X2}");
            }
        }

        private static byte[]? ReadPlpFromBuf(byte[] buf, ref int pos)
        {
            ulong total = BitConverter.ToUInt64(buf, pos); pos += 8;
            if (total == 0xFFFFFFFFFFFFFFFFUL) return null;
            using var ms = new MemoryStream();
            while (true)
            {
                uint chunkLen = ReadUInt32LE(buf, pos); pos += 4;
                if (chunkLen == 0) break;
                ms.Write(buf, pos, (int)chunkLen);
                pos += (int)chunkLen;
            }
            return ms.ToArray();
        }

        private static ulong ParseAllHeaders(byte[] buf, ref int pos)
        {
            int totalLen = BitConverter.ToInt32(buf, pos);
            int end = pos + totalLen;
            pos += 4;
            ulong txDesc = 0;
            while (pos < end)
            {
                int hdrLen = BitConverter.ToInt32(buf, pos);
                ushort hdrType = ReadUInt16LE(buf, pos + 4);
                if (hdrType == 0x0002 && hdrLen >= 18)
                {
                    txDesc = BitConverter.ToUInt64(buf, pos + 6);
                }
                pos += hdrLen;
            }
            return txDesc;
        }

        private static byte ParsePreLoginEncrypt(byte[] data)
        {
            int pos = 0;
            while (pos < data.Length)
            {
                byte tok = data[pos++];
                if (tok == 0xFF) break;
                int off = (data[pos] << 8) | data[pos + 1];
                int len = (data[pos + 2] << 8) | data[pos + 3];
                pos += 4;
                if (tok == 0x01 && len >= 1 && off < data.Length) return data[off];
            }
            return 0x02;
        }

        private static byte[] BuildPreLoginResponse(byte encryptFlag)
        {
            var w = new Buf();
            // VERSION(0x00, off=11, len=6), ENCRYPTION(0x01, off=17, len=1), TERMINATOR(0xFF)
            w.WriteByte(0x00); w.WriteUInt16BE(11); w.WriteUInt16BE(6);
            w.WriteByte(0x01); w.WriteUInt16BE(17); w.WriteUInt16BE(1);
            w.WriteByte(0xFF);
            w.WriteBytes([16, 0, 3, 232, 0, 0]); // 16.00.1000
            w.WriteByte(encryptFlag);
            return w.ToArray();
        }

        private static byte[] BuildSspiToken(byte[] sspiBytes)
        {
            var w = new Buf();
            w.WriteByte(0xED);
            w.WriteUInt16LE((ushort)sspiBytes.Length);
            w.WriteBytes(sspiBytes);
            return w.ToArray();
        }

        private static byte[] BuildLoginAckAndDone(string db)
        {
            var w = new Buf();
            // ENVCHANGE: PacketSize 4096
            WriteEnvChangeString(w, 4, "4096", "4096");
            if (db.Length > 0) WriteEnvChangeString(w, 1, db, "master");
            // LOGINACK: version 16.00.1000 (1000 = 0x03E8)
            var ack = new Buf();
            ack.WriteByte(1); // TSQL
            ack.WriteBytes([0x74, 0x00, 0x00, 0x04]);
            WriteBVarChar(ack, "Microsoft SQL Server");
            ack.WriteBytes([16, 0, 0x03, 0xE8]);
            byte[] ackBytes = ack.ToArray();
            w.WriteByte(0xAD);
            w.WriteUInt16LE((ushort)ackBytes.Length);
            w.WriteBytes(ackBytes);
            WriteDone(w, 0xFD, 0x0000, 0);
            return w.ToArray();
        }

        private static void WriteEnvChangeString(Buf w, byte type, string newVal, string oldVal)
        {
            var inner = new Buf();
            inner.WriteByte(type);
            WriteBVarChar(inner, newVal);
            WriteBVarChar(inner, oldVal);
            byte[] bytes = inner.ToArray();
            w.WriteByte(0xE3);
            w.WriteUInt16LE((ushort)bytes.Length);
            w.WriteBytes(bytes);
        }

        private static void WriteEnvChangeBytes(Buf w, byte type, byte[] newVal, byte[] oldVal)
        {
            var inner = new Buf();
            inner.WriteByte(type);
            inner.WriteByte((byte)newVal.Length);
            inner.WriteBytes(newVal);
            inner.WriteByte((byte)oldVal.Length);
            inner.WriteBytes(oldVal);
            byte[] bytes = inner.ToArray();
            w.WriteByte(0xE3);
            w.WriteUInt16LE((ushort)bytes.Length);
            w.WriteBytes(bytes);
        }

        private static void WriteError(Buf w, int number, byte state, byte severity, string message)
        {
            var inner = new Buf();
            inner.WriteInt32LE(number);
            inner.WriteByte(state);
            inner.WriteByte(severity);
            inner.WriteUInt16LE((ushort)message.Length);
            inner.WriteBytes(Encoding.Unicode.GetBytes(message));
            WriteBVarChar(inner, "MockSqlServer");
            WriteBVarChar(inner, "");
            inner.WriteInt32LE(1);
            byte[] bytes = inner.ToArray();
            w.WriteByte(0xAA);
            w.WriteUInt16LE((ushort)bytes.Length);
            w.WriteBytes(bytes);
        }

        private static void WriteColMetaSingleNVarChar(Buf w, string colName)
        {
            byte[] coll = [0x09, 0x04, 0xD0, 0x00, 0x34];
            w.WriteByte(0x81);
            w.WriteUInt16LE(1);
            w.WriteUInt32LE(0); w.WriteUInt16LE(0); w.WriteByte(0xE7); w.WriteUInt16LE(8000); w.WriteBytes(coll);
            WriteBVarChar(w, colName);
        }

        private static void WriteNVarCharValue(Buf w, string s)
        {
            byte[] bytes = Encoding.Unicode.GetBytes(s);
            w.WriteUInt16LE((ushort)bytes.Length);
            w.WriteBytes(bytes);
        }

        private static void WritePlp(Buf w, byte[] bytes)
        {
            w.WriteInt64LE(bytes.Length);
            if (bytes.Length > 0)
            {
                w.WriteInt32LE(bytes.Length);
                w.WriteBytes(bytes);
            }
            w.WriteInt32LE(0);
        }

        private static void WriteDone(Buf w, byte token, ushort status, long rowCount)
        {
            w.WriteByte(token);
            w.WriteUInt16LE(status);
            w.WriteUInt16LE(0);
            w.WriteInt64LE(rowCount);
        }

        private static void WriteReturnStatus(Buf w, int status)
        {
            w.WriteByte(0x79);
            w.WriteInt32LE(status);
        }

        private static void WriteBVarChar(Buf w, string s)
        {
            w.WriteByte((byte)s.Length);
            if (s.Length > 0) w.WriteBytes(Encoding.Unicode.GetBytes(s));
        }

        private static (byte Type, byte[] Payload) ReadTdsMessage(Stream stream)
        {
            using var ms = new MemoryStream();
            byte pktType = 0;
            var hdr = new byte[8];
            while (true)
            {
                int r = ReadExact(stream, hdr, 0, 8);
                if (r == 0) return (0, []);
                if (r < 8) throw new IOException("Truncated TDS header.");
                pktType = hdr[0];
                byte status = hdr[1];
                int len = (hdr[2] << 8) | hdr[3];
                int payLen = len - 8;
                if (payLen > 0)
                {
                    var buf = new byte[payLen];
                    if (ReadExact(stream, buf, 0, payLen) < payLen) throw new IOException("Truncated TDS payload.");
                    ms.Write(buf, 0, payLen);
                }
                if ((status & 0x01) != 0) break;
            }
            return (pktType, ms.ToArray());
        }

        private static void SendTdsMessage(Stream stream, byte type, byte[] payload)
        {
            const int maxPayload = 4088;
            byte pktId = 1;
            int pos = 0;
            do
            {
                int chunk = Math.Min(maxPayload, payload.Length - pos);
                bool last = pos + chunk >= payload.Length;
                int total = chunk + 8;
                var pkt = new byte[total];
                pkt[0] = type;
                pkt[1] = last ? (byte)0x01 : (byte)0x00;
                pkt[2] = (byte)(total >> 8);
                pkt[3] = (byte)(total & 0xFF);
                pkt[6] = pktId++;
                if (chunk > 0) Buffer.BlockCopy(payload, pos, pkt, 8, chunk);
                stream.Write(pkt, 0, total);
                pos += chunk;
            }
            while (pos < payload.Length);
            stream.Flush();
        }

        private static int ReadExact(Stream s, byte[] buf, int off, int count)
        {
            int got = 0;
            while (got < count)
            {
                int r = s.Read(buf, off + got, count - got);
                if (r <= 0) break;
                got += r;
            }
            return got;
        }

        private static ushort ReadUInt16LE(byte[] b, int o) => (ushort)(b[o] | (b[o + 1] << 8));
        private static uint ReadUInt32LE(byte[] b, int o) => (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));

        private static X509Certificate2 CreateSelfSignedCert()
        {
            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            // Export/re-import PFX so Windows Schannel has an exportable private key handle
            byte[] pfx = ephemeral.Export(X509ContentType.Pfx);
            return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _cert?.Dispose();
            _cts.Dispose();
        }

        private sealed class Buf
        {
            private readonly MemoryStream _ms = new();
            public void WriteByte(byte v) => _ms.WriteByte(v);
            public void WriteBytes(byte[] b) { if (b.Length > 0) _ms.Write(b, 0, b.Length); }
            public void WriteUInt16LE(ushort v) { _ms.WriteByte((byte)v); _ms.WriteByte((byte)(v >> 8)); }
            public void WriteInt16LE(short v) => WriteUInt16LE(unchecked((ushort)v));
            public void WriteUInt16BE(ushort v) { _ms.WriteByte((byte)(v >> 8)); _ms.WriteByte((byte)v); }
            public void WriteUInt32LE(uint v)
            {
                _ms.WriteByte((byte)v); _ms.WriteByte((byte)(v >> 8));
                _ms.WriteByte((byte)(v >> 16)); _ms.WriteByte((byte)(v >> 24));
            }
            public void WriteInt32LE(int v) => WriteUInt32LE(unchecked((uint)v));
            public void WriteInt64LE(long v)
            {
                WriteUInt32LE((uint)(v & 0xFFFFFFFF));
                WriteUInt32LE((uint)((ulong)v >> 32));
            }
            public void WriteVarUIntLE(ulong v, int count)
            {
                for (int i = 0; i < count; i++) _ms.WriteByte((byte)((v >> (i * 8)) & 0xFF));
            }
            public byte[] ToArray() => _ms.ToArray();
        }

        private sealed class ServerTdsTlsStream(Stream inner) : Stream
        {
            private byte[] _rx = [];
            private int _rxPos, _rxLen;
            private byte _pktId = 1;
            public bool HandshakeComplete { get; set; }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => inner.Flush();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_rxPos < _rxLen)
                {
                    int take = Math.Min(count, _rxLen - _rxPos);
                    Buffer.BlockCopy(_rx, _rxPos, buffer, offset, take);
                    _rxPos += take;
                    return take;
                }
                if (HandshakeComplete) return inner.Read(buffer, offset, count);

                var hdr = new byte[8];
                int got = ReadExact(inner, hdr, 0, 8);
                if (got == 0) return 0;
                int payLen = ((hdr[2] << 8) | hdr[3]) - 8;
                _rx = new byte[payLen];
                if (payLen > 0) ReadExact(inner, _rx, 0, payLen);
                _rxPos = 0; _rxLen = payLen;
                int n = Math.Min(count, _rxLen);
                Buffer.BlockCopy(_rx, 0, buffer, offset, n);
                _rxPos = n;
                return n;
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                if (HandshakeComplete)
                {
                    inner.Write(buffer, offset, count);
                    return;
                }
                int total = count + 8;
                var pkt = new byte[total];
                pkt[0] = 0x12; // PRELOGIN
                pkt[1] = 0x01; // EOM
                pkt[2] = (byte)(total >> 8);
                pkt[3] = (byte)(total & 0xFF);
                pkt[6] = _pktId++;
                Buffer.BlockCopy(buffer, offset, pkt, 8, count);
                inner.Write(pkt, 0, total);
                inner.Flush();
            }
        }

        private sealed unsafe class SspiServerAcceptor : IDisposable
        {
            private const uint SECPKG_CRED_INBOUND = 1;
            private const uint SECURITY_NATIVE_DREP = 0x10;
            private const uint ASC_REQ_ALLOCATE_MEMORY = 0x00000100;
            private const uint ASC_REQ_CONNECTION = 0x00000800;
            private const uint SECBUFFER_TOKEN = 2;
            private const int SEC_E_OK = 0;
            private const int SEC_I_CONTINUE_NEEDED = 0x00090312;

            [DllImport("secur32.dll")]
            private static extern int AcquireCredentialsHandleW(
                char* principal, char* package, uint credentialUse, void* logonId, void* authData,
                void* getKeyFn, void* getKeyArg, long* credential, long* expiry);

            [DllImport("secur32.dll")]
            private static extern int AcceptSecurityContext(
                long* credential, long* context, void* input, uint contextReq, uint targetDataRep,
                long* newContext, void* output, uint* contextAttr, long* expiry);

            [DllImport("secur32.dll")]
            private static extern int DeleteSecurityContext(long* context);

            [DllImport("secur32.dll")]
            private static extern int FreeCredentialsHandle(long* credential);

            [DllImport("secur32.dll")]
            private static extern int FreeContextBuffer(void* contextBuffer);

            private long _credLo, _credHi;
            private bool _hasCred;
            private long _ctxLo, _ctxHi;
            private bool _hasCtx;

            public SspiServerAcceptor()
            {
                long* cred = stackalloc long[2];
                long expiry = 0;
                string pkg = "Negotiate";
                int status;
                fixed (char* pPkg = pkg)
                {
                    status = AcquireCredentialsHandleW(null, pPkg, SECPKG_CRED_INBOUND, null, null, null, null, cred, &expiry);
                }
                if (status != SEC_E_OK)
                    throw new InvalidOperationException($"Server AcquireCredentialsHandleW failed: 0x{unchecked((uint)status):x8}");
                _credLo = cred[0]; _credHi = cred[1]; _hasCred = true;
            }

            public byte[] Accept(byte[] clientToken, out bool complete)
            {
                long* cred = stackalloc long[2]; cred[0] = _credLo; cred[1] = _credHi;
                long* ctx = stackalloc long[2]; ctx[0] = _ctxLo; ctx[1] = _ctxHi;

                byte* inBuf = stackalloc byte[16];
                byte* inDesc = stackalloc byte[16];
                byte* outBuf = stackalloc byte[16];
                *(uint*)(outBuf + 0) = 0;
                *(uint*)(outBuf + 4) = SECBUFFER_TOKEN;
                *(void**)(outBuf + 8) = null;
                byte* outDesc = stackalloc byte[16];
                *(uint*)(outDesc + 0) = 0;
                *(uint*)(outDesc + 4) = 1;
                *(void**)(outDesc + 8) = outBuf;

                uint attr = 0;
                long expiry = 0;
                int status;
                fixed (byte* pIn = clientToken)
                {
                    *(uint*)(inBuf + 0) = (uint)clientToken.Length;
                    *(uint*)(inBuf + 4) = SECBUFFER_TOKEN;
                    *(void**)(inBuf + 8) = pIn;
                    *(uint*)(inDesc + 0) = 0;
                    *(uint*)(inDesc + 4) = 1;
                    *(void**)(inDesc + 8) = inBuf;

                    status = AcceptSecurityContext(
                        cred, _hasCtx ? ctx : null, inDesc,
                        ASC_REQ_ALLOCATE_MEMORY | ASC_REQ_CONNECTION,
                        SECURITY_NATIVE_DREP, ctx, outDesc, &attr, &expiry);
                }

                if (status == SEC_E_OK || status == SEC_I_CONTINUE_NEEDED)
                {
                    _ctxLo = ctx[0]; _ctxHi = ctx[1]; _hasCtx = true;
                }

                byte[] result = [];
                uint outLen = *(uint*)(outBuf + 0);
                void* outPtr = *(void**)(outBuf + 8);
                if (outPtr != null)
                {
                    try
                    {
                        if (outLen > 0)
                        {
                            result = new byte[outLen];
                            new ReadOnlySpan<byte>(outPtr, (int)outLen).CopyTo(result);
                        }
                    }
                    finally
                    {
                        FreeContextBuffer(outPtr);
                    }
                }

                complete = status == SEC_E_OK;
                if (status != SEC_E_OK && status != SEC_I_CONTINUE_NEEDED)
                    throw new InvalidOperationException($"AcceptSecurityContext failed: 0x{unchecked((uint)status):x8}");
                return result;
            }

            public void Dispose()
            {
                if (_hasCtx)
                {
                    long* ctx = stackalloc long[2]; ctx[0] = _ctxLo; ctx[1] = _ctxHi;
                    DeleteSecurityContext(ctx);
                    _hasCtx = false;
                }
                if (_hasCred)
                {
                    long* cred = stackalloc long[2]; cred[0] = _credLo; cred[1] = _credHi;
                    FreeCredentialsHandle(cred);
                    _hasCred = false;
                }
            }
        }
    }
}
