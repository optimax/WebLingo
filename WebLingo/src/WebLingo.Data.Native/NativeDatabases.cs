using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using WebLingo.Platform.Abstractions;

namespace WebLingo.Data.Native;

/// <summary>
/// Native database provider (<see cref="IWebLingoDatabases"/>) backed by native SQLite (<c>e_sqlite3.dll</c> /
/// <c>sqlite3.dll</c> via <see cref="NativeSqlite"/>) and pure Native C# wire-protocol drivers
/// (<see cref="NativePostgreSql"/>, <see cref="NativeMySql"/>, and <see cref="NativeSqlServer"/>), implementing
/// WebLingo's database contracts, connection pool gates, file capability enforcement, declared-type mapping,
/// transactions, streaming row cursors, and provider diagnostics.
/// </summary>
public sealed class NativeDatabases(IReadOnlyDictionary<string, WebLingoSecret> configured, string folder, IWebLingoSecrets? secrets = null)
    : IWebLingoDatabases
{
    public NativeDatabases(IReadOnlyDictionary<string, string> configured, string folder)
        : this(Given(configured), folder)
    {
    }

    private static Dictionary<string, WebLingoSecret> Given(IReadOnlyDictionary<string, string> configured)
    {
        var given = new Dictionary<string, WebLingoSecret>(StringComparer.Ordinal);
        foreach (var (name, connection) in configured) given[name] = WebLingoSecret.Given(connection);
        return given;
    }

    /// <summary>The providers this platform recognizes.</summary>
    public static readonly IReadOnlyList<string> Providers = ["sqlite", "sqlserver", "mysql", "postgresql"];

    /// <summary>The site's file capabilities, which a SQLite database named by a script is checked against.</summary>
    public IWebLingoFileCapabilities? Files { get; init; }

    private readonly ConcurrentDictionary<string, NativeConnectionGate> _gates = new(StringComparer.Ordinal);

    public IWebLingoConnectionGate? Gate(string nameOrConnection) => GateOf(nameOrConnection);

    private NativeConnectionGate? GateOf(string nameOrConnection)
    {
        var known = nameOrConnection.Contains(':') ? nameOrConnection
            : configured.TryGetValue(nameOrConnection, out var found) && found.Source == WebLingoSecretSource.Given ? found.Text : null;
        if (known is not null && known.StartsWith("sqlite:", StringComparison.Ordinal)) return null;
        return _gates.GetOrAdd(nameOrConnection, _ => new NativeConnectionGate());
    }

    public IWebLingoDatabaseConnection Open(string nameOrConnection)
    {
        var gate = GateOf(nameOrConnection);
        gate?.Enter();
        return Opened(nameOrConnection, gate);
    }

    public IWebLingoDatabaseConnection Open(string nameOrConnection, IWebLingoConnectionGate gate)
    {
        if (gate is not NativeConnectionGate own || !ReferenceEquals(GateOf(nameOrConnection), own))
        {
            throw new ArgumentException("The gate is not the one this database's Gate gave.", nameof(gate));
        }
        return Opened(nameOrConnection, own);
    }

    private IWebLingoDatabaseConnection Opened(string nameOrConnection, NativeConnectionGate? gate)
    {
        try
        {
            return OpenedIn(nameOrConnection, gate);
        }
        catch
        {
            gate?.Leave();
            throw;
        }
    }

    private IWebLingoDatabaseConnection OpenedIn(string nameOrConnection, NativeConnectionGate? gate)
    {
        string connection;
        string? relativeTo = null;
        if (nameOrConnection.Contains(':')) connection = nameOrConnection;
        else if (configured.TryGetValue(nameOrConnection, out var found)) (connection, relativeTo) = (Read(nameOrConnection, found), folder);
        else throw Invalid($"'{nameOrConnection}' is not a database the configuration names");

        var colon = connection.IndexOf(':');
        if (colon < 0) throw Invalid("a configured database connection string must start with its provider and a colon");
        var (provider, rest) = (connection[..colon], connection[(colon + 1)..]);

        return provider switch
        {
            "sqlite" => OpenSqlite(rest, relativeTo, relativeTo is null ? Files : null, gate),
            "mysql" => NativeMySql.Open(rest, relativeTo is null && Files is not null, gate),
            "postgresql" => OpenPostgreSql(rest, relativeTo is null && Files is not null, gate),
            "sqlserver" => OpenSqlServer(rest, gate),
            _ => throw Invalid($"'{provider}' is not a database's provider WebLingo has, which are \"{string.Join("\", \"", Providers)}\"")
        };
    }

    private static IWebLingoDatabaseConnection OpenSqlServer(string rest, NativeConnectionGate? gate)
    {
        var config = NativeSqlServer.ParseConnectionString(rest);
        gate?.Learn(config.Pooling ? config.MaxPoolSize : int.MaxValue);
        return NativeSqlServer.Open(config, gate is null ? null : gate.Leave);
    }

    private static IWebLingoDatabaseConnection OpenPostgreSql(string rest, bool siteSupplied, NativeConnectionGate? gate)
    {
        if (siteSupplied)
        {
            throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.NotAllowed,
                "a site opens PostgreSQL by a name in wasp.config");
        }
        var config = NativePostgreSql.ParseConnectionString(rest);
        gate?.Learn(config.Pooling ? config.MaxPoolSize : int.MaxValue);
        return NativePostgreSql.Open(config, gate is null ? null : gate.Leave);
    }

    private string Read(string name, WebLingoSecret secret)
    {
        if (secret.Source == WebLingoSecretSource.Given) return secret.Text;
        try
        {
            return (secrets ?? throw new WebLingoSecretException("this host reads no secrets")).Read(secret);
        }
        catch (WebLingoSecretException failure)
        {
            throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed, $"the database '{name}''s connection string cannot be read: {failure.Message}");
        }
    }

    private static SqliteNativeConnection OpenSqlite(string rest, string? relativeTo, IWebLingoFileCapabilities? files, NativeConnectionGate? gate)
    {
        var parsed = ParseSqliteConnectionString(rest);
        if (parsed.DataSource.Length == 0) throw Invalid("a SQLite database is a file's path, or :memory:");
        var inMemory = parsed.DataSource == ":memory:" || parsed.Mode == SqliteMode.Memory;
        var uri = parsed.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

        if (files is not null && uri)
        {
            throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.NotAllowed,
                $"'{parsed.DataSource}' cannot be opened: a site's script names a SQLite database by its path, not by a file: URI");
        }

        string dataSource = parsed.DataSource;
        if (files is not null && !inMemory)
        {
            try
            {
                dataSource = files.Resolve(dataSource, write: parsed.Mode != SqliteMode.ReadOnly);
            }
            catch (WebLingoFileSystemException failure)
            {
                throw new WebLingoDatabaseException(
                    failure.Kind == WebLingoFileErrorKind.NotAllowed ? WebLingoDatabaseErrorKind.NotAllowed : WebLingoDatabaseErrorKind.Invalid,
                    $"the database '{dataSource}' cannot be opened: {failure.Message}");
            }
        }
        else if (dataSource != ":memory:" && !uri)
        {
            dataSource = relativeTo is null ? Path.GetFullPath(dataSource) : Path.GetFullPath(dataSource, relativeTo);
        }

        int flags = parsed.Mode switch
        {
            SqliteMode.ReadOnly => NativeSqlite.SQLITE_OPEN_READONLY,
            SqliteMode.ReadWrite => NativeSqlite.SQLITE_OPEN_READWRITE,
            SqliteMode.Memory => NativeSqlite.SQLITE_OPEN_READWRITE | NativeSqlite.SQLITE_OPEN_CREATE | NativeSqlite.SQLITE_OPEN_MEMORY,
            _ => NativeSqlite.SQLITE_OPEN_READWRITE | NativeSqlite.SQLITE_OPEN_CREATE
        };
        if (uri) flags |= NativeSqlite.SQLITE_OPEN_URI;
        flags |= NativeSqlite.SQLITE_OPEN_FULLMUTEX;
        if (parsed.Cache == SqliteCache.Shared) flags |= NativeSqlite.SQLITE_OPEN_SHAREDCACHE;
        else if (parsed.Cache == SqliteCache.Private) flags |= NativeSqlite.SQLITE_OPEN_PRIVATECACHE;

        try
        {
            NativeSqlite.EnsureLoaded();
        }
        catch (Exception ex)
        {
            throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed, $"the database cannot be opened: {ex.Message}");
        }

        int rc = NativeSqlite.OpenV2(dataSource, out nint db, flags);
        if (rc != NativeSqlite.SQLITE_OK)
        {
            string msg = db != 0 ? NativeSqlite.ErrMsg(db) : "unable to open database file";
            if (db != 0) NativeSqlite.CloseV2(db);
            throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed,
                $"the database cannot be opened: SQLite Error {rc}: '{msg}'.");
        }

        NativeSqlite.BusyTimeout(db, parsed.DefaultTimeoutSeconds * 1000);
        gate?.Learn(int.MaxValue);
        var conn = new SqliteNativeConnection(db, parsed.DefaultTimeoutSeconds, gate);
        try
        {
            if (parsed.ForeignKeys) conn.ExecuteInternal("PRAGMA foreign_keys = ON;");
        }
        catch
        {
            conn.Dispose();
            throw;
        }
        return conn;
    }

    private enum SqliteMode { ReadWriteCreate, ReadWrite, ReadOnly, Memory }
    private enum SqliteCache { Default, Private, Shared }

    private readonly record struct SqliteConfig(string DataSource, SqliteMode Mode, SqliteCache Cache, int DefaultTimeoutSeconds, bool ForeignKeys);

    private static SqliteConfig ParseSqliteConnectionString(string rest)
    {
        if (!rest.Contains('='))
            return new SqliteConfig(rest, SqliteMode.ReadWriteCreate, SqliteCache.Default, 30, true);

        string dataSource = "";
        var mode = SqliteMode.ReadWriteCreate;
        var cache = SqliteCache.Default;
        int defaultTimeout = 30;
        bool foreignKeys = true;

        foreach (var rawPart in rest.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = rawPart.Trim();
            if (part.Length == 0) continue;
            int eq = part.IndexOf('=');
            if (eq <= 0) throw Invalid($"'{rest}' is not a SQLite connection string: missing '=' in '{part}'");
            string key = part[..eq].Trim();
            string val = part[(eq + 1)..].Trim();
            if (val.Length >= 2 && ((val[0] == '"' && val[^1] == '"') || (val[0] == '\'' && val[^1] == '\'')))
                val = val[1..^1];

            if (key.Equals("Data Source", StringComparison.OrdinalIgnoreCase)
                || key.Equals("DataSource", StringComparison.OrdinalIgnoreCase)
                || key.Equals("Filename", StringComparison.OrdinalIgnoreCase))
            {
                dataSource = val;
            }
            else if (key.Equals("Mode", StringComparison.OrdinalIgnoreCase))
            {
                mode = val.ToLowerInvariant() switch
                {
                    "readwritecreate" => SqliteMode.ReadWriteCreate,
                    "readwrite" => SqliteMode.ReadWrite,
                    "readonly" => SqliteMode.ReadOnly,
                    "memory" => SqliteMode.Memory,
                    _ => throw Invalid($"'{rest}' is not a SQLite connection string: unknown Mode '{val}'")
                };
            }
            else if (key.Equals("Cache", StringComparison.OrdinalIgnoreCase))
            {
                cache = val.ToLowerInvariant() switch
                {
                    "default" => SqliteCache.Default,
                    "private" => SqliteCache.Private,
                    "shared" => SqliteCache.Shared,
                    _ => throw Invalid($"'{rest}' is not a SQLite connection string: unknown Cache '{val}'")
                };
            }
            else if (key.Equals("Default Timeout", StringComparison.OrdinalIgnoreCase)
                || key.Equals("Command Timeout", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out defaultTimeout) || defaultTimeout < 0)
                    throw Invalid($"'{rest}' is not a SQLite connection string: invalid Default Timeout '{val}'");
            }
            else if (key.Equals("Foreign Keys", StringComparison.OrdinalIgnoreCase))
            {
                if (!bool.TryParse(val, out foreignKeys))
                    throw Invalid($"'{rest}' is not a SQLite connection string: invalid Foreign Keys '{val}'");
            }
            else if (key.Equals("Pooling", StringComparison.OrdinalIgnoreCase)
                || key.Equals("Recursive Triggers", StringComparison.OrdinalIgnoreCase))
            {
                // Accepted for compatibility with Microsoft.Data.Sqlite connection strings.
            }
            else
            {
                throw Invalid($"'{rest}' is not a SQLite connection string: Keyword not supported: '{key}'.");
            }
        }
        return new SqliteConfig(dataSource, mode, cache, defaultTimeout, foreignKeys);
    }

    private static WebLingoDatabaseException Invalid(string message) => new(WebLingoDatabaseErrorKind.Invalid, message);

    private sealed unsafe class SqliteNativeConnection(nint db, int defaultTimeoutSeconds, NativeConnectionGate? gate) : IWebLingoStreamingDatabaseConnection
    {
        private readonly object _gate = new();
        private readonly NativeConnectionGate? _connGate = gate;
        private nint _db = db;
        private bool _inTransaction;
        private SqliteCursor? _cursor;
        private bool _closed;

        public string Provider => "sqlite";
        public string ServerVersion { get; } = NativeSqlite.LibVersion();

        public WebLingoDatabaseRows Query(string sql, IReadOnlyList<KeyValuePair<string, object?>> values, int? timeoutSeconds) => Run(() =>
        {
            ApplyTimeout(timeoutSeconds);
            byte[] utf8 = NativeSqlite.ToUtf8Null(sql);
            string[]? resultColumns = null;
            object?[][]? resultRows = null;

            fixed (byte* basePtr = utf8)
            {
                byte* cur = basePtr;
                byte* end = basePtr + utf8.Length - 1;
                while (cur < end)
                {
                    int remaining = (int)(end - cur);
                    int rc = NativeSqlite.PrepareV2(_db, cur, remaining, out nint stmt, out byte* tail);
                    if (rc != NativeSqlite.SQLITE_OK) ThrowSqlite(rc);
                    cur = tail == null || tail <= cur ? end : tail;
                    if (stmt == 0) continue;

                    try
                    {
                        BindAll(stmt, values);
                        int colCount = NativeSqlite.ColumnCount(stmt);
                        if (colCount > 0)
                        {
                            var cols = ReadColumns(stmt, colCount);
                            var rows = new List<object?[]>();
                            try
                            {
                                while (true)
                                {
                                    int stepRc = NativeSqlite.Step(stmt);
                                    if (stepRc == NativeSqlite.SQLITE_ROW)
                                    {
                                        rows.Add(ReadRow(stmt, colCount));
                                    }
                                    else if (stepRc == NativeSqlite.SQLITE_DONE)
                                    {
                                        break;
                                    }
                                    else
                                    {
                                        ThrowSqlite(stepRc);
                                    }
                                }
                                resultColumns = cols;
                                resultRows = rows.ToArray();
                            }
                            finally
                            {
                                rows.Free();
                            }
                        }
                        else
                        {
                            while (true)
                            {
                                int stepRc = NativeSqlite.Step(stmt);
                                if (stepRc == NativeSqlite.SQLITE_DONE) break;
                                if (stepRc != NativeSqlite.SQLITE_ROW) ThrowSqlite(stepRc);
                            }
                        }
                    }
                    finally
                    {
                        NativeSqlite.Finalize(stmt);
                    }
                }
            }
            return new WebLingoDatabaseRows(resultColumns ?? [], resultRows ?? []);
        });

        public IWebLingoDatabaseCursor OpenRows(string sql, IReadOnlyList<KeyValuePair<string, object?>> values, int? timeoutSeconds) => Run(() =>
        {
            ApplyTimeout(timeoutSeconds);
            byte[] utf8 = NativeSqlite.ToUtf8Null(sql);
            nint activeStmt = 0;
            fixed (byte* basePtr = utf8)
            {
                byte* cur = basePtr;
                byte* end = basePtr + utf8.Length - 1;
                while (cur < end)
                {
                    int remaining = (int)(end - cur);
                    int rc = NativeSqlite.PrepareV2(_db, cur, remaining, out nint stmt, out byte* tail);
                    if (rc != NativeSqlite.SQLITE_OK) ThrowSqlite(rc);
                    cur = tail == null || tail <= cur ? end : tail;
                    if (stmt == 0) continue;
                    activeStmt = stmt;
                    break;
                }
            }
            if (activeStmt == 0)
            {
                return _cursor = new SqliteCursor(this, 0, []);
            }
            try
            {
                BindAll(activeStmt, values);
                int colCount = NativeSqlite.ColumnCount(activeStmt);
                var cols = ReadColumns(activeStmt, colCount);
                return _cursor = new SqliteCursor(this, activeStmt, cols);
            }
            catch
            {
                NativeSqlite.Finalize(activeStmt);
                throw;
            }
        });

        public long Execute(string sql, IReadOnlyList<KeyValuePair<string, object?>> values, int? timeoutSeconds) => Run(() =>
        {
            ApplyTimeout(timeoutSeconds);
            long totalChanged = 0;
            byte[] utf8 = NativeSqlite.ToUtf8Null(sql);
            fixed (byte* basePtr = utf8)
            {
                byte* cur = basePtr;
                byte* end = basePtr + utf8.Length - 1;
                while (cur < end)
                {
                    int remaining = (int)(end - cur);
                    int rc = NativeSqlite.PrepareV2(_db, cur, remaining, out nint stmt, out byte* tail);
                    if (rc != NativeSqlite.SQLITE_OK) ThrowSqlite(rc);
                    cur = tail == null || tail <= cur ? end : tail;
                    if (stmt == 0) continue;
                    try
                    {
                        BindAll(stmt, values);
                        while (true)
                        {
                            int stepRc = NativeSqlite.Step(stmt);
                            if (stepRc == NativeSqlite.SQLITE_DONE) break;
                            if (stepRc != NativeSqlite.SQLITE_ROW) ThrowSqlite(stepRc);
                        }
                        if (NativeSqlite.ColumnCount(stmt) == 0)
                        {
                            totalChanged += Math.Max(0, NativeSqlite.Changes(_db));
                        }
                    }
                    finally
                    {
                        NativeSqlite.Finalize(stmt);
                    }
                }
            }
            return totalChanged;
        });

        public void Begin(string? isolation) => Run(() =>
        {
            if (_inTransaction) throw Invalid("a transaction is open already: a connection's transactions do not nest");
            string beginSql = isolation switch
            {
                null or "serializable" => "BEGIN;",
                "readUncommitted" => "PRAGMA read_uncommitted = 1; BEGIN;",
                "readCommitted" or "repeatableRead" or "snapshot" =>
                    throw Invalid($"sqlite does not take the isolation '{isolation}': SQLite supports serializable and readUncommitted"),
                _ => throw Invalid($"'{isolation}' is not an isolation")
            };
            ExecuteInternal(beginSql);
            _inTransaction = true;
            return true;
        });

        public void Commit() => Run(() =>
        {
            if (!_inTransaction) throw Invalid("no transaction is open to commit");
            _inTransaction = false;
            ExecuteInternal("COMMIT;");
            return true;
        });

        public void Rollback() => Run(() =>
        {
            if (!_inTransaction) throw Invalid("no transaction is open to roll back");
            _inTransaction = false;
            ExecuteInternal("ROLLBACK;");
            return true;
        });

        internal void ExecuteInternal(string sql)
        {
            byte[] utf8 = NativeSqlite.ToUtf8Null(sql);
            fixed (byte* basePtr = utf8)
            {
                byte* cur = basePtr;
                byte* end = basePtr + utf8.Length - 1;
                while (cur < end)
                {
                    int remaining = (int)(end - cur);
                    int rc = NativeSqlite.PrepareV2(_db, cur, remaining, out nint stmt, out byte* tail);
                    if (rc != NativeSqlite.SQLITE_OK) ThrowSqlite(rc);
                    cur = tail == null || tail <= cur ? end : tail;
                    if (stmt == 0) continue;
                    try
                    {
                        while (true)
                        {
                            int stepRc = NativeSqlite.Step(stmt);
                            if (stepRc == NativeSqlite.SQLITE_DONE) break;
                            if (stepRc != NativeSqlite.SQLITE_ROW) ThrowSqlite(stepRc);
                        }
                    }
                    finally
                    {
                        NativeSqlite.Finalize(stmt);
                    }
                }
            }
        }

        public void Dispose()
        {
            bool released = false;
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                released = true;
                try { _cursor?.Dispose(); } catch { }
                if (_inTransaction)
                {
                    _inTransaction = false;
                    try { ExecuteInternal("ROLLBACK;"); } catch { }
                }
                if (_db != 0)
                {
                    NativeSqlite.CloseV2(_db);
                    _db = 0;
                }
            }
            if (released) _connGate?.Leave();
        }

        private void ApplyTimeout(int? timeoutSeconds)
        {
            int seconds = timeoutSeconds ?? defaultTimeoutSeconds;
            NativeSqlite.BusyTimeout(_db, seconds * 1000);
        }

        private void ThrowSqlite(int rc)
        {
            string msg = NativeSqlite.ErrMsg(_db);
            throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed, $"SQLite Error {rc}: '{msg}'.");
        }

        private T Run<T>(Func<T> operation, bool readingCursor = false)
        {
            lock (_gate)
            {
                if (_closed) throw Invalid("the database is closed");
                if (!readingCursor && _cursor is not null) throw Invalid("a row cursor is open: finish or dispose it first");
                return operation();
            }
        }

        private void BindAll(nint stmt, IReadOnlyList<KeyValuePair<string, object?>> values)
        {
            foreach (var (name, value) in values)
            {
                int idx = NativeSqlite.BindParameterIndex(stmt, "@" + name);
                if (idx == 0) idx = NativeSqlite.BindParameterIndex(stmt, ":" + name);
                if (idx == 0) idx = NativeSqlite.BindParameterIndex(stmt, "$" + name);
                if (idx == 0) continue;

                int rc = value switch
                {
                    null => NativeSqlite.BindNull(stmt, idx),
                    bool b => NativeSqlite.BindInt64(stmt, idx, b ? 1L : 0L),
                    long l => NativeSqlite.BindInt64(stmt, idx, l),
                    int n => NativeSqlite.BindInt64(stmt, idx, n),
                    short s => NativeSqlite.BindInt64(stmt, idx, s),
                    byte b => NativeSqlite.BindInt64(stmt, idx, b),
                    double d => NativeSqlite.BindDouble(stmt, idx, d),
                    float f => NativeSqlite.BindDouble(stmt, idx, f),
                    decimal m => NativeSqlite.BindText(stmt, idx, m.ToString(CultureInfo.InvariantCulture)),
                    string s => NativeSqlite.BindText(stmt, idx, s),
                    byte[] bytes => NativeSqlite.BindBlob(stmt, idx, bytes),
                    DateTimeOffset dto => NativeSqlite.BindText(stmt, idx, dto.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture)),
                    _ => NativeSqlite.BindText(stmt, idx, Convert.ToString(value, CultureInfo.InvariantCulture) ?? "")
                };
                if (rc != NativeSqlite.SQLITE_OK) ThrowSqlite(rc);
            }
        }

        private static string[] ReadColumns(nint stmt, int count)
        {
            var cols = new string[count];
            for (int i = 0; i < count; i++) cols[i] = NativeSqlite.ColumnName(stmt, i);
            return cols;
        }

        private static object?[] ReadRow(nint stmt, int count)
        {
            var row = new object?[count];
            for (int i = 0; i < count; i++) row[i] = ReadValue(stmt, i);
            return row;
        }

        private static object? ReadValue(nint stmt, int col)
        {
            int colType = NativeSqlite.ColumnType(stmt, col);
            if (colType == NativeSqlite.SQLITE_NULL) return null;

            string declared = NativeSqlite.ColumnDeclType(stmt, col).ToUpperInvariant();
            if (declared.Length > 0)
            {
                if (declared.Contains("DECIMAL") || declared.Contains("NUMERIC") || declared.Contains("MONEY"))
                {
                    if (colType == NativeSqlite.SQLITE_INTEGER) return (decimal)NativeSqlite.ColumnInt64(stmt, col);
                    if (colType == NativeSqlite.SQLITE_FLOAT) return (decimal)NativeSqlite.ColumnDouble(stmt, col);
                    string decText = NativeSqlite.ColumnText(stmt, col);
                    if (decimal.TryParse(decText, NumberStyles.Number, CultureInfo.InvariantCulture, out var decVal))
                        return decVal;
                }
                else if (declared.Contains("BOOL"))
                {
                    return NativeSqlite.ColumnInt64(stmt, col) != 0;
                }
                else if ((declared.Contains("DATE") || declared.Contains("TIMESTAMP")) && colType == NativeSqlite.SQLITE_TEXT)
                {
                    string dateText = NativeSqlite.ColumnText(stmt, col);
                    if (DateTimeOffset.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dto))
                        return dto;
                    return dateText;
                }
            }

            return colType switch
            {
                NativeSqlite.SQLITE_INTEGER => NativeSqlite.ColumnInt64(stmt, col),
                NativeSqlite.SQLITE_FLOAT => NativeSqlite.ColumnDouble(stmt, col),
                NativeSqlite.SQLITE_TEXT => NativeSqlite.ColumnText(stmt, col),
                NativeSqlite.SQLITE_BLOB => NativeSqlite.ColumnBlob(stmt, col),
                _ => null
            };
        }

        private sealed class SqliteCursor(SqliteNativeConnection owner, nint stmt, string[] columns) : IWebLingoDatabaseCursor
        {
            private nint _stmt = stmt;

            public IReadOnlyList<string> Columns => columns;

            public object?[]? Next() => owner.Run<object?[]?>(() =>
            {
                if (owner._cursor != this || _stmt == 0) return null;
                try
                {
                    int rc = NativeSqlite.Step(_stmt);
                    if (rc == NativeSqlite.SQLITE_ROW) return ReadRow(_stmt, columns.Length);
                    if (rc != NativeSqlite.SQLITE_DONE) owner.ThrowSqlite(rc);
                }
                catch
                {
                    Dispose();
                    throw;
                }
                Dispose();
                return null;
            }, readingCursor: true);

            public void Dispose()
            {
                lock (owner._gate)
                {
                    if (owner._cursor != this) return;
                    owner._cursor = null;
                    if (_stmt != 0)
                    {
                        NativeSqlite.Finalize(_stmt);
                        _stmt = 0;
                    }
                }
            }
        }
    }
}

/// <summary>
/// Tracks open connections against a database pool's configured maximum size so callers waiting for a pooled
/// connection can yield without occupying a thread (matching <c>DotNetDatabases.ConnectionGate</c>).
/// </summary>
internal sealed class NativeConnectionGate : IWebLingoConnectionGate
{
    private readonly object _sync = new();
    private readonly List<Action> _freed = [];
    private int _most = int.MaxValue;
    private int _held;

    public int Room
    {
        get
        {
            lock (_sync) return _most == int.MaxValue ? int.MaxValue : Math.Max(0, _most - _held);
        }
    }

    public bool TryEnter()
    {
        lock (_sync)
        {
            if (_held >= _most) return false;
            _held++;
            return true;
        }
    }

    public void Enter()
    {
        lock (_sync) _held++;
    }

    public void Leave()
    {
        lock (_sync) _held--;
        Tell();
    }

    public void Learn(int most)
    {
        bool grew;
        lock (_sync)
        {
            grew = most > _most;
            _most = most;
        }
        if (grew) Tell();
    }

    public void WhenFreed(Action freed)
    {
        lock (_sync) _freed.Add(freed);
    }

    private void Tell()
    {
        Action[] told;
        lock (_sync) told = _freed.ToArray();
        for (int i = 0; i < told.Length; i++) told[i]();
    }
}
