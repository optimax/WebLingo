using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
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
/// Verification tests for <see cref="NativePostgreSql"/> and <see cref="NativeDatabases"/> PostgreSQL support
/// (<c>postgresql:</c>), driven against an in-process PostgreSQL v3.0 wire-protocol mock server on loopback:
/// both directly on CLR (always executed) and end-to-end through compiled native <c>weblingo.exe</c> and <c>wasp.exe</c>.
/// </summary>
public sealed class NativePostgreSqlTests
{
    private static readonly string NativeWebLingo = NativeTestEnvironment.NativeWebLingoExe;
    private static readonly string NativeWasp = NativeTestEnvironment.NativeWaspExe;

    [Fact]
    public void AuthModes_Ok_Cleartext_Md5_ScramSha256_WorkAndRejectWrongPassword()
    {
        foreach (var mode in new[] { MockAuthMode.Trust, MockAuthMode.Cleartext, MockAuthMode.Md5, MockAuthMode.ScramSha256 })
        {
            using var server = new MockPgServer(mode, expectedUser: "alice", expectedPassword: "s3cr3t!Password");
            var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
            string cs = $"postgresql:Host=127.0.0.1;Port={server.Port};Database=shop;Username=alice;Password=s3cr3t!Password;SSL Mode=Disable;Pooling=false";

            using (var conn = dbs.Open(cs))
            {
                Assert.Equal("postgresql", conn.Provider);
                Assert.Equal("16.4", conn.ServerVersion);
                var rows = conn.Query("SELECT 1 AS n", [], null);
                Assert.Single(rows.Rows);
                Assert.Equal(1L, rows.Rows[0][0]);
            }

            if (mode != MockAuthMode.Trust)
            {
                string badCs = $"postgresql:Host=127.0.0.1;Port={server.Port};Database=shop;Username=alice;Password=wrong;SSL Mode=Disable;Pooling=false";
                var ex = Assert.Throws<WebLingoDatabaseException>(() => dbs.Open(badCs));
                Assert.Equal(WebLingoDatabaseErrorKind.Failed, ex.Kind);
                Assert.Contains("password authentication failed", ex.Message, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void TlsUpgrade_PreferFallback_RequireRefusal_AndRealSslHandshake()
    {
        // 1. Server refuses SSL ('N'): Prefer falls back to plaintext, Require fails.
        using (var plainServer = new MockPgServer(MockAuthMode.Trust, tlsCertificate: null))
        {
            var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
            using (var conn = dbs.Open($"postgresql:Host=127.0.0.1;Port={plainServer.Port};Username=pg;SSL Mode=Prefer;Pooling=false"))
            {
                Assert.Equal("postgresql", conn.Provider);
            }

            var ex = Assert.Throws<WebLingoDatabaseException>(() =>
                dbs.Open($"postgresql:Host=127.0.0.1;Port={plainServer.Port};Username=pg;SSL Mode=Require;Pooling=false"));
            Assert.Equal(WebLingoDatabaseErrorKind.Failed, ex.Kind);
            Assert.Contains("does not support SSL", ex.Message, StringComparison.Ordinal);
        }

        // 2. Server supports SSL ('S'): Require + Trust Server Certificate completes real TLS handshake.
        using var cert = CreateSelfSignedCert("127.0.0.1");
        using var tlsServer = new MockPgServer(MockAuthMode.ScramSha256, expectedUser: "tlsuser", expectedPassword: "tlspassword", tlsCertificate: cert);
        var databases = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
        using (var conn = databases.Open(
            $"postgresql:Host=127.0.0.1;Port={tlsServer.Port};Username=tlsuser;Password=tlspassword;SSL Mode=Require;Trust Server Certificate=true;Pooling=false"))
        {
            Assert.True(tlsServer.SawTlsConnection);
            var rows = conn.Query("SELECT 1 AS n", [], null);
            Assert.Equal(1L, rows.Rows[0][0]);
        }
    }

    [Fact]
    public void AllTypes_ParameterRewriting_Returning_AndExecuteCounts()
    {
        using var server = new MockPgServer(MockAuthMode.ScramSha256, expectedUser: "pg", expectedPassword: "pw");
        var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
        using var conn = dbs.Open($"postgresql:Host=127.0.0.1;Port={server.Port};Database=shop;Username=pg;Password=pw;SSL Mode=Disable;Pooling=false");

        Assert.Equal("postgresql", conn.Provider);
        Assert.Equal("16.4", conn.ServerVersion);

        Assert.Equal(0L, conn.Execute(
            "CREATE TABLE items (id SERIAL PRIMARY KEY, title VARCHAR(100) NOT NULL, price NUMERIC(10, 2) NULL, " +
            "done BOOLEAN NOT NULL, due DATE NULL, added TIMESTAMPTZ NULL, photo BYTEA NULL, score DOUBLE PRECISION NULL, stars SMALLINT NULL)",
            [], null));

        var localDate = new DateTimeOffset(new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Local));
        var utcTime = new DateTimeOffset(2026, 11, 16, 9, 30, 0, TimeSpan.Zero);

        var inserted = conn.Query(
            "INSERT INTO items (title, price, done, due, added, photo, score, stars) " +
            "VALUES (@title, @price, @done, @due, @added, @photo, @score, @stars) RETURNING id",
            [
                new("title", "Café"),
                new("price", 2.50m),
                new("done", false),
                new("due", localDate),
                new("added", utcTime),
                new("photo", Encoding.UTF8.GetBytes("hi")),
                new("score", 0.5d),
                new("stars", 3L)
            ], null);

        Assert.Single(inserted.Rows);
        Assert.Equal(1L, inserted.Rows[0][0]);

        long addedCount = conn.Execute(
            "INSERT INTO items (title, done) VALUES (@a, TRUE), (@b, FALSE)",
            [new("a", "Tea"), new("b", "Cake")], null);
        Assert.Equal(2L, addedCount);

        var row = conn.Query("SELECT title, price, done, due, added, photo, score, stars FROM items WHERE id = @id", [new("id", 1L)], null);
        Assert.Single(row.Rows);
        Assert.Equal("Café", row.Rows[0][0]);
        Assert.Equal(2.50m, row.Rows[0][1]);
        Assert.Equal(false, row.Rows[0][2]);
        Assert.Equal(localDate, row.Rows[0][3]);
        Assert.Equal(utcTime, row.Rows[0][4]);
        Assert.Equal(TimeSpan.Zero, ((DateTimeOffset)row.Rows[0][4]!).Offset);
        Assert.Equal(new byte[] { 104, 105 }, (byte[])row.Rows[0][5]!);
        Assert.Equal(0.5d, row.Rows[0][6]);
        Assert.Equal(3L, row.Rows[0][7]);

        // Verify null, timestamp (local), float4, uuid, and complex SQL parameter rewriting
        var allTypes = conn.Query("SELECT * FROM all_types", [], null);
        Assert.Single(allTypes.Rows);
        Assert.Null(allTypes.Rows[0][0]);
        Assert.Equal(true, allTypes.Rows[0][1]);
        Assert.Equal(42L, allTypes.Rows[0][2]);
        Assert.Equal(1.25d, allTypes.Rows[0][3]);
        Assert.Equal("550e8400-e29b-41d4-a716-446655440000", allTypes.Rows[0][4]);
        var expectedLocalTs = new DateTimeOffset(new DateTime(2026, 11, 20, 14, 15, 16, DateTimeKind.Local));
        Assert.Equal(expectedLocalTs, allTypes.Rows[0][5]);

        // Parameter rewriting: skips '...', "...", $$...$$, $tag$...$tag$, --, /* nested */, preserves ::cast, reuses duplicate @x
        server.ClearRecordedQueries();
        conn.Query(
            "SELECT 'a@x', \"col@x\", $$@x$$, $q$@y$q$, -- @x\n /* outer /* @y */ @x */ @x::text, @y, @x",
            [new("x", "valX"), new("y", 99L)], null);
        var recorded = Assert.Single(server.GetRecordedQueries());
        Assert.Equal("SELECT 'a@x', \"col@x\", $$@x$$, $q$@y$q$, -- @x\n /* outer /* @y */ @x */ $1::text, $2, $1", recorded.Sql);
        Assert.Equal(new string?[] { "valX", "99" }, recorded.Parameters.AsEnumerable());
    }

    [Fact]
    public void Transactions_IsolationLevels_RollbackAndErrorResponseFormat()
    {
        using var server = new MockPgServer(MockAuthMode.Trust);
        var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
        using var conn = dbs.Open($"postgresql:Host=127.0.0.1;Port={server.Port};Username=pg;SSL Mode=Disable;Pooling=false");

        conn.Execute("CREATE TABLE t (id INT PRIMARY KEY)", [], null);
        conn.Execute("INSERT INTO t VALUES (1)", [], null);

        // Transaction rollback on duplicate key error
        conn.Begin(null);
        conn.Execute("INSERT INTO t VALUES (2)", [], null);
        var dupEx = Assert.Throws<WebLingoDatabaseException>(() => conn.Execute("INSERT INTO t VALUES (1)", [], null));
        Assert.Equal(WebLingoDatabaseErrorKind.Failed, dupEx.Kind);
        Assert.Contains("duplicate key", dupEx.Message, StringComparison.Ordinal);
        conn.Rollback();

        var countAfterRollback = conn.Query("SELECT COUNT(*) AS n FROM t", [], null);
        Assert.Equal(1L, countAfterRollback.Rows[0][0]);

        // Serializable transaction commit
        server.ClearRecordedQueries();
        conn.Begin("serializable");
        conn.Execute("INSERT INTO t VALUES (3)", [], null);
        conn.Commit();
        Assert.Contains(server.GetRecordedQueries(), q => q.Sql == "BEGIN ISOLATION LEVEL SERIALIZABLE");

        var ids = conn.Query("SELECT id FROM t ORDER BY id", [], null);
        Assert.Equal(2, ids.Rows.Count);
        Assert.Equal(1L, ids.Rows[0][0]);
        Assert.Equal(3L, ids.Rows[1][0]);

        // Other isolation levels and invalid states
        foreach (var (iso, expectedSql) in new[]
        {
            ("readUncommitted", "BEGIN ISOLATION LEVEL READ UNCOMMITTED"),
            ("readCommitted", "BEGIN ISOLATION LEVEL READ COMMITTED"),
            ("repeatableRead", "BEGIN ISOLATION LEVEL REPEATABLE READ"),
            ("snapshot", "BEGIN ISOLATION LEVEL REPEATABLE READ")
        })
        {
            server.ClearRecordedQueries();
            conn.Begin(iso);
            conn.Rollback();
            Assert.Contains(server.GetRecordedQueries(), q => q.Sql == expectedSql);
        }

        Assert.Equal(WebLingoDatabaseErrorKind.Invalid, Assert.Throws<WebLingoDatabaseException>(() => conn.Begin("bogus")).Kind);
        Assert.Equal(WebLingoDatabaseErrorKind.Invalid, Assert.Throws<WebLingoDatabaseException>(() => conn.Commit()).Kind);
        Assert.Equal(WebLingoDatabaseErrorKind.Invalid, Assert.Throws<WebLingoDatabaseException>(() => conn.Rollback()).Kind);

        conn.Begin(null);
        Assert.Equal(WebLingoDatabaseErrorKind.Invalid, Assert.Throws<WebLingoDatabaseException>(() => conn.Begin(null)).Kind);
        conn.Rollback();

        // ErrorResponse format: exact SQLSTATE + message + POSITION
        var err = Assert.Throws<WebLingoDatabaseException>(() => conn.Query("SELECT * FROM nowhere", [], null));
        Assert.Equal(WebLingoDatabaseErrorKind.Failed, err.Kind);
        Assert.Equal("42P01: relation \"nowhere\" does not exist\n\nPOSITION: 15", err.Message);
    }

    [Fact]
    public void StreamingCursor_OpenRows_ExhaustEarlyDisposeAndMidStreamError()
    {
        using var server = new MockPgServer(MockAuthMode.Trust);
        var dbs = new NativeDatabases(new Dictionary<string, string>(), Path.GetTempPath());
        using var conn = (IWebLingoStreamingDatabaseConnection)dbs.Open(
            $"postgresql:Host=127.0.0.1;Port={server.Port};Username=pg;SSL Mode=Disable;Pooling=false");

        conn.Execute("CREATE TABLE t (id INT PRIMARY KEY)", [], null);
        conn.Execute("INSERT INTO t VALUES (1)", [], null);
        conn.Execute("INSERT INTO t VALUES (2)", [], null);
        conn.Execute("INSERT INTO t VALUES (3)", [], null);

        // Full streaming read + busy check while open
        using (var cursor = conn.OpenRows("SELECT id FROM t ORDER BY id", [], null))
        {
            Assert.Equal(["id"], cursor.Columns);
            Assert.Equal(1L, cursor.Next()![0]);
            var busy = Assert.Throws<WebLingoDatabaseException>(() => conn.Query("SELECT 1 AS n", [], null));
            Assert.Equal(WebLingoDatabaseErrorKind.Invalid, busy.Kind);
            Assert.Equal("a row cursor is open: finish or dispose it first", busy.Message);
            Assert.Equal(2L, cursor.Next()![0]);
            Assert.Equal(3L, cursor.Next()![0]);
            Assert.Null(cursor.Next());
            Assert.Null(cursor.Next());
        }

        // Early dispose drains unread rows cleanly so next query succeeds
        using (var cursor = conn.OpenRows("SELECT id FROM t ORDER BY id", [], null))
        {
            Assert.Equal(1L, cursor.Next()![0]);
        }
        Assert.Equal(1L, conn.Query("SELECT 1 AS n", [], null).Rows[0][0]);

        // Mid-stream error releases cursor cleanly
        using (var cursor = conn.OpenRows("SELECT * FROM stream_error", [], null))
        {
            Assert.Equal(1L, cursor.Next()![0]);
            var midErr = Assert.Throws<WebLingoDatabaseException>(() => cursor.Next());
            Assert.Equal(WebLingoDatabaseErrorKind.Failed, midErr.Kind);
            Assert.Contains("division by zero", midErr.Message, StringComparison.Ordinal);
        }
        Assert.Equal(1L, conn.Query("SELECT 1 AS n", [], null).Rows[0][0]);
    }

    [Fact]
    public void ConnectionGate_Pooling_SiteRefusal_AndInvalidConnectionStrings()
    {
        using var server = new MockPgServer(MockAuthMode.Trust);
        string csPooled = $"postgresql:Host=127.0.0.1;Port={server.Port};Username=pg;SSL Mode=Disable;Max Pool Size=2";
        string csNoPool = $"postgresql:Host=127.0.0.1;Port={server.Port};Username=pg;SSL Mode=Disable;Pooling=false";

        var dbs = new NativeDatabases(new Dictionary<string, string>
        {
            ["shop"] = csPooled,
            ["unpooled"] = csNoPool,
            ["local"] = "sqlite::memory:"
        }, Path.GetTempPath());

        // SQLite has no gate; PostgreSQL has a gate
        Assert.Null(dbs.Gate("local"));
        Assert.Null(dbs.Gate("sqlite::memory:"));
        var gate = dbs.Gate("shop");
        Assert.NotNull(gate);
        Assert.Equal(int.MaxValue, gate!.Room);

        int freedNotifications = 0;
        gate.WhenFreed(() => Interlocked.Increment(ref freedNotifications));

        // Open 1st connection -> gate learns Max Pool Size = 2, Room becomes 1
        Assert.True(gate.TryEnter());
        var c1 = dbs.Open("shop", gate);
        Assert.Equal(1, gate.Room);

        // Open 2nd connection -> Room becomes 0, 3rd TryEnter returns false
        Assert.True(gate.TryEnter());
        var c2 = dbs.Open("shop", gate);
        Assert.Equal(0, gate.Room);
        Assert.False(gate.TryEnter());

        // Closing c1 returns it to pool, frees gate slot, notifies listeners
        c1.Dispose();
        Assert.Equal(1, gate.Room);
        Assert.True(freedNotifications >= 1);
        c2.Dispose();
        Assert.Equal(2, gate.Room);

        // Pool reuse: opening again reuses an idle physical socket (still 2 physical connections, not 3)
        int beforeReuse = server.TotalPhysicalConnections;
        using (var c3 = dbs.Open("shop"))
        {
            Assert.Equal(1L, c3.Query("SELECT 1 AS n", [], null).Rows[0][0]);
        }
        Assert.Equal(beforeReuse, server.TotalPhysicalConnections);

        // Pooling=false learns int.MaxValue
        var unpooledGate = dbs.Gate("unpooled")!;
        using (var u1 = dbs.Open("unpooled"))
        {
            Assert.Equal(int.MaxValue, unpooledGate.Room);
        }

        // Site-supplied refusal & invalid connection string diagnostics
        string tempFolder = Path.Combine(Path.GetTempPath(), $"weblingo-pg-site-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempFolder);
        try
        {
            var site = new NativeDatabases(new Dictionary<string, string>
            {
                ["bad"] = "postgresql:Nonsense=1",
                ["nohost"] = "postgresql:Database=shop"
            }, tempFolder)
            {
                Files = new DotNetFileCapabilities(tempFolder, [], [])
            };

            var refused = Assert.Throws<WebLingoDatabaseException>(() => site.Open("postgresql:Host=localhost"));
            Assert.Equal(WebLingoDatabaseErrorKind.NotAllowed, refused.Kind);
            Assert.Equal("a site opens PostgreSQL by a name in wasp.config", refused.Message);

            var invalidKw = Assert.Throws<WebLingoDatabaseException>(() => site.Open("bad"));
            Assert.Equal(WebLingoDatabaseErrorKind.Invalid, invalidKw.Kind);
            Assert.StartsWith("invalid PostgreSQL connection string:", invalidKw.Message, StringComparison.Ordinal);

            var missingHost = Assert.Throws<WebLingoDatabaseException>(() => site.Open("nohost"));
            Assert.Equal(WebLingoDatabaseErrorKind.Invalid, missingHost.Kind);
            Assert.Equal("a PostgreSQL connection string names its server, as Host=name does", missingHost.Message);
        }
        finally
        {
            try { Directory.Delete(tempFolder, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeWebLingo_PostgreSql_ScramAuth_Types_Returning_AndCounts()
    {
        using var server = new MockPgServer(MockAuthMode.ScramSha256, expectedUser: "shopuser", expectedPassword: "ShopPassword123!");
        string tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-native-pg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var databases = new Dictionary<string, string>
            {
                ["shop"] = $"postgresql:Host=127.0.0.1;Port={server.Port};Database=shop;Username=shopuser;Password=ShopPassword123!;SSL Mode=Disable"
            };
            File.WriteAllText(Path.Combine(tempDir, "weblingo.config"), JsonSerializer.Serialize(new { databases }));

            string script = Path.Combine(tempDir, "pg_types.wlg");
            File.WriteAllText(script, """
                import { Database } from "std:db";
                import { writeLn } from "std:console";
                import { Bytes } from "std:bytes";
                import { DateTime } from "std:datetime";

                using (var db = await Database.open("shop")) {
                  await db.execute("CREATE TABLE items (id SERIAL PRIMARY KEY, title VARCHAR(100) NOT NULL, price NUMERIC(10, 2) NULL, " +
                                   "done BOOLEAN NOT NULL, due DATE NULL, added TIMESTAMPTZ NULL, photo BYTEA NULL, score DOUBLE PRECISION NULL, " +
                                   "stars SMALLINT NULL)");
                  var id = (await db.query("INSERT INTO items (title, price, done, due, added, photo, score, stars) " +
                                           "VALUES (@title, @price, @done, @due, @added, @photo, @score, @stars) RETURNING id",
                    { title: "Café", price: 2.50m, done: false, due: DateTime.local(2026, 11, 20), added: DateTime.utc(2026, 11, 16, 9, 30),
                      photo: Bytes.from("hi"), score: 0.5, stars: 3 }))[0]["id"];
                  writeLn(id);
                  writeLn(await db.execute("INSERT INTO items (title, done) VALUES (@a, TRUE), (@b, FALSE)", { a: "Tea", b: "Cake" }));
                  writeLn((await db.query("SELECT title, price, done, added, photo, score, stars FROM items WHERE id = @id", { id: id }))[0]);
                  writeLn((await db.query("SELECT due FROM items WHERE id = @id", { id: id }))[0]["due"] == DateTime.local(2026, 11, 20));
                  writeLn(await db.query("SELECT title FROM items WHERE done = @done ORDER BY id", { done: false }));
                  writeLn([db.provider, db.serverVersion.length > 0]);
                }
                """);

            var (exit, stdout, stderr) = RunProcess(NativeWebLingo, ["run", script], tempDir);
            Assert.True(exit == 0, $"native weblingo.exe exit {exit}\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
            Assert.Equal(
                "1\n2\n" +
                "{\"title\": \"Café\", \"price\": 2.5m, \"done\": false, \"added\": DateTime:2026-11-16T09:30:00Z, \"photo\": Bytes:[104, 105], " +
                "\"score\": 0.5, \"stars\": 3}\n" +
                "true\n[{\"title\": \"Café\"}, {\"title\": \"Cake\"}]\n[\"postgresql\", true]\n",
                stdout.Replace("\r\n", "\n"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeWebLingo_PostgreSql_Md5Auth_Transactions_ErrorFormat_AndCursor()
    {
        using var server = new MockPgServer(MockAuthMode.Md5, expectedUser: "md5user", expectedPassword: "md5password");
        string tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-native-pg-tx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var databases = new Dictionary<string, string>
            {
                ["shop"] = $"postgresql:Host=127.0.0.1;Port={server.Port};Database=shop;Username=md5user;Password=md5password;SSL Mode=Disable"
            };
            File.WriteAllText(Path.Combine(tempDir, "weblingo.config"), JsonSerializer.Serialize(new { databases }));

            string script = Path.Combine(tempDir, "pg_tx.wlg");
            File.WriteAllText(script, """
                import { Database } from "std:db";
                import { writeLn } from "std:console";

                using (var db = await Database.open("shop")) {
                  await db.execute("CREATE TABLE t (id INT PRIMARY KEY)");
                  await db.execute("INSERT INTO t VALUES (1)");
                  try {
                    await db.transaction(async () => { await db.execute("INSERT INTO t VALUES (2)"); await db.execute("INSERT INTO t VALUES (1)"); });
                  } catch (DatabaseError e) {
                    writeLn([e.code, e.message.contains("duplicate key")]);
                  }
                  writeLn(await db.query("SELECT COUNT(*) AS n FROM t"));
                  await db.transaction(async () => { await db.execute("INSERT INTO t VALUES (3)"); }, { isolation: "serializable" });
                  writeLn(await db.query("SELECT id FROM t ORDER BY id"));
                  try { await db.query("SELECT * FROM nowhere"); } catch (DatabaseError e) { writeLn(e.message); }

                  var streamed = [];
                  using (var rows = await db.rows("SELECT id FROM t ORDER BY id")) {
                    var r = await rows.next();
                    while (r != null) {
                      streamed.push(r["id"]);
                      r = await rows.next();
                    }
                  }
                  writeLn(streamed);
                }
                """);

            var (exit, stdout, stderr) = RunProcess(NativeWebLingo, ["run", script], tempDir);
            Assert.True(exit == 0, $"native weblingo.exe exit {exit}\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
            Assert.Equal(
                "[\"WL3015\", true]\n[{\"n\": 1}]\n[{\"id\": 1}, {\"id\": 3}]\n" +
                "42P01: relation \"nowhere\" does not exist\n\nPOSITION: 15.\n[1, 3]\n",
                stdout.Replace("\r\n", "\n"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeWebLingo_PostgreSql_TlsConnection()
    {
        using var cert = CreateSelfSignedCert("127.0.0.1");
        using var server = new MockPgServer(MockAuthMode.Cleartext, expectedUser: "tls", expectedPassword: "secret", tlsCertificate: cert);
        string tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-native-pg-tls-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string script = Path.Combine(tempDir, "pg_tls.wlg");
            File.WriteAllText(script, $$"""
                import { Database } from "std:db";
                import { writeLn } from "std:console";

                using (var db = await Database.open("postgresql:Host=127.0.0.1;Port={{server.Port}};Username=tls;Password=secret;SSL Mode=Require;Trust Server Certificate=true")) {
                  writeLn([db.provider, db.serverVersion, (await db.query("SELECT 1 AS n"))[0]["n"]]);
                }
                """);

            var (exit, stdout, stderr) = RunProcess(NativeWebLingo, ["run", script], tempDir);
            Assert.True(exit == 0, $"native weblingo.exe TLS exit {exit}\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
            Assert.True(server.SawTlsConnection);
            Assert.Equal("[\"postgresql\", \"16.4\", 1]\n", stdout.Replace("\r\n", "\n"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeWasp_SessionsCreate_SqlAndLiveAgainstPostgreSql()
    {
        using var server = new MockPgServer(MockAuthMode.ScramSha256, expectedUser: "waspuser", expectedPassword: "wasppassword");
        string tempDir = Path.Combine(Path.GetTempPath(), $"wasp-native-pg-sessions-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "wasp.config"), $$"""
                {
                  "databases": {
                    "main": "postgresql:Host=127.0.0.1;Port={{server.Port}};Database=wasp;Username=waspuser;Password=wasppassword;SSL Mode=Disable"
                  },
                  "sessions": { "store": "database", "database": "main", "table": "wasp_sessions" }
                }
                """);

            var sqlOut = RunProcess(NativeWasp, ["sessions", "create", "--root", tempDir, "--sql"], tempDir);
            Assert.True(sqlOut.ExitCode == 0, $"wasp sessions create --sql failed ({sqlOut.ExitCode}):\n{sqlOut.StdOut}\n{sqlOut.StdErr}");
            Assert.Contains("CREATE TABLE wasp_sessions (id VARCHAR(32) NOT NULL PRIMARY KEY, data TEXT NOT NULL, used BIGINT NOT NULL, locked_until BIGINT NULL);", sqlOut.StdOut, StringComparison.Ordinal);
            Assert.Contains("CREATE INDEX wasp_sessions_used ON wasp_sessions (used);", sqlOut.StdOut, StringComparison.Ordinal);

            var create = RunProcess(NativeWasp, ["sessions", "create", "--root", tempDir], tempDir);
            Assert.True(create.ExitCode == 0, $"wasp sessions create failed ({create.ExitCode}):\n{create.StdOut}\n{create.StdErr}");
            Assert.Contains("made the table of sessions 'wasp_sessions' in the database 'main', its schema 1", create.StdOut, StringComparison.Ordinal);

            var again = RunProcess(NativeWasp, ["sessions", "create", "--root", tempDir], tempDir);
            Assert.True(again.ExitCode == 0, $"wasp sessions create (2nd) failed ({again.ExitCode}):\n{again.StdOut}\n{again.StdErr}");
            Assert.Contains("already, its schema 1", again.StdOut, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunProcess(string fileName, string[] args, string workingDirectory)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start '{fileName}'.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(30_000), $"Process timed out: {fileName} {string.Join(' ', args)}");
        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static X509Certificate2 CreateSelfSignedCert(string host)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={host}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        if (IPAddress.TryParse(host, out var ip)) san.AddIpAddress(ip);
        else san.AddDnsName(host);
        req.CertificateExtensions.Add(san.Build());
        using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Re-import via PKCS#12 so Windows Schannel has an exportable private key handle.
        byte[] pfx = ephemeral.Export(X509ContentType.Pfx, "test");
        return X509CertificateLoader.LoadPkcs12(pfx, "test", X509KeyStorageFlags.Exportable);
    }

    private enum MockAuthMode { Trust, Cleartext, Md5, ScramSha256 }

    private sealed record RecordedQuery(string Sql, string?[] Parameters);

    /// <summary>
    /// In-process PostgreSQL v3.0 wire-protocol mock server on loopback (<c>127.0.0.1:0</c>) supporting
    /// <c>SSLRequest</c>, <c>AuthenticationOk</c>/<c>Cleartext</c>/<c>MD5</c>/<c>SCRAM-SHA-256</c>,
    /// Extended Query (<c>Parse</c>/<c>Bind</c>/<c>Describe</c>/<c>Execute</c>/<c>Sync</c>), transactions
    /// with rollback, typed OIDs, <c>RETURNING</c>, <c>ErrorResponse</c>, and <c>wasp_sessions</c> DDL.
    /// </summary>
    private sealed class MockPgServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly MockAuthMode _authMode;
        private readonly string _expectedUser;
        private readonly string _expectedPassword;
        private readonly X509Certificate2? _tlsCertificate;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private readonly object _stateLock = new();
        private readonly ConcurrentQueue<RecordedQuery> _recorded = new();
        private int _physicalConnections;
        private int _sawTls;

        // Shared in-memory tables across connections on this mock server
        private bool _hasItemsTable;
        private int _nextItemId = 1;
        private List<ItemRow> _items = [];
        private bool _hasTTable;
        private List<int> _tIds = [];
        private bool _hasSessionsTable;
        private Dictionary<string, string> _sessions = new(StringComparer.Ordinal);

        private sealed record ItemRow(
            int Id, string Title, string? Price, bool Done, string? Due, string? Added, string? Photo, string? Score, string? Stars);

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int TotalPhysicalConnections => Volatile.Read(ref _physicalConnections);
        public bool SawTlsConnection => Volatile.Read(ref _sawTls) != 0;

        public MockPgServer(
            MockAuthMode authMode,
            string expectedUser = "pg",
            string expectedPassword = "",
            X509Certificate2? tlsCertificate = null)
        {
            _authMode = authMode;
            _expectedUser = expectedUser;
            _expectedPassword = expectedPassword;
            _tlsCertificate = tlsCertificate;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _acceptLoop = Task.Run(AcceptClientsAsync);
        }

        public void ClearRecordedQueries()
        {
            while (_recorded.TryDequeue(out _)) { }
        }

        public List<RecordedQuery> GetRecordedQueries() => [.. _recorded];

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { _acceptLoop.Wait(2000); } catch { }
            _cts.Dispose();
        }

        private async Task AcceptClientsAsync()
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
                Interlocked.Increment(ref _physicalConnections);
                _ = Task.Run(() => HandleClient(client));
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                Stream stream = client.GetStream();
                try
                {
                    // Read initial packet (either SSLRequest or StartupMessage)
                    if (!ReadInt32(stream, out int firstLen)) return;
                    if (!ReadInt32(stream, out int firstCode)) return;

                    if (firstCode == 80877103) // SSLRequest
                    {
                        if (_tlsCertificate is not null)
                        {
                            stream.WriteByte((byte)'S');
                            stream.Flush();
                            var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                            ssl.AuthenticateAsServer(_tlsCertificate, clientCertificateRequired: false,
                                enabledSslProtocols: SslProtocols.Tls12 | SslProtocols.Tls13, checkCertificateRevocation: false);
                            Interlocked.Exchange(ref _sawTls, 1);
                            stream = ssl;
                        }
                        else
                        {
                            stream.WriteByte((byte)'N');
                            stream.Flush();
                        }
                        if (!ReadInt32(stream, out firstLen)) return;
                        if (!ReadInt32(stream, out firstCode)) return;
                    }

                    if (firstCode != 196608) return; // v3.0
                    byte[] startupPayload = new byte[firstLen - 8];
                    stream.ReadExactly(startupPayload, 0, startupPayload.Length);
                    var startupParams = ParseStartupParams(startupPayload);
                    string user = startupParams.TryGetValue("user", out var u) ? u : "";

                    if (!Authenticate(stream, user)) return;

                    SendParameterStatus(stream, "server_version", "16.4");
                    SendParameterStatus(stream, "client_encoding", "UTF8");
                    SendParameterStatus(stream, "DateStyle", "ISO, MDY");
                    SendBackendKeyData(stream, 1001, 424242);
                    SendReadyForQuery(stream, (byte)'I');

                    RunSessionLoop(stream);
                }
                catch
                {
                    // Client disconnected or test finished.
                }
                finally
                {
                    try { stream.Dispose(); } catch { }
                }
            }
        }

        private bool Authenticate(Stream stream, string user)
        {
            switch (_authMode)
            {
                case MockAuthMode.Trust:
                    SendAuthInt32(stream, 0);
                    return true;

                case MockAuthMode.Cleartext:
                {
                    SendAuthInt32(stream, 3);
                    if (!ReadFrontendMessage(stream, out byte type, out byte[] payload) || type != (byte)'p') return false;
                    string pw = ReadCString(payload, 0);
                    if (user != _expectedUser || pw != _expectedPassword)
                    {
                        SendError(stream, "28P01", $"password authentication failed for user \"{user}\"");
                        return false;
                    }
                    SendAuthInt32(stream, 0);
                    return true;
                }

                case MockAuthMode.Md5:
                {
                    byte[] salt = [0x11, 0x22, 0x33, 0x44];
                    var auth = new byte[8];
                    BinaryPrimitives.WriteInt32BigEndian(auth.AsSpan(0, 4), 5);
                    Buffer.BlockCopy(salt, 0, auth, 4, 4);
                    SendMessage(stream, (byte)'R', auth);

                    if (!ReadFrontendMessage(stream, out byte type, out byte[] payload) || type != (byte)'p') return false;
                    string given = ReadCString(payload, 0);

                    string inner = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(_expectedPassword + _expectedUser))).ToLowerInvariant();
                    var outerIn = new byte[36];
                    Encoding.ASCII.GetBytes(inner, 0, 32, outerIn, 0);
                    Buffer.BlockCopy(salt, 0, outerIn, 32, 4);
                    string expected = "md5" + Convert.ToHexString(MD5.HashData(outerIn)).ToLowerInvariant();

                    if (user != _expectedUser || !string.Equals(given, expected, StringComparison.Ordinal))
                    {
                        SendError(stream, "28P01", $"password authentication failed for user \"{user}\"");
                        return false;
                    }
                    SendAuthInt32(stream, 0);
                    return true;
                }

                case MockAuthMode.ScramSha256:
                {
                    // AuthenticationSASL (10): "SCRAM-SHA-256\0\0"
                    var mechBuf = new MemoryStream();
                    WriteInt32(mechBuf, 10);
                    WriteCString(mechBuf, "SCRAM-SHA-256");
                    mechBuf.WriteByte(0);
                    SendMessage(stream, (byte)'R', mechBuf.ToArray());

                    // Read SASLInitialResponse ('p')
                    if (!ReadFrontendMessage(stream, out byte t1, out byte[] p1) || t1 != (byte)'p') return false;
                    int pos = 0;
                    string chosen = ReadCString(p1, ref pos);
                    if (chosen != "SCRAM-SHA-256")
                    {
                        SendError(stream, "28000", "unsupported SASL mechanism");
                        return false;
                    }
                    int initialLen = BinaryPrimitives.ReadInt32BigEndian(p1.AsSpan(pos, 4));
                    pos += 4;
                    string clientFirst = Encoding.UTF8.GetString(p1, pos, initialLen);
                    if (!clientFirst.StartsWith("n,,", StringComparison.Ordinal))
                    {
                        SendError(stream, "28000", "invalid GS2 header");
                        return false;
                    }
                    string clientFirstBare = clientFirst[3..];
                    string clientNonce = "";
                    foreach (var part in clientFirstBare.Split(','))
                        if (part.StartsWith("r=", StringComparison.Ordinal)) clientNonce = part[2..];

                    byte[] salt = RandomNumberGenerator.GetBytes(16);
                    int iterations = 4096;
                    string combinedNonce = clientNonce + Convert.ToBase64String(RandomNumberGenerator.GetBytes(12));
                    string serverFirst = $"r={combinedNonce},s={Convert.ToBase64String(salt)},i={iterations}";

                    var contBuf = new MemoryStream();
                    WriteInt32(contBuf, 11);
                    contBuf.Write(Encoding.UTF8.GetBytes(serverFirst));
                    SendMessage(stream, (byte)'R', contBuf.ToArray());

                    // Read SASLResponse ('p')
                    if (!ReadFrontendMessage(stream, out byte t2, out byte[] p2) || t2 != (byte)'p') return false;
                    string clientFinal = Encoding.UTF8.GetString(p2);
                    int pIdx = clientFinal.LastIndexOf(",p=", StringComparison.Ordinal);
                    if (pIdx < 0)
                    {
                        SendError(stream, "28P01", $"password authentication failed for user \"{user}\"");
                        return false;
                    }
                    string clientFinalNoProof = clientFinal[..pIdx];
                    byte[] clientProof = Convert.FromBase64String(clientFinal[(pIdx + 3)..]);

                    byte[] saltedPw = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(_expectedPassword), salt, iterations, HashAlgorithmName.SHA256, 32);
                    byte[] clientKey = HMACSHA256.HashData(saltedPw, Encoding.ASCII.GetBytes("Client Key"));
                    byte[] storedKey = SHA256.HashData(clientKey);
                    string authMessage = $"{clientFirstBare},{serverFirst},{clientFinalNoProof}";
                    byte[] authMsgBytes = Encoding.UTF8.GetBytes(authMessage);
                    byte[] clientSig = HMACSHA256.HashData(storedKey, authMsgBytes);
                    var recoveredClientKey = new byte[32];
                    for (int k = 0; k < 32; k++) recoveredClientKey[k] = (byte)(clientProof[k] ^ clientSig[k]);
                    byte[] recoveredStoredKey = SHA256.HashData(recoveredClientKey);

                    if (user != _expectedUser || !CryptographicOperations.FixedTimeEquals(recoveredStoredKey, storedKey))
                    {
                        SendError(stream, "28P01", $"password authentication failed for user \"{user}\"");
                        return false;
                    }

                    byte[] serverKey = HMACSHA256.HashData(saltedPw, Encoding.ASCII.GetBytes("Server Key"));
                    byte[] serverSig = HMACSHA256.HashData(serverKey, authMsgBytes);
                    string serverFinal = "v=" + Convert.ToBase64String(serverSig);

                    var finalBuf = new MemoryStream();
                    WriteInt32(finalBuf, 12);
                    finalBuf.Write(Encoding.UTF8.GetBytes(serverFinal));
                    SendMessage(stream, (byte)'R', finalBuf.ToArray());

                    SendAuthInt32(stream, 0);
                    return true;
                }
            }
            return false;
        }

        private void RunSessionLoop(Stream stream)
        {
            string parsedSql = "";
            string?[] boundParams = [];
            byte txStatus = (byte)'I';
            bool inTx = false;
            List<ItemRow>? txSnapshotItems = null;
            int txSnapshotNextItemId = 1;
            List<int>? txSnapshotT = null;
            bool txSnapshotHasSessions = false;
            Dictionary<string, string>? txSnapshotSessions = null;
            bool pendingErrorInCycle = false;

            while (ReadFrontendMessage(stream, out byte msgType, out byte[] payload))
            {
                switch (msgType)
                {
                    case (byte)'X': // Terminate
                        return;

                    case (byte)'P': // Parse
                    {
                        if (pendingErrorInCycle) break;
                        int pos = 0;
                        _ = ReadCString(payload, ref pos); // stmt name
                        parsedSql = ReadCString(payload, ref pos);
                        SendMessage(stream, (byte)'1', []);
                        break;
                    }

                    case (byte)'B': // Bind
                    {
                        if (pendingErrorInCycle) break;
                        int pos = 0;
                        _ = ReadCString(payload, ref pos); // portal
                        _ = ReadCString(payload, ref pos); // stmt
                        short fmtCount = BinaryPrimitives.ReadInt16BigEndian(payload.AsSpan(pos, 2));
                        pos += 2 + fmtCount * 2;
                        short paramCount = BinaryPrimitives.ReadInt16BigEndian(payload.AsSpan(pos, 2));
                        pos += 2;
                        boundParams = new string?[paramCount];
                        for (int i = 0; i < paramCount; i++)
                        {
                            int len = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(pos, 4));
                            pos += 4;
                            if (len < 0) boundParams[i] = null;
                            else
                            {
                                boundParams[i] = Encoding.UTF8.GetString(payload, pos, len);
                                pos += len;
                            }
                        }
                        SendMessage(stream, (byte)'2', []);
                        break;
                    }

                    case (byte)'D': // Describe
                        // Deferred until Execute sends RowDescription or NoData (valid per PG v3 when Describe+Execute are pipelined).
                        break;

                    case (byte)'E': // Execute
                    {
                        if (pendingErrorInCycle) break;
                        _recorded.Enqueue(new RecordedQuery(parsedSql, boundParams));
                        pendingErrorInCycle = !ExecuteStatement(
                            stream, parsedSql.Trim(), boundParams,
                            ref txStatus, ref inTx,
                            ref txSnapshotItems, ref txSnapshotNextItemId,
                            ref txSnapshotT, ref txSnapshotHasSessions, ref txSnapshotSessions);
                        break;
                    }

                    case (byte)'S': // Sync
                        pendingErrorInCycle = false;
                        SendReadyForQuery(stream, txStatus);
                        break;
                }
            }
        }

        private bool ExecuteStatement(
            Stream stream, string sql, string?[] p,
            ref byte txStatus, ref bool inTx,
            ref List<ItemRow>? snapItems, ref int snapNextItemId,
            ref List<int>? snapT, ref bool snapHasSessions, ref Dictionary<string, string>? snapSessions)
        {
            if (sql.StartsWith("BEGIN", StringComparison.OrdinalIgnoreCase))
            {
                lock (_stateLock)
                {
                    snapItems = [.. _items];
                    snapNextItemId = _nextItemId;
                    snapT = [.. _tIds];
                    snapHasSessions = _hasSessionsTable;
                    snapSessions = new Dictionary<string, string>(_sessions, StringComparer.Ordinal);
                }
                inTx = true;
                txStatus = (byte)'T';
                SendMessage(stream, (byte)'n', []);
                SendCommandComplete(stream, "BEGIN");
                return true;
            }

            if (sql.Equals("COMMIT", StringComparison.OrdinalIgnoreCase))
            {
                inTx = false;
                txStatus = (byte)'I';
                snapItems = null; snapT = null; snapSessions = null;
                SendMessage(stream, (byte)'n', []);
                SendCommandComplete(stream, "COMMIT");
                return true;
            }

            if (sql.Equals("ROLLBACK", StringComparison.OrdinalIgnoreCase))
            {
                if (inTx)
                {
                    lock (_stateLock)
                    {
                        if (snapItems is not null) _items = snapItems;
                        _nextItemId = snapNextItemId;
                        if (snapT is not null) _tIds = snapT;
                        _hasSessionsTable = snapHasSessions;
                        if (snapSessions is not null) _sessions = snapSessions;
                    }
                }
                inTx = false;
                txStatus = (byte)'I';
                snapItems = null; snapT = null; snapSessions = null;
                SendMessage(stream, (byte)'n', []);
                SendCommandComplete(stream, "ROLLBACK");
                return true;
            }

            if (txStatus == (byte)'E')
            {
                SendError(stream, "25P02", "current transaction is aborted, commands ignored until end of transaction block");
                return false;
            }

            if (sql.Equals("SELECT * FROM nowhere", StringComparison.OrdinalIgnoreCase))
            {
                if (inTx) txStatus = (byte)'E';
                SendError(stream, "42P01", "relation \"nowhere\" does not exist", position: "15");
                return false;
            }

            if (sql.Equals("SELECT * FROM stream_error", StringComparison.OrdinalIgnoreCase))
            {
                SendRowDescription(stream, [("n", 23)]);
                SendDataRow(stream, ["1"]);
                if (inTx) txStatus = (byte)'E';
                SendError(stream, "22012", "division by zero");
                return false;
            }

            if (sql.Equals("SELECT 1 AS n", StringComparison.OrdinalIgnoreCase))
            {
                SendRowDescription(stream, [("n", 23)]);
                SendDataRow(stream, ["1"]);
                SendCommandComplete(stream, "SELECT 1");
                return true;
            }

            if (sql.Equals("SELECT * FROM all_types", StringComparison.OrdinalIgnoreCase))
            {
                SendRowDescription(stream, [
                    ("nil", 25), ("flag", 16), ("big", 20), ("flt", 700), ("uid", 2950), ("ts", 1114)
                ]);
                SendDataRow(stream, [
                    null, "t", "42", "1.25", "550e8400-e29b-41d4-a716-446655440000", "2026-11-20 14:15:16"
                ]);
                SendCommandComplete(stream, "SELECT 1");
                return true;
            }

            if (sql.StartsWith("SELECT 'a@x'", StringComparison.Ordinal))
            {
                SendRowDescription(stream, [("v", 25)]);
                SendDataRow(stream, ["ok"]);
                SendCommandComplete(stream, "SELECT 1");
                return true;
            }

            lock (_stateLock)
            {
                // Table items
                if (sql.StartsWith("CREATE TABLE items", StringComparison.OrdinalIgnoreCase))
                {
                    _hasItemsTable = true;
                    _items.Clear();
                    _nextItemId = 1;
                    SendMessage(stream, (byte)'n', []);
                    SendCommandComplete(stream, "CREATE TABLE");
                    return true;
                }

                if (_hasItemsTable && sql.StartsWith("INSERT INTO items (title, price, done, due, added, photo, score, stars)", StringComparison.OrdinalIgnoreCase))
                {
                    int id = _nextItemId++;
                    string? dueDate = p[3] is { Length: >= 10 } d ? d[..10] : p[3];
                    string? addedUtc = NormalizeToPgUtc(p[4]);
                    _items.Add(new ItemRow(id, p[0] ?? "", p[1], p[2] == "true", dueDate, addedUtc, p[5], p[6], p[7]));
                    SendRowDescription(stream, [("id", 23)]);
                    SendDataRow(stream, [id.ToString(CultureInfo.InvariantCulture)]);
                    SendCommandComplete(stream, "INSERT 0 1");
                    return true;
                }

                if (_hasItemsTable && sql.StartsWith("INSERT INTO items (title, done)", StringComparison.OrdinalIgnoreCase))
                {
                    _items.Add(new ItemRow(_nextItemId++, p[0] ?? "", null, true, null, null, null, null, null));
                    _items.Add(new ItemRow(_nextItemId++, p[1] ?? "", null, false, null, null, null, null, null));
                    SendMessage(stream, (byte)'n', []);
                    SendCommandComplete(stream, "INSERT 0 2");
                    return true;
                }

                if (_hasItemsTable && sql.StartsWith("SELECT title, price, done, due, added, photo, score, stars FROM items WHERE id =", StringComparison.OrdinalIgnoreCase))
                {
                    int id = int.Parse(p[0]!, CultureInfo.InvariantCulture);
                    SendRowDescription(stream, [
                        ("title", 1043), ("price", 1700), ("done", 16), ("due", 1082),
                        ("added", 1184), ("photo", 17), ("score", 701), ("stars", 21)
                    ]);
                    int count = 0;
                    foreach (var it in _items)
                    {
                        if (it.Id != id) continue;
                        SendDataRow(stream, [it.Title, it.Price, it.Done ? "t" : "f", it.Due, it.Added, it.Photo, it.Score, it.Stars]);
                        count++;
                    }
                    SendCommandComplete(stream, $"SELECT {count}");
                    return true;
                }

                if (_hasItemsTable && sql.StartsWith("SELECT title, price, done, added, photo, score, stars FROM items WHERE id =", StringComparison.OrdinalIgnoreCase))
                {
                    int id = int.Parse(p[0]!, CultureInfo.InvariantCulture);
                    SendRowDescription(stream, [
                        ("title", 1043), ("price", 1700), ("done", 16),
                        ("added", 1184), ("photo", 17), ("score", 701), ("stars", 21)
                    ]);
                    int count = 0;
                    foreach (var it in _items)
                    {
                        if (it.Id != id) continue;
                        SendDataRow(stream, [it.Title, it.Price, it.Done ? "t" : "f", it.Added, it.Photo, it.Score, it.Stars]);
                        count++;
                    }
                    SendCommandComplete(stream, $"SELECT {count}");
                    return true;
                }

                if (_hasItemsTable && sql.StartsWith("SELECT due FROM items WHERE id =", StringComparison.OrdinalIgnoreCase))
                {
                    int id = int.Parse(p[0]!, CultureInfo.InvariantCulture);
                    SendRowDescription(stream, [("due", 1082)]);
                    int count = 0;
                    foreach (var it in _items)
                    {
                        if (it.Id != id) continue;
                        SendDataRow(stream, [it.Due]);
                        count++;
                    }
                    SendCommandComplete(stream, $"SELECT {count}");
                    return true;
                }

                if (_hasItemsTable && sql.StartsWith("SELECT title FROM items WHERE done =", StringComparison.OrdinalIgnoreCase))
                {
                    bool want = p[0] == "true";
                    SendRowDescription(stream, [("title", 1043)]);
                    int count = 0;
                    foreach (var it in _items.OrderBy(r => r.Id))
                    {
                        if (it.Done != want) continue;
                        SendDataRow(stream, [it.Title]);
                        count++;
                    }
                    SendCommandComplete(stream, $"SELECT {count}");
                    return true;
                }

                // Table t
                if (sql.StartsWith("CREATE TABLE t", StringComparison.OrdinalIgnoreCase))
                {
                    _hasTTable = true;
                    _tIds.Clear();
                    SendMessage(stream, (byte)'n', []);
                    SendCommandComplete(stream, "CREATE TABLE");
                    return true;
                }

                if (_hasTTable && sql.StartsWith("INSERT INTO t VALUES (", StringComparison.OrdinalIgnoreCase))
                {
                    int open = sql.IndexOf('(');
                    int close = sql.IndexOf(')', open + 1);
                    int id = int.Parse(sql[(open + 1)..close].Trim(), CultureInfo.InvariantCulture);
                    if (_tIds.Contains(id))
                    {
                        if (inTx) txStatus = (byte)'E';
                        SendError(stream, "23505", "duplicate key value violates unique constraint \"t_pkey\"");
                        return false;
                    }
                    _tIds.Add(id);
                    SendMessage(stream, (byte)'n', []);
                    SendCommandComplete(stream, "INSERT 0 1");
                    return true;
                }

                if (_hasTTable && sql.Equals("SELECT COUNT(*) AS n FROM t", StringComparison.OrdinalIgnoreCase))
                {
                    SendRowDescription(stream, [("n", 20)]);
                    SendDataRow(stream, [_tIds.Count.ToString(CultureInfo.InvariantCulture)]);
                    SendCommandComplete(stream, "SELECT 1");
                    return true;
                }

                if (_hasTTable && sql.Equals("SELECT id FROM t ORDER BY id", StringComparison.OrdinalIgnoreCase))
                {
                    SendRowDescription(stream, [("id", 23)]);
                    var ordered = _tIds.OrderBy(x => x).ToList();
                    foreach (var id in ordered) SendDataRow(stream, [id.ToString(CultureInfo.InvariantCulture)]);
                    SendCommandComplete(stream, $"SELECT {ordered.Count}");
                    return true;
                }

                // Table wasp_sessions
                if (sql.StartsWith("SELECT data FROM wasp_sessions WHERE id =", StringComparison.OrdinalIgnoreCase))
                {
                    if (!_hasSessionsTable)
                    {
                        if (inTx) txStatus = (byte)'E';
                        SendError(stream, "42P01", "relation \"wasp_sessions\" does not exist");
                        return false;
                    }
                    SendRowDescription(stream, [("data", 25)]);
                    string id = p[0] ?? "";
                    if (_sessions.TryGetValue(id, out var data))
                    {
                        SendDataRow(stream, [data]);
                        SendCommandComplete(stream, "SELECT 1");
                    }
                    else
                    {
                        SendCommandComplete(stream, "SELECT 0");
                    }
                    return true;
                }

                if (sql.StartsWith("CREATE TABLE wasp_sessions", StringComparison.OrdinalIgnoreCase))
                {
                    _hasSessionsTable = true;
                    _sessions.Clear();
                    SendMessage(stream, (byte)'n', []);
                    SendCommandComplete(stream, "CREATE TABLE");
                    return true;
                }

                if (sql.StartsWith("CREATE INDEX wasp_sessions_used", StringComparison.OrdinalIgnoreCase))
                {
                    SendMessage(stream, (byte)'n', []);
                    SendCommandComplete(stream, "CREATE INDEX");
                    return true;
                }

                if (sql.StartsWith("INSERT INTO wasp_sessions", StringComparison.OrdinalIgnoreCase))
                {
                    _sessions["schema"] = "{\"schema\": 1}";
                    SendMessage(stream, (byte)'n', []);
                    SendCommandComplete(stream, "INSERT 0 1");
                    return true;
                }
            }

            if (inTx) txStatus = (byte)'E';
            SendError(stream, "42601", $"mock server does not recognize statement: {sql}");
            return false;
        }

        private static string? NormalizeToPgUtc(string? input)
        {
            if (input is null) return null;
            if (DateTimeOffset.TryParse(input, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
            {
                return dto.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss+00", CultureInfo.InvariantCulture);
            }
            return input;
        }

        private static Dictionary<string, string> ParseStartupParams(byte[] payload)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            int pos = 0;
            while (pos < payload.Length)
            {
                string key = ReadCString(payload, ref pos);
                if (key.Length == 0) break;
                string val = ReadCString(payload, ref pos);
                map[key] = val;
            }
            return map;
        }

        private static bool ReadInt32(Stream stream, out int value)
        {
            var buf = new byte[4];
            int total = 0;
            while (total < 4)
            {
                int n = stream.Read(buf, total, 4 - total);
                if (n == 0) { value = 0; return false; }
                total += n;
            }
            value = BinaryPrimitives.ReadInt32BigEndian(buf);
            return true;
        }

        private static bool ReadFrontendMessage(Stream stream, out byte type, out byte[] payload)
        {
            int b = stream.ReadByte();
            if (b < 0) { type = 0; payload = []; return false; }
            type = (byte)b;
            if (!ReadInt32(stream, out int len) || len < 4) { payload = []; return false; }
            payload = new byte[len - 4];
            if (payload.Length > 0) stream.ReadExactly(payload, 0, payload.Length);
            return true;
        }

        private static string ReadCString(byte[] buf, int start)
        {
            int pos = start;
            return ReadCString(buf, ref pos);
        }

        private static string ReadCString(byte[] buf, ref int pos)
        {
            int start = pos;
            while (pos < buf.Length && buf[pos] != 0) pos++;
            string s = Encoding.UTF8.GetString(buf, start, pos - start);
            if (pos < buf.Length && buf[pos] == 0) pos++;
            return s;
        }

        private static void SendAuthInt32(Stream stream, int code)
        {
            var buf = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(buf, code);
            SendMessage(stream, (byte)'R', buf);
        }

        private static void SendParameterStatus(Stream stream, string name, string val)
        {
            using var ms = new MemoryStream();
            WriteCString(ms, name);
            WriteCString(ms, val);
            SendMessage(stream, (byte)'S', ms.ToArray());
        }

        private static void SendBackendKeyData(Stream stream, int pid, int secret)
        {
            var buf = new byte[8];
            BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(0, 4), pid);
            BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(4, 4), secret);
            SendMessage(stream, (byte)'K', buf);
        }

        private static void SendReadyForQuery(Stream stream, byte txStatus) => SendMessage(stream, (byte)'Z', [txStatus]);

        private static void SendCommandComplete(Stream stream, string tag)
        {
            using var ms = new MemoryStream();
            WriteCString(ms, tag);
            SendMessage(stream, (byte)'C', ms.ToArray());
        }

        private static void SendRowDescription(Stream stream, (string Name, int Oid)[] cols)
        {
            using var ms = new MemoryStream();
            WriteInt16(ms, (short)cols.Length);
            foreach (var (name, oid) in cols)
            {
                WriteCString(ms, name);
                WriteInt32(ms, 0); // tableOid
                WriteInt16(ms, 0); // attrNum
                WriteInt32(ms, oid);
                WriteInt16(ms, -1); // typeSize
                WriteInt32(ms, -1); // typeMod
                WriteInt16(ms, 0); // formatCode (text)
            }
            SendMessage(stream, (byte)'T', ms.ToArray());
        }

        private static void SendDataRow(Stream stream, string?[] values)
        {
            using var ms = new MemoryStream();
            WriteInt16(ms, (short)values.Length);
            foreach (var val in values)
            {
                if (val is null)
                {
                    WriteInt32(ms, -1);
                }
                else
                {
                    byte[] utf8 = Encoding.UTF8.GetBytes(val);
                    WriteInt32(ms, utf8.Length);
                    ms.Write(utf8);
                }
            }
            SendMessage(stream, (byte)'D', ms.ToArray());
        }

        private static void SendError(Stream stream, string sqlState, string message, string? position = null)
        {
            using var ms = new MemoryStream();
            ms.WriteByte((byte)'S'); WriteCString(ms, "ERROR");
            ms.WriteByte((byte)'C'); WriteCString(ms, sqlState);
            ms.WriteByte((byte)'M'); WriteCString(ms, message);
            if (position is not null) { ms.WriteByte((byte)'P'); WriteCString(ms, position); }
            ms.WriteByte(0);
            SendMessage(stream, (byte)'E', ms.ToArray());
        }

        private static void SendMessage(Stream stream, byte type, byte[] payload)
        {
            var header = new byte[5];
            header[0] = type;
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1, 4), payload.Length + 4);
            stream.Write(header, 0, 5);
            if (payload.Length > 0) stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }

        private static void WriteInt16(Stream s, short v)
        {
            var b = new byte[2];
            BinaryPrimitives.WriteInt16BigEndian(b, v);
            s.Write(b);
        }

        private static void WriteInt32(Stream s, int v)
        {
            var b = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(b, v);
            s.Write(b);
        }

        private static void WriteCString(Stream s, string text)
        {
            if (text.Length > 0) s.Write(Encoding.UTF8.GetBytes(text));
            s.WriteByte(0);
        }
    }
}
