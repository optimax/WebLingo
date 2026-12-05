using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using WebLingo.Data.Native;
using WebLingo.Platform.Abstractions;
using WebLingo.Platform.DotNet;
using Xunit;

namespace WebLingo.Native.Tests;

/// <summary>
/// Unit and native end-to-end tests for the pure Native C# MySQL wire-protocol driver (<see cref="NativeMySql"/>),
/// verified both directly under CLR (<see cref="NativeDatabases"/>) and natively through <c>weblingo.exe</c> and
/// <c>wasp.exe</c> against an in-process MySQL v10 wire-protocol mock server.
/// </summary>
public sealed class NativeMySqlTests
{
    [Fact]
    public void HandshakeAuthModesAndLegacyEofWork()
    {
        // 1. mysql_native_password
        using (var server = new MockMySqlServer(MockAuthMode.NativePassword, password: "s3cr3t!"))
        {
            var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
            using var conn = dbs.Open(server.ConnectionString("shop", password: "s3cr3t!", sslMode: "None"));
            Assert.Equal("mysql", conn.Provider);
            Assert.Equal("8.4.3-weblingo-mock", conn.ServerVersion);
            var rows = conn.Query("SELECT 1 AS ok", [], null);
            Assert.Equal(1L, rows.Rows[0][0]);

            var badPw = Assert.Throws<WebLingoDatabaseException>(() =>
                dbs.Open(server.ConnectionString("shop", password: "wrong", sslMode: "None", pooling: false)));
            Assert.Equal(WebLingoDatabaseErrorKind.Failed, badPw.Kind);
            Assert.Contains("Access denied", badPw.Message, StringComparison.Ordinal);
        }

        // 2. caching_sha2_password fast-auth (0x03)
        using (var server = new MockMySqlServer(MockAuthMode.CachingSha2Fast, password: "fast-pass"))
        {
            var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
            using var conn = dbs.Open(server.ConnectionString("shop", password: "fast-pass", sslMode: "None"));
            var rows = conn.Query("SELECT 1 AS ok", [], null);
            Assert.Equal(1L, rows.Rows[0][0]);
        }

        // 3. caching_sha2_password full-auth (0x04) cleartext
        using (var server = new MockMySqlServer(MockAuthMode.CachingSha2Full, password: "full-pass"))
        {
            var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
            using var conn = dbs.Open(server.ConnectionString("shop", password: "full-pass", sslMode: "None"));
            var rows = conn.Query("SELECT 1 AS ok", [], null);
            Assert.Equal(1L, rows.Rows[0][0]);
        }

        // 4. AuthSwitchRequest (0xFE) from caching_sha2_password -> mysql_native_password
        using (var server = new MockMySqlServer(MockAuthMode.AuthSwitchToNative, password: "switch-pass"))
        {
            var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
            using var conn = dbs.Open(server.ConnectionString("shop", password: "switch-pass", sslMode: "None"));
            var rows = conn.Query("SELECT 1 AS ok", [], null);
            Assert.Equal(1L, rows.Rows[0][0]);
        }

        // 5. Legacy server without CLIENT_DEPRECATE_EOF (uses intermediate and trailing EOF packets)
        using (var server = new MockMySqlServer(MockAuthMode.NativePassword, password: "pw", deprecateEof: false))
        {
            var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
            using var conn = dbs.Open(server.ConnectionString("shop", password: "pw", sslMode: "None"));
            conn.Execute("CREATE TABLE T (Id INT PRIMARY KEY)", [], null);
            conn.Execute("INSERT INTO T VALUES (@id)", [new("id", 7L)], null);
            var rows = conn.Query("SELECT Id FROM T WHERE Id = @id", [new("id", 7L)], null);
            Assert.Single(rows.Rows);
            Assert.Equal(7L, rows.Rows[0][0]);
        }
    }

    [Fact]
    public void TlsUpgradeAndCachingSha2FullAuthOverSslWork()
    {
        using var cert = CreateSelfSignedCert();
        using var server = new MockMySqlServer(MockAuthMode.CachingSha2Full, password: "tls-secret", tlsCertificate: cert);
        var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());

        using (var conn = dbs.Open(server.ConnectionString("shop", password: "tls-secret", sslMode: "Required", pooling: false)))
        {
            Assert.True(server.LastConnectionUsedTls);
            var rows = conn.Query("SELECT @v AS val", [new("v", "secure-café")], null);
            Assert.Equal("secure-café", rows.Rows[0][0]);
        }

        // Non-TLS server rejects SslMode=Required
        using var plainServer = new MockMySqlServer(MockAuthMode.NativePassword, password: "pw");
        var noTls = Assert.Throws<WebLingoDatabaseException>(() =>
            dbs.Open(plainServer.ConnectionString("shop", password: "pw", sslMode: "Required", pooling: false)));
        Assert.Equal(WebLingoDatabaseErrorKind.Failed, noTls.Kind);
        Assert.Contains("SSL/TLS", noTls.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AllTypesPreparedAndTextQueriesAndLastInsertIdWork()
    {
        using var server = new MockMySqlServer(MockAuthMode.NativePassword, password: "pw");
        var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
        using var conn = dbs.Open(server.ConnectionString("shop", password: "pw", sslMode: "None"));

        conn.Execute(
            "CREATE TABLE Items (Id INT AUTO_INCREMENT PRIMARY KEY, Title VARCHAR(100) NOT NULL, Price DECIMAL(10, 2) NULL, " +
            "Done BOOLEAN NOT NULL, Due DATE NULL, Added DATETIME(3) NULL, Photo BLOB NULL, Score DOUBLE NULL, " +
            "Stars TINYINT UNSIGNED NULL) CHARACTER SET utf8mb4", [], null);

        var due = new DateTimeOffset(new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Local));
        var added = new DateTimeOffset(2026, 11, 16, 9, 30, 0, TimeSpan.Zero);
        byte[] photo = Encoding.UTF8.GetBytes("hi");

        long inserted1 = conn.Execute(
            "INSERT INTO Items (Title, Price, Done, Due, Added, Photo, Score, Stars) " +
            "VALUES (@title, @price, @done, @due, @added, @photo, @score, @stars)",
            [
                new("title", "Café"),
                new("price", 2.50m),
                new("done", false),
                new("due", due),
                new("added", added),
                new("photo", photo),
                new("score", 0.5d),
                new("stars", 3L)
            ],
            null);
        Assert.Equal(1L, inserted1);

        var idRows = conn.Query("SELECT LAST_INSERT_ID() AS Id", [], null);
        Assert.Equal(1L, idRows.Rows[0][0]);

        long inserted2 = conn.Execute(
            "INSERT INTO Items (Title, Done) VALUES (@a, TRUE), (@b, FALSE)",
            [new("a", "Tea"), new("b", "Cake")],
            null);
        Assert.Equal(2L, inserted2);

        // Parameterized query -> COM_STMT_PREPARE / COM_STMT_EXECUTE (binary resultset)
        var item = conn.Query(
            "SELECT Title, Price, Done, Photo, Score, Stars, Due, Added FROM Items WHERE Id = @id",
            [new("id", 1L)],
            null);
        Assert.Single(item.Rows);
        Assert.Equal("Café", item.Rows[0][0]);
        Assert.Equal(2.50m, item.Rows[0][1]);
        Assert.Equal(false, item.Rows[0][2]);
        Assert.Equal(photo, (byte[])item.Rows[0][3]!);
        Assert.Equal(0.5d, item.Rows[0][4]);
        Assert.Equal(3L, item.Rows[0][5]);
        Assert.Equal(due, item.Rows[0][6]);
        Assert.Equal(added, item.Rows[0][7]);

        // Parameterless query -> COM_QUERY (text resultset) with NULL values too
        var allText = conn.Query("SELECT Title, Price, Done, Photo, Score, Stars FROM Items ORDER BY Id", [], null);
        Assert.Equal(3, allText.Rows.Count);
        Assert.Equal("Café", allText.Rows[0][0]);
        Assert.Equal(2.50m, allText.Rows[0][1]);
        Assert.Equal(false, allText.Rows[0][2]);
        Assert.Equal(photo, (byte[])allText.Rows[0][3]!);
        Assert.Equal(0.5d, allText.Rows[0][4]);
        Assert.Equal(3L, allText.Rows[0][5]);
        Assert.Equal("Tea", allText.Rows[1][0]);
        Assert.Null(allText.Rows[1][1]);
        Assert.Equal(true, allText.Rows[1][2]);
        Assert.Null(allText.Rows[1][3]);

        // Parameter rewriter skips quotes, backticks, comments, and @@system_vars
        var (rewritten, bound) = NativeMySql.RewriteParameters(
            "SELECT '@x', \"@x\", `@x`, @@version, @x, @y -- @x\n# @y\n/* @x */ WHERE a = @x",
            [new("x", 42L), new("y", "ok")]);
        Assert.Equal("SELECT '@x', \"@x\", `@x`, @@version, ?, ? -- @x\n# @y\n/* @x */ WHERE a = ?", rewritten);
        Assert.Equal(new object?[] { 42L, "ok", 42L }, bound);
    }

    [Fact]
    public void TransactionsIsolationLevelsErrorsAndStreamingCursorsWork()
    {
        using var server = new MockMySqlServer(MockAuthMode.NativePassword, password: "pw");
        var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
        using var conn = (IWebLingoStreamingDatabaseConnection)dbs.Open(server.ConnectionString("shop", password: "pw", sslMode: "None"));

        conn.Execute("CREATE TABLE T (Id INT PRIMARY KEY) ENGINE = InnoDB", [], null);
        conn.Execute("INSERT INTO T VALUES (1)", [], null);

        // Rollback on duplicate key error
        conn.Begin(null);
        conn.Execute("INSERT INTO T VALUES (2)", [], null);
        var dup = Assert.Throws<WebLingoDatabaseException>(() => conn.Execute("INSERT INTO T VALUES (1)", [], null));
        Assert.Equal(WebLingoDatabaseErrorKind.Failed, dup.Kind);
        Assert.Contains("Duplicate entry", dup.Message, StringComparison.Ordinal);
        conn.Rollback();
        Assert.Equal(1L, conn.Query("SELECT COUNT(*) AS n FROM T", [], null).Rows[0][0]);

        // Serializable transaction commit
        conn.Begin("serializable");
        conn.Execute("INSERT INTO T VALUES (3)", [], null);
        conn.Commit();
        Assert.Contains("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE", server.RecordedQueries);

        // Other supported isolation levels
        conn.Begin("readCommitted");
        conn.Rollback();
        conn.Begin("readUncommitted");
        conn.Rollback();
        conn.Begin("repeatableRead");
        conn.Rollback();
        conn.Begin("snapshot");
        conn.Rollback();
        Assert.Contains("SET TRANSACTION ISOLATION LEVEL READ COMMITTED", server.RecordedQueries);
        Assert.Contains("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED", server.RecordedQueries);
        Assert.Contains("SET TRANSACTION ISOLATION LEVEL REPEATABLE READ", server.RecordedQueries);
        Assert.Contains("START TRANSACTION WITH CONSISTENT SNAPSHOT", server.RecordedQueries);

        // ERR_Packet ends with '.'
        var missing = Assert.Throws<WebLingoDatabaseException>(() => conn.Query("SELECT * FROM Nowhere", [], null));
        Assert.Equal(WebLingoDatabaseErrorKind.Failed, missing.Kind);
        Assert.Equal("Table 'shop.nowhere' doesn't exist.", missing.Message);

        // Streaming cursor (full read and early dispose draining stream cleanly)
        using (var cursor = conn.OpenRows("SELECT Id FROM T ORDER BY Id", [], null))
        {
            Assert.Equal(["Id"], cursor.Columns);
            // Concurrent command while cursor open is rejected
            var busy = Assert.Throws<WebLingoDatabaseException>(() => conn.Query("SELECT 1 AS ok", [], null));
            Assert.Equal(WebLingoDatabaseErrorKind.Invalid, busy.Kind);

            Assert.Equal(1L, cursor.Next()![0]);
            Assert.Equal(3L, cursor.Next()![0]);
            Assert.Null(cursor.Next());
        }

        // Early dispose of cursor drains unread rows so connection remains usable
        using (var cursor = conn.OpenRows("SELECT Id FROM T ORDER BY Id", [], null))
        {
            Assert.Equal(1L, cursor.Next()![0]);
        }
        Assert.Equal(2L, conn.Query("SELECT COUNT(*) AS n FROM T", [], null).Rows[0][0]);
    }

    [Fact]
    public void ConnectionGatePoolingAndSiteSuppliedRefusalWork()
    {
        using var server = new MockMySqlServer(MockAuthMode.NativePassword, password: "pw");
        string pooledCs = server.ConnectionString("shop", password: "pw", sslMode: "None", maxPoolSize: 2, pooling: true);
        string unpooledCs = server.ConnectionString("shop", password: "pw", sslMode: "None", pooling: false);

        var dbs = new NativeDatabases(new Dictionary<string, string>
        {
            ["pooled"] = pooledCs,
            ["unpooled"] = unpooledCs,
            ["bad"] = "mysql:Nonsense=1",
            ["noserver"] = "mysql:Database=shop"
        }, Path.GetTempPath());

        // Validation errors match DotNetDatabases contracts
        var bad = Assert.Throws<WebLingoDatabaseException>(() => dbs.Open("bad"));
        Assert.Equal(WebLingoDatabaseErrorKind.Invalid, bad.Kind);
        Assert.StartsWith("invalid MySQL connection string:", bad.Message, StringComparison.Ordinal);

        var noServer = Assert.Throws<WebLingoDatabaseException>(() => dbs.Open("noserver"));
        Assert.Equal(WebLingoDatabaseErrorKind.Invalid, noServer.Kind);
        Assert.Equal("a MySQL connection string names its server, as Server=name does", noServer.Message);

        // Site-supplied refusal
        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-mysql-site-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var site = new NativeDatabases(new Dictionary<string, string>(), tempDir)
            {
                Files = new DotNetFileCapabilities(tempDir, [], [])
            };
            var refused = Assert.Throws<WebLingoDatabaseException>(() => site.Open("mysql:Server=localhost"));
            Assert.Equal(WebLingoDatabaseErrorKind.NotAllowed, refused.Kind);
            Assert.Equal("a site opens MySQL by a name in wasp.config", refused.Message);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }

        // ConnectionGate respects Maximum Pool Size=2
        var gate = dbs.Gate("pooled");
        Assert.NotNull(gate);
        Assert.Equal(int.MaxValue, gate!.Room);

        int freedCount = 0;
        gate.WhenFreed(() => Interlocked.Increment(ref freedCount));

        Assert.True(gate.TryEnter());
        using (var c1 = dbs.Open("pooled", gate))
        {
            Assert.Equal(1, gate.Room);
            Assert.True(gate.TryEnter());
            using (var c2 = dbs.Open("pooled", gate))
            {
                Assert.Equal(0, gate.Room);
                Assert.False(gate.TryEnter());
            }
            Assert.Equal(1, gate.Room);
            Assert.True(freedCount >= 1);
        }
        Assert.Equal(2, gate.Room);

        // Pooled reuse: opening again reuses an idle connection (still 2 total TCP connections)
        int acceptedBefore = server.TotalConnectionsAccepted;
        using (var c3 = dbs.Open("pooled"))
        {
            Assert.Equal(1L, c3.Query("SELECT 1 AS ok", [], null).Rows[0][0]);
        }
        Assert.Equal(acceptedBefore, server.TotalConnectionsAccepted);

        // Pooling=false -> Room == int.MaxValue and opens a new TCP connection each time
        var unpooledGate = dbs.Gate("unpooled");
        Assert.NotNull(unpooledGate);
        using (var u1 = dbs.Open("unpooled"))
        {
            Assert.Equal(int.MaxValue, unpooledGate!.Room);
            Assert.Equal(1L, u1.Query("SELECT 1 AS ok", [], null).Rows[0][0]);
        }
        int afterFirstUnpooled = server.TotalConnectionsAccepted;
        using (var u2 = dbs.Open("unpooled"))
        {
            Assert.Equal(1L, u2.Query("SELECT 1 AS ok", [], null).Rows[0][0]);
        }
        Assert.Equal(afterFirstUnpooled + 1, server.TotalConnectionsAccepted);
    }

    [NativeBinariesFact]
    public void NativeWebLingoMySqlStatementsTypesTransactionsAndErrorsWork()
    {
        using var server = new MockMySqlServer(MockAuthMode.NativePassword, password: "pw");
        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-native-mysql-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var config = new
            {
                databases = new Dictionary<string, string>
                {
                    ["shop"] = server.ConnectionString("shop", password: "pw", sslMode: "None")
                }
            };
            File.WriteAllText(Path.Combine(tempDir, "weblingo.config"), JsonSerializer.Serialize(config));

            var script = Path.Combine(tempDir, "mysql_e2e.wlg");
            File.WriteAllText(script, """
                import { writeLn } from "std:console";
                import { Database } from "std:db";
                import { Bytes } from "std:bytes";
                import { DateTime } from "std:datetime";

                using (var db = await Database.open("shop")) {
                  await db.execute("CREATE TABLE Items (Id INT AUTO_INCREMENT PRIMARY KEY, Title VARCHAR(100) NOT NULL, Price DECIMAL(10, 2) NULL, " +
                                   "Done BOOLEAN NOT NULL, Due DATE NULL, Added DATETIME(3) NULL, Photo BLOB NULL, Score DOUBLE NULL, " +
                                   "Stars TINYINT UNSIGNED NULL) CHARACTER SET utf8mb4");
                  writeLn(await db.execute("INSERT INTO Items (Title, Price, Done, Due, Added, Photo, Score, Stars) " +
                                           "VALUES (@title, @price, @done, @due, @added, @photo, @score, @stars)",
                    { title: "Café", price: 2.50m, done: false, due: DateTime.local(2026, 11, 20), added: DateTime.utc(2026, 11, 16, 9, 30),
                      photo: Bytes.from("hi"), score: 0.5, stars: 3 }));
                  var id = (await db.query("SELECT LAST_INSERT_ID() AS Id"))[0]["Id"];
                  writeLn(id);
                  writeLn(await db.execute("INSERT INTO Items (Title, Done) VALUES (@a, TRUE), (@b, FALSE)", { a: "Tea", b: "Cake" }));
                  writeLn((await db.query("SELECT Title, Price, Done, Photo, Score, Stars FROM Items WHERE Id = @id", { id: id }))[0]);
                  var row = (await db.query("SELECT Due, Added FROM Items WHERE Id = @id", { id: id }))[0];
                  writeLn([row["Due"] == DateTime.local(2026, 11, 20), row["Added"] == DateTime.utc(2026, 11, 16, 9, 30)]);
                  writeLn(await db.query("SELECT Title FROM Items WHERE Done = @done ORDER BY Id", { done: false }));
                  writeLn([db.provider, db.serverVersion.length > 0]);

                  var streamed = [];
                  using (var cursor = await db.rows("SELECT Title FROM Items ORDER BY Id")) {
                    var r = await cursor.next();
                    while (r != null) {
                      streamed.push(r["Title"]);
                      r = await cursor.next();
                    }
                  }
                  writeLn(streamed);

                  await db.execute("CREATE TABLE T (Id INT PRIMARY KEY) ENGINE = InnoDB");
                  await db.execute("INSERT INTO T VALUES (1)");
                  try {
                    await db.transaction(async () => { await db.execute("INSERT INTO T VALUES (2)"); await db.execute("INSERT INTO T VALUES (1)"); });
                  } catch (DatabaseError e) {
                    writeLn([e.code, e.message.contains("Duplicate entry")]);
                  }
                  writeLn(await db.query("SELECT COUNT(*) AS n FROM T"));
                  await db.transaction(async () => { await db.execute("INSERT INTO T VALUES (3)"); }, { isolation: "serializable" });
                  writeLn(await db.query("SELECT Id FROM T ORDER BY Id"));
                  try { await db.query("SELECT * FROM Nowhere"); } catch (DatabaseError e) { writeLn(e.message); }
                }
                """);

            var native = RunProcess(NativeTestEnvironment.NativeWebLingoExe, ["run", script], tempDir);
            Assert.True(native.ExitCode == 0, $"native weblingo exit {native.ExitCode}\nSTDOUT:\n{native.StdOut}\nSTDERR:\n{native.StdErr}");
            string expected =
                "1\n1\n2\n" +
                "{\"Title\": \"Café\", \"Price\": 2.5m, \"Done\": false, \"Photo\": Bytes:[104, 105], \"Score\": 0.5, \"Stars\": 3}\n" +
                "[true, true]\n" +
                "[{\"Title\": \"Café\"}, {\"Title\": \"Cake\"}]\n" +
                "[\"mysql\", true]\n" +
                "[\"Café\", \"Tea\", \"Cake\"]\n" +
                "[\"WL3015\", true]\n" +
                "[{\"n\": 1}]\n" +
                "[{\"Id\": 1}, {\"Id\": 3}]\n" +
                "Table 'shop.nowhere' doesn't exist.\n";
            Assert.Equal(expected, native.StdOut.Replace("\r\n", "\n"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeWebLingoMySqlTlsAndAuthSwitchWork()
    {
        using var cert = CreateSelfSignedCert();
        using var tlsServer = new MockMySqlServer(MockAuthMode.CachingSha2Full, password: "tls-pw", tlsCertificate: cert);
        using var switchServer = new MockMySqlServer(MockAuthMode.AuthSwitchToNative, password: "sw-pw");
        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-native-mysql-tls-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var config = new
            {
                databases = new Dictionary<string, string>
                {
                    ["tlsdb"] = tlsServer.ConnectionString("shop", password: "tls-pw", sslMode: "Required", pooling: false),
                    ["swdb"] = switchServer.ConnectionString("shop", password: "sw-pw", sslMode: "None", pooling: false)
                }
            };
            File.WriteAllText(Path.Combine(tempDir, "weblingo.config"), JsonSerializer.Serialize(config));

            var script = Path.Combine(tempDir, "tls_auth.wlg");
            File.WriteAllText(script, """
                import { writeLn } from "std:console";
                import { Database } from "std:db";

                using (var db1 = await Database.open("tlsdb")) {
                  writeLn((await db1.query("SELECT @v AS val", { v: "tls-ok" }))[0]["val"]);
                }
                using (var db2 = await Database.open("swdb")) {
                  writeLn((await db2.query("SELECT @v AS val", { v: "switch-ok" }))[0]["val"]);
                }
                """);

            var native = RunProcess(NativeTestEnvironment.NativeWebLingoExe, ["run", script], tempDir);
            Assert.True(native.ExitCode == 0, $"native weblingo exit {native.ExitCode}\nSTDOUT:\n{native.StdOut}\nSTDERR:\n{native.StdErr}");
            Assert.Equal("tls-ok\nswitch-ok\n", native.StdOut.Replace("\r\n", "\n"));
            Assert.True(tlsServer.LastConnectionUsedTls);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeWaspSessionsCreateWorksOnMySql()
    {
        using var server = new MockMySqlServer(MockAuthMode.NativePassword, password: "secret");
        var tempDir = Path.Combine(Path.GetTempPath(), $"wasp-native-mysql-sessions-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var config = new
            {
                databases = new Dictionary<string, string>
                {
                    ["main"] = server.ConnectionString("shop", password: "secret", sslMode: "None")
                },
                sessions = new { store = "database", database = "main", table = "wasp_sessions" }
            };
            File.WriteAllText(Path.Combine(tempDir, "wasp.config"), JsonSerializer.Serialize(config));

            var create = RunProcess(NativeTestEnvironment.NativeWaspExe, ["sessions", "create", "--root", tempDir], tempDir);
            Assert.True(create.ExitCode == 0, $"wasp sessions create failed ({create.ExitCode}):\n{create.StdOut}\n{create.StdErr}");
            Assert.Contains("made the table of sessions 'wasp_sessions'", create.StdOut, StringComparison.Ordinal);

            var again = RunProcess(NativeTestEnvironment.NativeWaspExe, ["sessions", "create", "--root", tempDir], tempDir);
            Assert.True(again.ExitCode == 0, $"wasp sessions create (2nd) failed ({again.ExitCode}):\n{again.StdOut}\n{again.StdErr}");
            Assert.Contains("already", again.StdOut, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static X509Certificate2 CreateSelfSignedCert()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        san.AddDnsName("localhost");
        req.CertificateExtensions.Add(san.Build());
        using var created = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }

    private static (int ExitCode, string StdOut, string StdErr) RunProcess(string fileName, string[] args, string workingDirectory)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start '{fileName}'.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(30_000), $"Process timed out: {fileName} {string.Join(' ', args)}");
        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private enum MockAuthMode
    {
        NativePassword,
        CachingSha2Fast,
        CachingSha2Full,
        AuthSwitchToNative
    }

    /// <summary>
    /// Faithful in-process MySQL v10 wire-protocol mock server on <c>127.0.0.1:0</c> supporting HandshakeV10,
    /// <c>SSLRequest</c> TLS upgrade, <c>mysql_native_password</c>, <c>caching_sha2_password</c> (fast + full auth),
    /// <c>AuthSwitchRequest</c>, <c>COM_PING</c>, <c>COM_QUIT</c>, <c>COM_QUERY</c>, and prepared statements
    /// (<c>COM_STMT_PREPARE</c>/<c>COM_STMT_EXECUTE</c>/<c>COM_STMT_CLOSE</c>) with both text and binary resultsets.
    /// </summary>
    private sealed class MockMySqlServer : IDisposable
    {
        private const uint ClientLongPassword = 0x0000_0001u;
        private const uint ClientLongFlag = 0x0000_0004u;
        private const uint ClientConnectWithDb = 0x0000_0008u;
        private const uint ClientProtocol41 = 0x0000_0200u;
        private const uint ClientSsl = 0x0000_0800u;
        private const uint ClientTransactions = 0x0000_2000u;
        private const uint ClientSecureConnection = 0x0000_8000u;
        private const uint ClientPluginAuth = 0x0008_0000u;
        private const uint ClientDeprecateEof = 0x0100_0000u;

        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly MockAuthMode _authMode;
        private readonly string _expectedPassword;
        private readonly bool _deprecateEof;
        private readonly X509Certificate2? _tlsCert;
        private readonly Task _acceptLoop;

        private readonly object _dbLock = new();
        private readonly List<ItemRow> _items = [];
        private long _nextItemId = 1;
        private readonly List<long> _tRows = [];
        private bool _sessionsTableExists;
        private readonly Dictionary<string, string> _sessionsData = new(StringComparer.Ordinal);
        private int _totalConnections;
        private volatile bool _lastConnectionUsedTls;

        public ConcurrentQueue<string> RecordedQueries { get; } = new();
        public int Port { get; }
        public int TotalConnectionsAccepted => Volatile.Read(ref _totalConnections);
        public bool LastConnectionUsedTls => _lastConnectionUsedTls;

        private sealed class ItemRow
        {
            public long Id;
            public string Title = "";
            public decimal? Price;
            public bool Done;
            public DateTime? Due;
            public DateTime? Added;
            public byte[]? Photo;
            public double? Score;
            public byte? Stars;
        }

        public MockMySqlServer(
            MockAuthMode authMode,
            string password,
            bool deprecateEof = true,
            X509Certificate2? tlsCertificate = null)
        {
            _authMode = authMode;
            _expectedPassword = password;
            _deprecateEof = deprecateEof;
            _tlsCert = tlsCertificate;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public string ConnectionString(
            string database,
            string password,
            string sslMode = "None",
            int? maxPoolSize = null,
            bool? pooling = null)
        {
            var sb = new StringBuilder();
            sb.Append($"mysql:Server=127.0.0.1;Port={Port};User ID=root;Password={password};Database={database};SslMode={sslMode}");
            if (maxPoolSize is { } max) sb.Append($";Maximum Pool Size={max}");
            if (pooling is { } p) sb.Append($";Pooling={p}");
            return sb.ToString();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                Interlocked.Increment(ref _totalConnections);
                _ = Task.Run(() => HandleClient(client));
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                client.NoDelay = true;
                Stream stream = client.GetStream();
                bool useTls = false;
                try
                {
                    byte[] nonce = RandomNumberGenerator.GetBytes(20);
                    for (int i = 0; i < nonce.Length; i++)
                    {
                        if (nonce[i] == 0) nonce[i] = 0x41;
                    }

                    string advertisedPlugin = _authMode switch
                    {
                        MockAuthMode.NativePassword => "mysql_native_password",
                        _ => "caching_sha2_password"
                    };

                    uint serverCaps = ClientLongPassword | ClientLongFlag | ClientConnectWithDb | ClientProtocol41
                        | ClientTransactions | ClientSecureConnection | ClientPluginAuth;
                    if (_deprecateEof) serverCaps |= ClientDeprecateEof;
                    if (_tlsCert is not null) serverCaps |= ClientSsl;

                    WritePacket(stream, BuildHandshakeV10("8.4.3-weblingo-mock", serverCaps, nonce, advertisedPlugin), 0);

                    byte[] first = ReadPacket(stream, out byte seq);
                    uint clientCaps = BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(0, 4));
                    bool clientDeprecateEof = _deprecateEof && (clientCaps & ClientDeprecateEof) != 0;

                    if (first.Length == 32 && (clientCaps & ClientSsl) != 0 && _tlsCert is not null)
                    {
                        var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                        ssl.AuthenticateAsServer(_tlsCert, clientCertificateRequired: false, checkCertificateRevocation: false);
                        stream = ssl;
                        useTls = true;
                        _lastConnectionUsedTls = true;
                        first = ReadPacket(stream, out seq);
                        clientCaps = BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(0, 4));
                        clientDeprecateEof = _deprecateEof && (clientCaps & ClientDeprecateEof) != 0;
                    }
                    else
                    {
                        _lastConnectionUsedTls = false;
                    }

                    // Parse HandshakeResponse41
                    int pos = 32;
                    _ = ReadNullString(first, ref pos); // user
                    int authLen = first[pos++];
                    byte[] clientAuth = first.AsSpan(pos, authLen).ToArray();
                    pos += authLen;
                    if ((clientCaps & ClientConnectWithDb) != 0 && pos < first.Length)
                        _ = ReadNullString(first, ref pos);

                    bool authed = false;
                    if (_authMode == MockAuthMode.NativePassword)
                    {
                        byte[] expected = NativeMySql.ComputeAuthResponse("mysql_native_password", _expectedPassword, nonce);
                        authed = expected.AsSpan().SequenceEqual(clientAuth);
                    }
                    else if (_authMode == MockAuthMode.CachingSha2Fast)
                    {
                        byte[] expected = NativeMySql.ComputeAuthResponse("caching_sha2_password", _expectedPassword, nonce);
                        if (expected.AsSpan().SequenceEqual(clientAuth))
                        {
                            WritePacket(stream, [0x01, 0x03], unchecked((byte)(seq + 1)));
                            seq = unchecked((byte)(seq + 1));
                            authed = true;
                        }
                    }
                    else if (_authMode == MockAuthMode.CachingSha2Full)
                    {
                        byte[] expected = NativeMySql.ComputeAuthResponse("caching_sha2_password", _expectedPassword, nonce);
                        if (expected.AsSpan().SequenceEqual(clientAuth))
                        {
                            WritePacket(stream, [0x01, 0x04], unchecked((byte)(seq + 1)));
                            byte[] fullReply = ReadPacket(stream, out seq);
                            int plen = fullReply.Length;
                            if (plen > 0 && fullReply[plen - 1] == 0) plen--;
                            string sentPw = Encoding.UTF8.GetString(fullReply, 0, plen);
                            authed = sentPw == _expectedPassword;
                        }
                    }
                    else if (_authMode == MockAuthMode.AuthSwitchToNative)
                    {
                        byte[] switchNonce = RandomNumberGenerator.GetBytes(20);
                        for (int i = 0; i < switchNonce.Length; i++)
                        {
                            if (switchNonce[i] == 0) switchNonce[i] = 0x42;
                        }
                        using var swMs = new MemoryStream();
                        swMs.WriteByte(0xFE);
                        swMs.Write(Encoding.ASCII.GetBytes("mysql_native_password"));
                        swMs.WriteByte(0);
                        swMs.Write(switchNonce);
                        swMs.WriteByte(0);
                        WritePacket(stream, swMs.ToArray(), unchecked((byte)(seq + 1)));

                        byte[] switchReply = ReadPacket(stream, out seq);
                        byte[] expected = NativeMySql.ComputeAuthResponse("mysql_native_password", _expectedPassword, switchNonce);
                        authed = expected.AsSpan().SequenceEqual(switchReply);
                    }

                    if (!authed)
                    {
                        WritePacket(stream, BuildErrPacket(1045, "28000", "Access denied for user 'root'@'localhost' (using password: YES)"), unchecked((byte)(seq + 1)));
                        return;
                    }

                    WritePacket(stream, BuildOkPacket(0, 0), unchecked((byte)(seq + 1)));

                    // Command loop
                    var prepared = new Dictionary<uint, string>();
                    uint nextStmtId = 1;
                    long lastInsertId = 0;
                    bool inTx = false;
                    List<long>? tSnapshot = null;

                    while (!_cts.IsCancellationRequested)
                    {
                        byte[] cmd;
                        try
                        {
                            cmd = ReadPacket(stream, out _);
                        }
                        catch
                        {
                            break;
                        }
                        if (cmd.Length == 0) break;

                        byte op = cmd[0];
                        if (op == 0x01) break; // COM_QUIT
                        if (op == 0x0E) // COM_PING
                        {
                            WritePacket(stream, BuildOkPacket(0, 0), 1);
                            continue;
                        }
                        if (op == 0x19) // COM_STMT_CLOSE
                        {
                            uint sid = BinaryPrimitives.ReadUInt32LittleEndian(cmd.AsSpan(1, 4));
                            prepared.Remove(sid);
                            continue;
                        }
                        if (op == 0x16) // COM_STMT_PREPARE
                        {
                            string sql = Encoding.UTF8.GetString(cmd, 1, cmd.Length - 1);
                            uint sid = nextStmtId++;
                            prepared[sid] = sql;
                            int paramCount = CountPlaceholders(sql);
                            byte pseq = 1;

                            byte[] ok = new byte[12];
                            ok[0] = 0x00;
                            BinaryPrimitives.WriteUInt32LittleEndian(ok.AsSpan(1, 4), sid);
                            BinaryPrimitives.WriteUInt16LittleEndian(ok.AsSpan(5, 2), 0); // cols resolved on execute
                            BinaryPrimitives.WriteUInt16LittleEndian(ok.AsSpan(7, 2), (ushort)paramCount);
                            WritePacket(stream, ok, pseq++);

                            for (int p = 0; p < paramCount; p++)
                            {
                                WritePacket(stream, BuildColumnDef("?", 45, 255, 0xFD, 0, 0), pseq++);
                            }
                            if (paramCount > 0 && !clientDeprecateEof)
                            {
                                WritePacket(stream, BuildLegacyEofPacket(), pseq++);
                            }
                            continue;
                        }
                        if (op == 0x17) // COM_STMT_EXECUTE
                        {
                            uint sid = BinaryPrimitives.ReadUInt32LittleEndian(cmd.AsSpan(1, 4));
                            string sql = prepared[sid];
                            int paramCount = CountPlaceholders(sql);
                            object?[] args = ParseExecuteParameters(cmd, paramCount);
                            ExecuteStatement(stream, sql, args, isBinary: true, clientDeprecateEof, ref lastInsertId, ref inTx, ref tSnapshot);
                            continue;
                        }
                        if (op == 0x03) // COM_QUERY
                        {
                            string sql = Encoding.UTF8.GetString(cmd, 1, cmd.Length - 1);
                            ExecuteStatement(stream, sql, Array.Empty<object?>(), isBinary: false, clientDeprecateEof, ref lastInsertId, ref inTx, ref tSnapshot);
                            continue;
                        }

                        WritePacket(stream, BuildErrPacket(1047, "08S01", $"Unknown command {op}"), 1);
                    }
                }
                catch
                {
                    // Client disconnected or test stopped
                }
                finally
                {
                    if (useTls)
                    {
                        try { stream.Dispose(); } catch { }
                    }
                }
            }
        }

        private void ExecuteStatement(
            Stream stream,
            string sql,
            object?[] args,
            bool isBinary,
            bool deprecateEof,
            ref long lastInsertId,
            ref bool inTx,
            ref List<long>? tSnapshot)
        {
            string trimmed = sql.Trim().TrimEnd(';').Trim();
            RecordedQueries.Enqueue(trimmed);

            if (trimmed.StartsWith("SET TRANSACTION ISOLATION LEVEL", StringComparison.OrdinalIgnoreCase))
            {
                WritePacket(stream, BuildOkPacket(0, 0), 1);
                return;
            }
            if (trimmed.StartsWith("START TRANSACTION", StringComparison.OrdinalIgnoreCase))
            {
                lock (_dbLock)
                {
                    inTx = true;
                    tSnapshot = new List<long>(_tRows);
                }
                WritePacket(stream, BuildOkPacket(0, 0), 1);
                return;
            }
            if (trimmed.Equals("COMMIT", StringComparison.OrdinalIgnoreCase))
            {
                inTx = false;
                tSnapshot = null;
                WritePacket(stream, BuildOkPacket(0, 0), 1);
                return;
            }
            if (trimmed.Equals("ROLLBACK", StringComparison.OrdinalIgnoreCase))
            {
                lock (_dbLock)
                {
                    if (inTx && tSnapshot is not null)
                    {
                        _tRows.Clear();
                        _tRows.AddRange(tSnapshot);
                    }
                    inTx = false;
                    tSnapshot = null;
                }
                WritePacket(stream, BuildOkPacket(0, 0), 1);
                return;
            }
            if (trimmed.Equals("SELECT 1 AS ok", StringComparison.OrdinalIgnoreCase))
            {
                WriteResultSet(stream, isBinary, deprecateEof,
                    [new ColSpec("ok", 63, 20, 0x08, 0)],
                    [[1L]]);
                return;
            }
            if (trimmed.Equals("SELECT ? AS val", StringComparison.OrdinalIgnoreCase))
            {
                WriteResultSet(stream, isBinary, deprecateEof,
                    [new ColSpec("val", 45, 255, 0xFD, 0)],
                    [[args[0]]]);
                return;
            }
            if (trimmed.Contains("FROM Nowhere", StringComparison.OrdinalIgnoreCase))
            {
                // Intentionally without trailing '.' so client appends '.' to match MySqlConnector
                WritePacket(stream, BuildErrPacket(1146, "42S02", "Table 'shop.nowhere' doesn't exist"), 1);
                return;
            }
            if (trimmed.StartsWith("CREATE TABLE Items", StringComparison.OrdinalIgnoreCase))
            {
                lock (_dbLock) { _items.Clear(); _nextItemId = 1; }
                WritePacket(stream, BuildOkPacket(0, 0), 1);
                return;
            }
            if (trimmed.StartsWith("INSERT INTO Items (Title, Price, Done, Due, Added, Photo, Score, Stars)", StringComparison.OrdinalIgnoreCase))
            {
                lock (_dbLock)
                {
                    long id = _nextItemId++;
                    _items.Add(new ItemRow
                    {
                        Id = id,
                        Title = (string)args[0]!,
                        Price = (decimal?)args[1],
                        Done = (bool)args[2]!,
                        Due = (DateTime?)args[3],
                        Added = (DateTime?)args[4],
                        Photo = (byte[]?)args[5],
                        Score = (double?)args[6],
                        Stars = args[7] is long l ? (byte)l : null
                    });
                    lastInsertId = id;
                }
                WritePacket(stream, BuildOkPacket(1, (ulong)lastInsertId), 1);
                return;
            }
            if (trimmed.Equals("SELECT LAST_INSERT_ID() AS Id", StringComparison.OrdinalIgnoreCase))
            {
                WriteResultSet(stream, isBinary, deprecateEof,
                    [new ColSpec("Id", 63, 21, 0x08, 0x0020)],
                    [[lastInsertId]]);
                return;
            }
            if (trimmed.StartsWith("INSERT INTO Items (Title, Done) VALUES (?, TRUE), (?, FALSE)", StringComparison.OrdinalIgnoreCase))
            {
                lock (_dbLock)
                {
                    long firstId = _nextItemId++;
                    _items.Add(new ItemRow { Id = firstId, Title = (string)args[0]!, Done = true });
                    long secondId = _nextItemId++;
                    _items.Add(new ItemRow { Id = secondId, Title = (string)args[1]!, Done = false });
                    lastInsertId = firstId;
                }
                WritePacket(stream, BuildOkPacket(2, (ulong)lastInsertId), 1);
                return;
            }
            if (trimmed.StartsWith("SELECT Title, Price, Done, Photo, Score, Stars, Due, Added FROM Items WHERE Id = ?", StringComparison.OrdinalIgnoreCase))
            {
                long id = Convert.ToInt64(args[0], CultureInfo.InvariantCulture);
                List<object?[]> rows = [];
                lock (_dbLock)
                {
                    foreach (var it in _items)
                    {
                        if (it.Id == id)
                            rows.Add([it.Title, it.Price, it.Done, it.Photo, it.Score, it.Stars, it.Due, it.Added]);
                    }
                }
                WriteResultSet(stream, isBinary, deprecateEof,
                    [
                        new ColSpec("Title", 45, 400, 0xFD, 0),
                        new ColSpec("Price", 63, 12, 0xF6, 0),
                        new ColSpec("Done", 63, 1, 0x01, 0),
                        new ColSpec("Photo", 63, 65535, 0xFC, 0x0080),
                        new ColSpec("Score", 63, 22, 0x05, 0),
                        new ColSpec("Stars", 63, 3, 0x01, 0x0020),
                        new ColSpec("Due", 63, 10, 0x0A, 0),
                        new ColSpec("Added", 63, 23, 0x0C, 0)
                    ], rows);
                return;
            }
            if (trimmed.StartsWith("SELECT Title, Price, Done, Photo, Score, Stars FROM Items WHERE Id = ?", StringComparison.OrdinalIgnoreCase))
            {
                long id = Convert.ToInt64(args[0], CultureInfo.InvariantCulture);
                List<object?[]> rows = [];
                lock (_dbLock)
                {
                    foreach (var it in _items)
                    {
                        if (it.Id == id)
                            rows.Add([it.Title, it.Price, it.Done, it.Photo, it.Score, it.Stars]);
                    }
                }
                WriteResultSet(stream, isBinary, deprecateEof,
                    [
                        new ColSpec("Title", 45, 400, 0xFD, 0),
                        new ColSpec("Price", 63, 12, 0xF6, 0),
                        new ColSpec("Done", 63, 1, 0x01, 0),
                        new ColSpec("Photo", 63, 65535, 0xFC, 0x0080),
                        new ColSpec("Score", 63, 22, 0x05, 0),
                        new ColSpec("Stars", 63, 3, 0x01, 0x0020)
                    ], rows);
                return;
            }
            if (trimmed.StartsWith("SELECT Title, Price, Done, Photo, Score, Stars FROM Items ORDER BY Id", StringComparison.OrdinalIgnoreCase))
            {
                List<object?[]> rows = [];
                lock (_dbLock)
                {
                    foreach (var it in _items)
                        rows.Add([it.Title, it.Price, it.Done, it.Photo, it.Score, it.Stars]);
                }
                WriteResultSet(stream, isBinary, deprecateEof,
                    [
                        new ColSpec("Title", 45, 400, 0xFD, 0),
                        new ColSpec("Price", 63, 12, 0xF6, 0),
                        new ColSpec("Done", 63, 1, 0x01, 0),
                        new ColSpec("Photo", 63, 65535, 0xFC, 0x0080),
                        new ColSpec("Score", 63, 22, 0x05, 0),
                        new ColSpec("Stars", 63, 3, 0x01, 0x0020)
                    ], rows);
                return;
            }
            if (trimmed.StartsWith("SELECT Due, Added FROM Items WHERE Id = ?", StringComparison.OrdinalIgnoreCase))
            {
                long id = Convert.ToInt64(args[0], CultureInfo.InvariantCulture);
                List<object?[]> rows = [];
                lock (_dbLock)
                {
                    foreach (var it in _items)
                    {
                        if (it.Id == id) rows.Add([it.Due, it.Added]);
                    }
                }
                WriteResultSet(stream, isBinary, deprecateEof,
                    [
                        new ColSpec("Due", 63, 10, 0x0A, 0),
                        new ColSpec("Added", 63, 23, 0x0C, 0)
                    ], rows);
                return;
            }
            if (trimmed.StartsWith("SELECT Title FROM Items WHERE Done = ? ORDER BY Id", StringComparison.OrdinalIgnoreCase))
            {
                bool done = (bool)args[0]!;
                List<object?[]> rows = [];
                lock (_dbLock)
                {
                    foreach (var it in _items)
                    {
                        if (it.Done == done) rows.Add([it.Title]);
                    }
                }
                WriteResultSet(stream, isBinary, deprecateEof, [new ColSpec("Title", 45, 400, 0xFD, 0)], rows);
                return;
            }
            if (trimmed.StartsWith("SELECT Title FROM Items ORDER BY Id", StringComparison.OrdinalIgnoreCase))
            {
                List<object?[]> rows = [];
                lock (_dbLock)
                {
                    foreach (var it in _items) rows.Add([it.Title]);
                }
                WriteResultSet(stream, isBinary, deprecateEof, [new ColSpec("Title", 45, 400, 0xFD, 0)], rows);
                return;
            }
            if (trimmed.StartsWith("CREATE TABLE T ", StringComparison.OrdinalIgnoreCase))
            {
                lock (_dbLock) _tRows.Clear();
                WritePacket(stream, BuildOkPacket(0, 0), 1);
                return;
            }
            if (trimmed.StartsWith("INSERT INTO T VALUES (", StringComparison.OrdinalIgnoreCase))
            {
                long val;
                if (trimmed.Contains('?'))
                {
                    val = Convert.ToInt64(args[0], CultureInfo.InvariantCulture);
                }
                else
                {
                    int open = trimmed.IndexOf('(');
                    int close = trimmed.IndexOf(')', open);
                    val = long.Parse(trimmed[(open + 1)..close].Trim(), CultureInfo.InvariantCulture);
                }
                lock (_dbLock)
                {
                    if (_tRows.Contains(val))
                    {
                        WritePacket(stream, BuildErrPacket(1062, "23000", $"Duplicate entry '{val}' for key 't.PRIMARY'"), 1);
                        return;
                    }
                    _tRows.Add(val);
                }
                WritePacket(stream, BuildOkPacket(1, 0), 1);
                return;
            }
            if (trimmed.Equals("SELECT COUNT(*) AS n FROM T", StringComparison.OrdinalIgnoreCase))
            {
                long count;
                lock (_dbLock) count = _tRows.Count;
                WriteResultSet(stream, isBinary, deprecateEof, [new ColSpec("n", 63, 21, 0x08, 0)], [[count]]);
                return;
            }
            if (trimmed.Equals("SELECT Id FROM T WHERE Id = ?", StringComparison.OrdinalIgnoreCase))
            {
                long id = Convert.ToInt64(args[0], CultureInfo.InvariantCulture);
                List<object?[]> rows = [];
                lock (_dbLock)
                {
                    if (_tRows.Contains(id)) rows.Add([id]);
                }
                WriteResultSet(stream, isBinary, deprecateEof, [new ColSpec("Id", 63, 11, 0x03, 0)], rows);
                return;
            }
            if (trimmed.Equals("SELECT Id FROM T ORDER BY Id", StringComparison.OrdinalIgnoreCase))
            {
                List<object?[]> rows = [];
                lock (_dbLock)
                {
                    var sorted = new List<long>(_tRows);
                    sorted.Sort();
                    foreach (var v in sorted) rows.Add([v]);
                }
                WriteResultSet(stream, isBinary, deprecateEof, [new ColSpec("Id", 63, 11, 0x03, 0)], rows);
                return;
            }
            // wasp_sessions support (tests utf8mb4_bin charset=46 + BINARY_FLAG decoding as string)
            if (trimmed.StartsWith("CREATE TABLE wasp_sessions", StringComparison.OrdinalIgnoreCase))
            {
                lock (_dbLock) { _sessionsTableExists = true; _sessionsData.Clear(); }
                WritePacket(stream, BuildOkPacket(0, 0), 1);
                return;
            }
            if (trimmed.StartsWith("CREATE INDEX wasp_sessions_used", StringComparison.OrdinalIgnoreCase))
            {
                WritePacket(stream, BuildOkPacket(0, 0), 1);
                return;
            }
            if (trimmed.StartsWith("INSERT INTO wasp_sessions", StringComparison.OrdinalIgnoreCase))
            {
                lock (_dbLock)
                {
                    _sessionsData["schema"] = "{\"schema\": 1}";
                }
                WritePacket(stream, BuildOkPacket(1, 0), 1);
                return;
            }
            if (trimmed.Equals("SELECT data FROM wasp_sessions WHERE id = ?", StringComparison.OrdinalIgnoreCase))
            {
                lock (_dbLock)
                {
                    if (!_sessionsTableExists)
                    {
                        WritePacket(stream, BuildErrPacket(1146, "42S02", "Table 'shop.wasp_sessions' doesn't exist"), 1);
                        return;
                    }
                    string id = (string)args[0]!;
                    List<object?[]> rows = [];
                    if (_sessionsData.TryGetValue(id, out var json)) rows.Add([json]);
                    // Charset 46 = utf8mb4_bin, Type 0xFB = LONG_BLOB (LONGTEXT), Flags = 0x0080 (BINARY_FLAG)!
                    WriteResultSet(stream, isBinary, deprecateEof, [new ColSpec("data", 46, 0xFFFF_FFFFu, 0xFB, 0x0080)], rows);
                    return;
                }
            }

            WritePacket(stream, BuildErrPacket(1064, "42000", $"Mock server unhandled SQL: {trimmed}"), 1);
        }

        private readonly record struct ColSpec(string Name, ushort Charset, uint Length, byte Type, ushort Flags);

        private static void WriteResultSet(Stream stream, bool isBinary, bool deprecateEof, ColSpec[] cols, List<object?[]> rows)
        {
            byte seq = 1;
            WritePacket(stream, [(byte)cols.Length], seq++);
            foreach (var c in cols)
            {
                WritePacket(stream, BuildColumnDef(c.Name, c.Charset, c.Length, c.Type, c.Flags, 0), seq++);
            }
            if (!deprecateEof)
            {
                WritePacket(stream, BuildLegacyEofPacket(), seq++);
            }
            foreach (var r in rows)
            {
                byte[] pkt = isBinary ? BuildBinaryRow(cols, r) : BuildTextRow(cols, r);
                WritePacket(stream, pkt, seq++);
            }
            WritePacket(stream, deprecateEof ? BuildOkEofPacket() : BuildLegacyEofPacket(), seq++);
        }

        private static byte[] BuildTextRow(ColSpec[] cols, object?[] values)
        {
            using var ms = new MemoryStream();
            for (int i = 0; i < cols.Length; i++)
            {
                object? v = values[i];
                if (v is null)
                {
                    ms.WriteByte(0xFB);
                    continue;
                }
                byte[] bytes = v switch
                {
                    byte[] raw => raw,
                    bool b => Encoding.ASCII.GetBytes(b ? "1" : "0"),
                    DateTime dt => Encoding.ASCII.GetBytes(cols[i].Type == 0x0A
                        ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : dt.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)),
                    decimal m => Encoding.ASCII.GetBytes(m.ToString(CultureInfo.InvariantCulture)),
                    double d => Encoding.ASCII.GetBytes(d.ToString("R", CultureInfo.InvariantCulture)),
                    string s => Encoding.UTF8.GetBytes(s),
                    _ => Encoding.UTF8.GetBytes(Convert.ToString(v, CultureInfo.InvariantCulture) ?? "")
                };
                WriteLenEncBytes(ms, bytes);
            }
            return ms.ToArray();
        }

        private static byte[] BuildBinaryRow(ColSpec[] cols, object?[] values)
        {
            using var ms = new MemoryStream();
            ms.WriteByte(0x00);
            int bitmapLen = (cols.Length + 7 + 2) / 8;
            byte[] bitmap = new byte[bitmapLen];
            for (int i = 0; i < cols.Length; i++)
            {
                if (values[i] is null)
                {
                    int bitPos = i + 2;
                    bitmap[bitPos >> 3] |= (byte)(1 << (bitPos & 7));
                }
            }
            ms.Write(bitmap);

            Span<byte> buf2 = stackalloc byte[2];
            Span<byte> buf4 = stackalloc byte[4];
            Span<byte> buf8 = stackalloc byte[8];
            for (int i = 0; i < cols.Length; i++)
            {
                object? v = values[i];
                if (v is null) continue;
                switch (cols[i].Type)
                {
                    case 0x01: // TINY
                        ms.WriteByte(v is bool b ? (byte)(b ? 1 : 0) : Convert.ToByte(v, CultureInfo.InvariantCulture));
                        break;
                    case 0x03: // LONG
                        BinaryPrimitives.WriteInt32LittleEndian(buf4, Convert.ToInt32(v, CultureInfo.InvariantCulture));
                        ms.Write(buf4);
                        break;
                    case 0x05: // DOUBLE
                        BinaryPrimitives.WriteInt64LittleEndian(buf8, BitConverter.DoubleToInt64Bits(Convert.ToDouble(v, CultureInfo.InvariantCulture)));
                        ms.Write(buf8);
                        break;
                    case 0x08: // LONGLONG
                        BinaryPrimitives.WriteInt64LittleEndian(buf8, Convert.ToInt64(v, CultureInfo.InvariantCulture));
                        ms.Write(buf8);
                        break;
                    case 0x0A: // DATE
                    case 0x0C: // DATETIME
                    {
                        DateTime dt = (DateTime)v;
                        uint micro = (uint)((dt.Ticks % TimeSpan.TicksPerSecond) / 10L);
                        BinaryPrimitives.WriteUInt16LittleEndian(buf2, (ushort)dt.Year);
                        if (micro != 0)
                        {
                            ms.WriteByte(11);
                            ms.Write(buf2);
                            ms.WriteByte((byte)dt.Month);
                            ms.WriteByte((byte)dt.Day);
                            ms.WriteByte((byte)dt.Hour);
                            ms.WriteByte((byte)dt.Minute);
                            ms.WriteByte((byte)dt.Second);
                            BinaryPrimitives.WriteUInt32LittleEndian(buf4, micro);
                            ms.Write(buf4);
                        }
                        else if (dt.Hour != 0 || dt.Minute != 0 || dt.Second != 0)
                        {
                            ms.WriteByte(7);
                            ms.Write(buf2);
                            ms.WriteByte((byte)dt.Month);
                            ms.WriteByte((byte)dt.Day);
                            ms.WriteByte((byte)dt.Hour);
                            ms.WriteByte((byte)dt.Minute);
                            ms.WriteByte((byte)dt.Second);
                        }
                        else
                        {
                            ms.WriteByte(4);
                            ms.Write(buf2);
                            ms.WriteByte((byte)dt.Month);
                            ms.WriteByte((byte)dt.Day);
                        }
                        break;
                    }
                    case 0xF6: // NEWDECIMAL
                        WriteLenEncBytes(ms, Encoding.ASCII.GetBytes(((decimal)v).ToString(CultureInfo.InvariantCulture)));
                        break;
                    default:
                        WriteLenEncBytes(ms, v is byte[] raw ? raw : Encoding.UTF8.GetBytes(Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""));
                        break;
                }
            }
            return ms.ToArray();
        }

        private static object?[] ParseExecuteParameters(byte[] cmd, int paramCount)
        {
            var result = new object?[paramCount];
            if (paramCount == 0) return result;
            int pos = 10; // cmd(1) + stmtId(4) + flags(1) + iter(4)
            int bitmapLen = (paramCount + 7) / 8;
            byte[] nullBitmap = cmd.AsSpan(pos, bitmapLen).ToArray();
            pos += bitmapLen;
            _ = cmd[pos++]; // new_params_bind_flag

            var types = new byte[paramCount];
            for (int i = 0; i < paramCount; i++)
            {
                types[i] = cmd[pos];
                pos += 2;
            }

            for (int i = 0; i < paramCount; i++)
            {
                if ((nullBitmap[i >> 3] & (1 << (i & 7))) != 0)
                {
                    result[i] = null;
                    continue;
                }
                switch (types[i])
                {
                    case 0x01: // TINY -> bool
                        result[i] = cmd[pos++] != 0;
                        break;
                    case 0x08: // LONGLONG
                        result[i] = BinaryPrimitives.ReadInt64LittleEndian(cmd.AsSpan(pos, 8));
                        pos += 8;
                        break;
                    case 0x05: // DOUBLE
                        result[i] = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(cmd.AsSpan(pos, 8)));
                        pos += 8;
                        break;
                    case 0xF6: // NEWDECIMAL
                    {
                        int len = ReadLenEncInt(cmd, ref pos);
                        string s = Encoding.ASCII.GetString(cmd, pos, len);
                        pos += len;
                        result[i] = decimal.Parse(s, CultureInfo.InvariantCulture);
                        break;
                    }
                    case 0xFB: // LONG_BLOB
                    {
                        int len = ReadLenEncInt(cmd, ref pos);
                        byte[] raw = cmd.AsSpan(pos, len).ToArray();
                        pos += len;
                        result[i] = raw;
                        break;
                    }
                    case 0x0C: // DATETIME
                    {
                        byte len = cmd[pos++];
                        int year = BinaryPrimitives.ReadUInt16LittleEndian(cmd.AsSpan(pos, 2));
                        int month = cmd[pos + 2];
                        int day = cmd[pos + 3];
                        int hour = len >= 7 ? cmd[pos + 4] : 0;
                        int minute = len >= 7 ? cmd[pos + 5] : 0;
                        int second = len >= 7 ? cmd[pos + 6] : 0;
                        uint micro = len >= 11 ? BinaryPrimitives.ReadUInt32LittleEndian(cmd.AsSpan(pos + 7, 4)) : 0u;
                        pos += len;
                        result[i] = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local).AddTicks(micro * 10L);
                        break;
                    }
                    default:
                    {
                        int len = ReadLenEncInt(cmd, ref pos);
                        result[i] = Encoding.UTF8.GetString(cmd, pos, len);
                        pos += len;
                        break;
                    }
                }
            }
            return result;
        }

        private static int CountPlaceholders(string sql)
        {
            int count = 0;
            bool inSingle = false;
            for (int i = 0; i < sql.Length; i++)
            {
                if (sql[i] == '\'') inSingle = !inSingle;
                else if (!inSingle && sql[i] == '?') count++;
            }
            return count;
        }

        private static byte[] BuildHandshakeV10(string version, uint caps, byte[] nonce, string plugin)
        {
            using var ms = new MemoryStream();
            ms.WriteByte(10); // protocol version
            ms.Write(Encoding.ASCII.GetBytes(version));
            ms.WriteByte(0);
            Span<byte> buf4 = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(buf4, 1u);
            ms.Write(buf4);
            ms.Write(nonce, 0, 8);
            ms.WriteByte(0); // filler
            Span<byte> buf2 = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(buf2, (ushort)(caps & 0xFFFF));
            ms.Write(buf2);
            ms.WriteByte(45); // utf8mb4
            BinaryPrimitives.WriteUInt16LittleEndian(buf2, 0x0002); // status
            ms.Write(buf2);
            BinaryPrimitives.WriteUInt16LittleEndian(buf2, (ushort)(caps >> 16));
            ms.Write(buf2);
            ms.WriteByte(21); // auth plugin data len (20 + NUL)
            ms.Write(new byte[10]); // reserved
            ms.Write(nonce, 8, 12);
            ms.WriteByte(0);
            ms.Write(Encoding.ASCII.GetBytes(plugin));
            ms.WriteByte(0);
            return ms.ToArray();
        }

        private static byte[] BuildColumnDef(string name, ushort charset, uint colLen, byte colType, ushort flags, byte decimals)
        {
            using var ms = new MemoryStream();
            WriteLenEncString(ms, "def");
            WriteLenEncString(ms, "shop");
            WriteLenEncString(ms, "");
            WriteLenEncString(ms, "");
            WriteLenEncString(ms, name);
            WriteLenEncString(ms, name);
            ms.WriteByte(0x0C);
            Span<byte> buf2 = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(buf2, charset);
            ms.Write(buf2);
            Span<byte> buf4 = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(buf4, colLen);
            ms.Write(buf4);
            ms.WriteByte(colType);
            BinaryPrimitives.WriteUInt16LittleEndian(buf2, flags);
            ms.Write(buf2);
            ms.WriteByte(decimals);
            ms.WriteByte(0);
            ms.WriteByte(0);
            return ms.ToArray();
        }

        private static byte[] BuildOkPacket(ulong affectedRows, ulong lastInsertId)
        {
            using var ms = new MemoryStream();
            ms.WriteByte(0x00);
            WriteLenEncInt(ms, affectedRows);
            WriteLenEncInt(ms, lastInsertId);
            ms.Write([0x02, 0x00, 0x00, 0x00]); // status + warnings
            return ms.ToArray();
        }

        private static byte[] BuildOkEofPacket() => [0xFE, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00];

        private static byte[] BuildLegacyEofPacket() => [0xFE, 0x00, 0x00, 0x02, 0x00];

        private static byte[] BuildErrPacket(ushort code, string sqlState, string message)
        {
            using var ms = new MemoryStream();
            ms.WriteByte(0xFF);
            Span<byte> buf2 = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(buf2, code);
            ms.Write(buf2);
            ms.WriteByte((byte)'#');
            ms.Write(Encoding.ASCII.GetBytes(sqlState));
            ms.Write(Encoding.UTF8.GetBytes(message));
            return ms.ToArray();
        }

        private static void WriteLenEncString(Stream ms, string s) => WriteLenEncBytes(ms, Encoding.UTF8.GetBytes(s));

        private static void WriteLenEncBytes(Stream ms, byte[] bytes)
        {
            WriteLenEncInt(ms, (ulong)bytes.Length);
            ms.Write(bytes);
        }

        private static void WriteLenEncInt(Stream ms, ulong v)
        {
            if (v < 251) { ms.WriteByte((byte)v); return; }
            if (v < 0x10000)
            {
                ms.WriteByte(0xFC);
                ms.WriteByte((byte)(v & 0xFF));
                ms.WriteByte((byte)((v >> 8) & 0xFF));
                return;
            }
            ms.WriteByte(0xFD);
            ms.WriteByte((byte)(v & 0xFF));
            ms.WriteByte((byte)((v >> 8) & 0xFF));
            ms.WriteByte((byte)((v >> 16) & 0xFF));
        }

        private static int ReadLenEncInt(byte[] data, ref int pos)
        {
            byte b = data[pos++];
            if (b < 0xFB) return b;
            if (b == 0xFC) { int v = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2)); pos += 2; return v; }
            int v3 = data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16);
            pos += 3;
            return v3;
        }

        private static string ReadNullString(byte[] data, ref int pos)
        {
            int start = pos;
            while (pos < data.Length && data[pos] != 0) pos++;
            string s = Encoding.UTF8.GetString(data, start, pos - start);
            if (pos < data.Length && data[pos] == 0) pos++;
            return s;
        }

        private static void WritePacket(Stream stream, byte[] payload, byte seq)
        {
            Span<byte> hdr = stackalloc byte[4];
            hdr[0] = (byte)(payload.Length & 0xFF);
            hdr[1] = (byte)((payload.Length >> 8) & 0xFF);
            hdr[2] = (byte)((payload.Length >> 16) & 0xFF);
            hdr[3] = seq;
            stream.Write(hdr);
            if (payload.Length > 0) stream.Write(payload);
            stream.Flush();
        }

        private static byte[] ReadPacket(Stream stream, out byte seq)
        {
            Span<byte> hdr = stackalloc byte[4];
            stream.ReadExactly(hdr);
            int len = hdr[0] | (hdr[1] << 8) | (hdr[2] << 16);
            seq = hdr[3];
            byte[] payload = new byte[len];
            if (len > 0) stream.ReadExactly(payload);
            return payload;
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { _acceptLoop.Wait(2000); } catch { }
            _cts.Dispose();
        }
    }
}
