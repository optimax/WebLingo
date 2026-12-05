using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using WebLingo.Platform.Abstractions;

namespace WebLingo.Data.Native;

/// <summary>
/// Pure Native C# PostgreSQL wire-protocol v3.0 driver (<c>postgresql:</c>), speaking directly over
/// <see cref="TcpClient"/> and optional <see cref="SslStream"/> with zero external native or managed dependencies.
/// Implements connection string parsing, <c>SSLRequest</c> TLS upgrade, <c>AuthenticationOk</c> /
/// <c>CleartextPassword</c> / <c>MD5Password</c> / <c>SASL</c> (<c>SCRAM-SHA-256</c>) authentication,
/// <c>@name</c> to <c>$1</c> parameter rewriting, Extended Query protocol (<c>Parse</c>/<c>Bind</c>/
/// <c>Describe</c>/<c>Execute</c>/<c>Sync</c>), streaming row cursors, transactions and isolation levels,
/// Npgsql-compatible <c>ErrorResponse</c> formatting, and connection pooling.
/// </summary>
internal static class NativePostgreSql
{
    private const int ProtocolVersion3 = 196608; // 3.0 (0x00030000)
    private const int SslRequestCode = 80877103; // 0x04D2162F

    // PostgreSQL built-in type OIDs
    private const int OidBool = 16;
    private const int OidBytea = 17;
    private const int OidInt8 = 20;
    private const int OidInt2 = 21;
    private const int OidInt4 = 23;
    private const int OidOid = 26;
    private const int OidFloat4 = 700;
    private const int OidFloat8 = 701;
    private const int OidDate = 1082;
    private const int OidTimestamp = 1114;
    private const int OidTimestampTz = 1184;
    private const int OidNumeric = 1700;

    private static readonly ConcurrentDictionary<string, PgPool> Pools = new(StringComparer.Ordinal);

    internal enum PgSslMode
    {
        Disable,
        Allow,
        Prefer,
        Require,
        VerifyCA,
        VerifyFull
    }

    internal sealed class PgConfig
    {
        public string Host { get; init; } = "";
        public int Port { get; init; } = 5432;
        public string Database { get; init; } = "";
        public string Username { get; init; } = "";
        public string Password { get; init; } = "";
        public PgSslMode SslMode { get; init; } = PgSslMode.Prefer;
        public bool TrustServerCertificate { get; init; }
        public bool Pooling { get; init; } = true;
        public int MaxPoolSize { get; init; } = 100;
        public int TimeoutSeconds { get; init; } = 15;
        public int CommandTimeoutSeconds { get; init; } = 30;
        public bool IncludeErrorDetail { get; init; }
        public string ApplicationName { get; init; } = "";
        public string SearchPath { get; init; } = "";
        public string PoolKey { get; init; } = "";
    }

    internal static PgConfig ParseConnectionString(string rest)
    {
        string host = "";
        int port = 5432;
        string database = "";
        string username = "";
        string password = "";
        var sslMode = PgSslMode.Prefer;
        bool trustServerCertificate = false;
        bool pooling = true;
        int maxPoolSize = 100;
        int timeoutSeconds = 15;
        int commandTimeoutSeconds = 30;
        bool includeErrorDetail = false;
        string applicationName = "";
        string searchPath = "";

        var pairs = SplitConnectionString(rest);
        try
        {
            for (int i = 0; i < pairs.Count; i++)
            {
                var (key, val) = pairs[i];
                string norm = NormalizeKey(key);
                switch (norm)
                {
                    case "host":
                    case "server":
                        host = val;
                        break;
                    case "port":
                        if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)
                            throw Invalid($"invalid PostgreSQL connection string: invalid Port '{val}'");
                        break;
                    case "database":
                    case "db":
                        database = val;
                        break;
                    case "username":
                    case "userid":
                    case "user":
                    case "uid":
                        username = val;
                        break;
                    case "password":
                    case "pwd":
                        password = val;
                        break;
                    case "sslmode":
                        sslMode = ParseSslMode(val);
                        break;
                    case "trustservercertificate":
                        if (!bool.TryParse(val, out trustServerCertificate))
                            throw Invalid($"invalid PostgreSQL connection string: invalid Trust Server Certificate '{val}'");
                        break;
                    case "pooling":
                        if (!bool.TryParse(val, out pooling))
                            throw Invalid($"invalid PostgreSQL connection string: invalid Pooling '{val}'");
                        break;
                    case "maxpoolsize":
                    case "maximumpoolsize":
                        if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxPoolSize) || maxPoolSize < 1)
                            throw Invalid($"invalid PostgreSQL connection string: invalid Max Pool Size '{val}'");
                        break;
                    case "minpoolsize":
                    case "minimumpoolsize":
                        if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minPool) || minPool < 0)
                            throw Invalid($"invalid PostgreSQL connection string: invalid Min Pool Size '{val}'");
                        break;
                    case "timeout":
                    case "connectiontimeout":
                    case "connecttimeout":
                        if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out timeoutSeconds) || timeoutSeconds < 0)
                            throw Invalid($"invalid PostgreSQL connection string: invalid Timeout '{val}'");
                        break;
                    case "commandtimeout":
                        if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out commandTimeoutSeconds) || commandTimeoutSeconds < 0)
                            throw Invalid($"invalid PostgreSQL connection string: invalid Command Timeout '{val}'");
                        break;
                    case "includeerrordetail":
                        if (!bool.TryParse(val, out includeErrorDetail))
                            throw Invalid($"invalid PostgreSQL connection string: invalid Include Error Detail '{val}'");
                        break;
                    case "applicationname":
                        applicationName = val;
                        break;
                    case "searchpath":
                        searchPath = val;
                        break;
                    // Npgsql compatibility keywords accepted without altering wire behavior.
                    case "keepalive":
                    case "tcpkeepalive":
                    case "tcpkeepalivetime":
                    case "tcpkeepaliveinterval":
                    case "connectionidlelifetime":
                    case "connectionpruninginterval":
                    case "connectionlifetime":
                    case "enlist":
                    case "noresetonclose":
                    case "multiplexing":
                    case "maxautoprepare":
                    case "autoprepareminusages":
                    case "readbuffersize":
                    case "writebuffersize":
                    case "socketreceivebuffersize":
                    case "socketsendbuffersize":
                    case "encoding":
                    case "clientencoding":
                    case "timezone":
                    case "options":
                    case "persistsecurityinfo":
                    case "integratedsecurity":
                    case "checkcertificaterevocation":
                    case "rootcertificate":
                        break;
                    default:
                        throw Invalid($"invalid PostgreSQL connection string: Keyword not supported: '{key}'.");
                }
            }
        }
        finally
        {
            pairs.Free();
        }

        if (string.IsNullOrWhiteSpace(host))
            throw Invalid("a PostgreSQL connection string names its server, as Host=name does");

        if (string.IsNullOrWhiteSpace(username))
        {
            try { username = Environment.UserName; } catch { username = ""; }
            if (string.IsNullOrWhiteSpace(username)) username = "postgres";
        }
        if (string.IsNullOrWhiteSpace(database))
            database = username;

        string poolKey = $"{host}\0{port}\0{database}\0{username}\0{password}\0{(int)sslMode}\0{(trustServerCertificate ? "1" : "0")}\0{applicationName}\0{searchPath}\0{(includeErrorDetail ? "1" : "0")}";
        return new PgConfig
        {
            Host = host,
            Port = port,
            Database = database,
            Username = username,
            Password = password,
            SslMode = sslMode,
            TrustServerCertificate = trustServerCertificate,
            Pooling = pooling,
            MaxPoolSize = maxPoolSize,
            TimeoutSeconds = timeoutSeconds,
            CommandTimeoutSeconds = commandTimeoutSeconds,
            IncludeErrorDetail = includeErrorDetail,
            ApplicationName = applicationName,
            SearchPath = searchPath,
            PoolKey = poolKey
        };
    }

    internal static IWebLingoStreamingDatabaseConnection Open(PgConfig config, Action? onClose = null)
    {
        PgPool? pool = config.Pooling ? Pools.GetOrAdd(config.PoolKey, _ => new PgPool(config.MaxPoolSize)) : null;
        PgSession? session = pool?.TryAcquire();
        if (session is null)
        {
            session = PgSession.Connect(config);
        }
        return new PgConnection(config, session, pool, onClose);
    }

    internal static void ClearAllPools()
    {
        foreach (var kv in Pools)
        {
            kv.Value.Clear();
        }
        Pools.Clear();
    }

    private static PgSslMode ParseSslMode(string val)
    {
        return NormalizeKey(val) switch
        {
            "disable" => PgSslMode.Disable,
            "allow" => PgSslMode.Allow,
            "prefer" => PgSslMode.Prefer,
            "require" => PgSslMode.Require,
            "verifyca" => PgSslMode.VerifyCA,
            "verifyfull" => PgSslMode.VerifyFull,
            _ => throw Invalid($"invalid PostgreSQL connection string: unknown SSL Mode '{val}'")
        };
    }

    private static string NormalizeKey(string key)
    {
        var sb = new StringBuilder(key.Length);
        try
        {
            for (int i = 0; i < key.Length; i++)
            {
                char c = key[i];
                if (c != ' ' && c != '\t' && c != '_') sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }
        finally
        {
            sb.Free();
        }
    }

    private static List<(string Key, string Value)> SplitConnectionString(string input)
    {
        var result = new List<(string Key, string Value)>();
        int i = 0;
        int len = input.Length;
        while (i < len)
        {
            while (i < len && (input[i] == ';' || char.IsWhiteSpace(input[i]))) i++;
            if (i >= len) break;

            int keyStart = i;
            while (i < len && input[i] != '=' && input[i] != ';') i++;
            if (i >= len || input[i] != '=')
            {
                string bad = input[keyStart..i].Trim();
                throw Invalid($"invalid PostgreSQL connection string: missing '=' in '{bad}'");
            }
            string key = input[keyStart..i].Trim();
            if (key.Length == 0)
                throw Invalid("invalid PostgreSQL connection string: empty keyword");

            i++; // skip '='
            while (i < len && char.IsWhiteSpace(input[i]) && input[i] != ';') i++;

            string val;
            if (i < len && (input[i] == '"' || input[i] == '\''))
            {
                char quote = input[i++];
                var sb = new StringBuilder();
                try
                {
                    while (i < len)
                    {
                        if (input[i] == quote)
                        {
                            if (i + 1 < len && input[i + 1] == quote)
                            {
                                sb.Append(quote);
                                i += 2;
                                continue;
                            }
                            i++;
                            break;
                        }
                        sb.Append(input[i++]);
                    }
                    val = sb.ToString();
                }
                finally
                {
                    sb.Free();
                }
                while (i < len && input[i] != ';') i++;
            }
            else
            {
                int valStart = i;
                while (i < len && input[i] != ';') i++;
                val = input[valStart..i].Trim();
            }

            if (i < len && input[i] == ';') i++;
            result.Add((key, val));
        }
        return result;
    }

    internal static List<string> SplitStatements(string sql)
    {
        var statements = new List<string>();
        int start = 0;
        int i = 0;
        int len = sql.Length;
        bool hasCode = false;

        while (i < len)
        {
            char c = sql[i];

            // Single-line comment -- ... \n
            if (c == '-' && i + 1 < len && sql[i + 1] == '-')
            {
                i += 2;
                while (i < len && sql[i] != '\n') i++;
                continue;
            }

            // Nested block comment /* ... */
            if (c == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                i = SkipBlockComment(sql, i);
                continue;
            }

            // Single-quoted string (with E'...' escape awareness)
            if (c == '\'')
            {
                hasCode = true;
                bool escapeString = IsEscapeStringPrefix(sql, i);
                i = SkipSingleQuoted(sql, i, escapeString);
                continue;
            }

            // Double-quoted identifier
            if (c == '"')
            {
                hasCode = true;
                i = SkipDoubleQuoted(sql, i);
                continue;
            }

            // Dollar-quoted string $$...$$ or $tag$...$tag$
            if (c == '$' && TryMatchDollarTag(sql, i, out int tagEnd))
            {
                hasCode = true;
                i = SkipDollarQuoted(sql, i, tagEnd);
                continue;
            }

            if (c == ';')
            {
                if (hasCode)
                {
                    string chunk = sql[start..i];
                    if (!string.IsNullOrWhiteSpace(chunk)) statements.Add(chunk);
                }
                i++;
                start = i;
                hasCode = false;
                continue;
            }

            if (!char.IsWhiteSpace(c)) hasCode = true;
            i++;
        }

        if (hasCode)
        {
            string tail = sql[start..];
            if (!string.IsNullOrWhiteSpace(tail)) statements.Add(tail);
        }

        return statements;
    }

    internal static (string Sql, List<object?> Parameters) RewriteParameters(
        string sql, IReadOnlyList<KeyValuePair<string, object?>> values)
    {
        var bound = new List<object?>();
        if (values.Count == 0) return (sql, bound);

        var assigned = new Dictionary<string, int>(StringComparer.Ordinal);
        var sb = new StringBuilder(sql.Length + 16);
        try
        {
            int i = 0;
            int len = sql.Length;
            while (i < len)
            {
                char c = sql[i];

                // Single-line comment
                if (c == '-' && i + 1 < len && sql[i + 1] == '-')
                {
                    int start = i;
                    i += 2;
                    while (i < len && sql[i] != '\n') i++;
                    sb.Append(sql, start, i - start);
                    continue;
                }

                // Nested block comment
                if (c == '/' && i + 1 < len && sql[i + 1] == '*')
                {
                    int start = i;
                    i = SkipBlockComment(sql, i);
                    sb.Append(sql, start, i - start);
                    continue;
                }

                // Single-quoted literal
                if (c == '\'')
                {
                    int start = i;
                    bool escapeString = IsEscapeStringPrefix(sql, i);
                    i = SkipSingleQuoted(sql, i, escapeString);
                    sb.Append(sql, start, i - start);
                    continue;
                }

                // Double-quoted identifier
                if (c == '"')
                {
                    int start = i;
                    i = SkipDoubleQuoted(sql, i);
                    sb.Append(sql, start, i - start);
                    continue;
                }

                // Dollar-quoted literal
                if (c == '$' && TryMatchDollarTag(sql, i, out int tagEnd))
                {
                    int start = i;
                    i = SkipDollarQuoted(sql, i, tagEnd);
                    sb.Append(sql, start, i - start);
                    continue;
                }

                // PostgreSQL type cast ::
                if (c == ':' && i + 1 < len && sql[i + 1] == ':')
                {
                    sb.Append("::");
                    i += 2;
                    continue;
                }

                // Named parameter @name
                if (c == '@' && i + 1 < len && IsParamStart(sql[i + 1]) && (i == 0 || !IsIdentOrAt(sql[i - 1])))
                {
                    int nameStart = i + 1;
                    int j = nameStart + 1;
                    while (j < len && IsParamPart(sql[j])) j++;
                    string name = sql[nameStart..j];

                    if (TryFindParameter(values, name, out string canonical, out object? paramVal))
                    {
                        if (!assigned.TryGetValue(canonical, out int idx))
                        {
                            bound.Add(paramVal);
                            idx = bound.Count;
                            assigned[canonical] = idx;
                        }
                        sb.Append('$');
                        sb.Append(idx.ToString(CultureInfo.InvariantCulture));
                        i = j;
                        continue;
                    }
                }

                sb.Append(c);
                i++;
            }

            return (sb.ToString(), bound);
        }
        finally
        {
            assigned.Free();
            sb.Free();
        }
    }

    private static bool TryFindParameter(
        IReadOnlyList<KeyValuePair<string, object?>> values, string name, out string canonical, out object? value)
    {
        for (int i = 0; i < values.Count; i++)
        {
            if (string.Equals(values[i].Key, name, StringComparison.Ordinal))
            {
                canonical = values[i].Key;
                value = values[i].Value;
                return true;
            }
        }
        for (int i = 0; i < values.Count; i++)
        {
            if (string.Equals(values[i].Key, name, StringComparison.OrdinalIgnoreCase))
            {
                canonical = values[i].Key;
                value = values[i].Value;
                return true;
            }
        }
        canonical = "";
        value = null;
        return false;
    }

    private static bool IsParamStart(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_';

    private static bool IsParamPart(char c) => IsParamStart(c) || (c >= '0' && c <= '9');

    private static bool IsIdentOrAt(char c) => IsParamPart(c) || c == '@' || c == '$';

    private static bool IsEscapeStringPrefix(string sql, int quotePos)
    {
        if (quotePos <= 0) return false;
        char prev = sql[quotePos - 1];
        if (prev != 'E' && prev != 'e') return false;
        return quotePos == 1 || !IsParamPart(sql[quotePos - 2]);
    }

    private static int SkipSingleQuoted(string sql, int pos, bool escapeString)
    {
        int i = pos + 1;
        int len = sql.Length;
        while (i < len)
        {
            char c = sql[i];
            if (escapeString && c == '\\')
            {
                i += 2;
                continue;
            }
            if (c == '\'')
            {
                if (i + 1 < len && sql[i + 1] == '\'')
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        return len;
    }

    private static int SkipDoubleQuoted(string sql, int pos)
    {
        int i = pos + 1;
        int len = sql.Length;
        while (i < len)
        {
            if (sql[i] == '"')
            {
                if (i + 1 < len && sql[i + 1] == '"')
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        return len;
    }

    private static int SkipBlockComment(string sql, int pos)
    {
        int i = pos + 2;
        int len = sql.Length;
        int depth = 1;
        while (i < len && depth > 0)
        {
            if (sql[i] == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                depth++;
                i += 2;
            }
            else if (sql[i] == '*' && i + 1 < len && sql[i + 1] == '/')
            {
                depth--;
                i += 2;
            }
            else
            {
                i++;
            }
        }
        return i;
    }

    private static bool TryMatchDollarTag(string sql, int pos, out int tagEnd)
    {
        tagEnd = -1;
        int len = sql.Length;
        if (pos + 1 >= len) return false;
        if (sql[pos + 1] == '$')
        {
            tagEnd = pos + 2;
            return true;
        }
        if (!IsParamStart(sql[pos + 1])) return false;
        int j = pos + 2;
        while (j < len && IsParamPart(sql[j])) j++;
        if (j < len && sql[j] == '$')
        {
            tagEnd = j + 1;
            return true;
        }
        return false;
    }

    private static int SkipDollarQuoted(string sql, int tagStart, int tagEnd)
    {
        int tagLen = tagEnd - tagStart;
        int i = tagEnd;
        int len = sql.Length;
        while (i <= len - tagLen)
        {
            if (sql[i] == '$' && string.CompareOrdinal(sql, i, sql, tagStart, tagLen) == 0)
            {
                return i + tagLen;
            }
            i++;
        }
        return len;
    }

    private static string? EncodeParameter(object? value)
    {
        return value switch
        {
            null => null,
            bool b => b ? "true" : "false",
            long l => l.ToString(CultureInfo.InvariantCulture),
            int n => n.ToString(CultureInfo.InvariantCulture),
            short s => s.ToString(CultureInfo.InvariantCulture),
            byte b => b.ToString(CultureInfo.InvariantCulture),
            double d => double.IsNaN(d) ? "NaN"
                : double.IsPositiveInfinity(d) ? "Infinity"
                : double.IsNegativeInfinity(d) ? "-Infinity"
                : d.ToString(CultureInfo.InvariantCulture),
            float f => float.IsNaN(f) ? "NaN"
                : float.IsPositiveInfinity(f) ? "Infinity"
                : float.IsNegativeInfinity(f) ? "-Infinity"
                : f.ToString(CultureInfo.InvariantCulture),
            decimal m => m.ToString(CultureInfo.InvariantCulture),
            string s => s,
            byte[] bytes => EncodeByteaHex(bytes),
            DateTimeOffset dto => dto.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
        };
    }

    private static string EncodeByteaHex(byte[] bytes)
    {
        const string hex = "0123456789abcdef";
        var chars = new char[2 + bytes.Length * 2];
        chars[0] = '\\';
        chars[1] = 'x';
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            chars[2 + i * 2] = hex[b >> 4];
            chars[3 + i * 2] = hex[b & 0xF];
        }
        return new string(chars);
    }

    private static object? DecodeValue(int typeOid, byte[] data, int offset, int length)
    {
        string text = Encoding.UTF8.GetString(data, offset, length);
        switch (typeOid)
        {
            case OidBool:
                return text.Length > 0 && (text[0] == 't' || text[0] == 'T' || text[0] == '1');
            case OidBytea:
                return DecodeBytea(text);
            case OidInt2:
            case OidInt4:
            case OidInt8:
            case OidOid:
                return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l) ? l : text;
            case OidFloat4:
            case OidFloat8:
                if (text.Equals("NaN", StringComparison.OrdinalIgnoreCase)) return double.NaN;
                if (text.Equals("Infinity", StringComparison.OrdinalIgnoreCase)) return double.PositiveInfinity;
                if (text.Equals("-Infinity", StringComparison.OrdinalIgnoreCase)) return double.NegativeInfinity;
                return double.TryParse(text, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out double d) ? d : text;
            case OidNumeric:
                return decimal.TryParse(text, NumberStyles.Number | NumberStyles.Float, CultureInfo.InvariantCulture, out decimal m) ? m : text;
            case OidDate:
                return ParsePgDate(text);
            case OidTimestamp:
                return ParsePgTimestamp(text);
            case OidTimestampTz:
                return ParsePgTimestampTz(text);
            default:
                return text;
        }
    }

    private static byte[] DecodeBytea(string text)
    {
        if (text.Length >= 2 && text[0] == '\\' && (text[1] == 'x' || text[1] == 'X'))
        {
            int hexLen = text.Length - 2;
            var result = new byte[hexLen / 2];
            for (int i = 0; i < result.Length; i++)
            {
                int hi = HexDigit(text[2 + i * 2]);
                int lo = HexDigit(text[3 + i * 2]);
                result[i] = (byte)((hi << 4) | lo);
            }
            return result;
        }

        // Legacy PostgreSQL bytea escape format
        var list = new List<byte>(text.Length);
        try
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length)
                {
                    if (text[i + 1] == '\\')
                    {
                        list.Add((byte)'\\');
                        i++;
                        continue;
                    }
                    if (i + 3 < text.Length
                        && text[i + 1] is >= '0' and <= '7'
                        && text[i + 2] is >= '0' and <= '7'
                        && text[i + 3] is >= '0' and <= '7')
                    {
                        int val = ((text[i + 1] - '0') << 6) | ((text[i + 2] - '0') << 3) | (text[i + 3] - '0');
                        list.Add((byte)val);
                        i += 3;
                        continue;
                    }
                }
                list.Add((byte)text[i]);
            }
            return list.ToArray();
        }
        finally
        {
            list.Free();
        }
    }

    private static int HexDigit(char c)
    {
        if (c is >= '0' and <= '9') return c - '0';
        if (c is >= 'a' and <= 'f') return c - 'a' + 10;
        if (c is >= 'A' and <= 'F') return c - 'A' + 10;
        return 0;
    }

    private static object ParsePgDate(string text)
    {
        if (TryParseDatePart(text, 0, out int year, out int month, out int day, out _))
        {
            var dt = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Local);
            return new DateTimeOffset(dt);
        }
        return text;
    }

    private static object ParsePgTimestamp(string text)
    {
        if (TryParseDateTimeComponents(text, out int year, out int month, out int day,
                out int hour, out int minute, out int second, out long ticks, out _))
        {
            var dt = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local).AddTicks(ticks);
            return new DateTimeOffset(dt);
        }
        return text;
    }

    private static object ParsePgTimestampTz(string text)
    {
        if (!TryParseDateTimeComponents(text, out int year, out int month, out int day,
                out int hour, out int minute, out int second, out long ticks, out int pos))
        {
            return text;
        }

        TimeSpan offset = TimeSpan.Zero;
        if (pos < text.Length)
        {
            char tz = text[pos];
            if (tz == 'Z' || tz == 'z')
            {
                offset = TimeSpan.Zero;
            }
            else if (tz == '+' || tz == '-')
            {
                int sign = tz == '-' ? -1 : 1;
                pos++;
                if (!TryReadDigits(text, ref pos, 2, out int oh)) return text;
                int om = 0;
                int os = 0;
                if (pos < text.Length && text[pos] == ':') pos++;
                if (pos + 1 < text.Length && char.IsAsciiDigit(text[pos]))
                {
                    TryReadDigits(text, ref pos, 2, out om);
                    if (pos < text.Length && text[pos] == ':') pos++;
                    if (pos + 1 < text.Length && char.IsAsciiDigit(text[pos]))
                        TryReadDigits(text, ref pos, 2, out os);
                }
                offset = new TimeSpan(oh * sign, om * sign, os * sign);
            }
        }

        var dt = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified).AddTicks(ticks);
        return new DateTimeOffset(dt, offset).ToUniversalTime();
    }

    private static bool TryParseDatePart(string text, int start, out int year, out int month, out int day, out int endPos)
    {
        year = month = day = 0;
        endPos = start;
        int pos = start;
        if (!TryReadDigits(text, ref pos, 4, out year)) return false;
        if (pos >= text.Length || text[pos++] != '-') return false;
        if (!TryReadDigits(text, ref pos, 2, out month)) return false;
        if (pos >= text.Length || text[pos++] != '-') return false;
        if (!TryReadDigits(text, ref pos, 2, out day)) return false;
        endPos = pos;
        return year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day is >= 1 and <= 31;
    }

    private static bool TryParseDateTimeComponents(
        string text, out int year, out int month, out int day,
        out int hour, out int minute, out int second, out long fracTicks, out int endPos)
    {
        hour = minute = second = 0;
        fracTicks = 0;
        if (!TryParseDatePart(text, 0, out year, out month, out day, out int pos))
        {
            endPos = 0;
            return false;
        }
        if (pos < text.Length && (text[pos] == ' ' || text[pos] == 'T' || text[pos] == 't'))
        {
            pos++;
            if (!TryReadDigits(text, ref pos, 2, out hour)) { endPos = pos; return false; }
            if (pos >= text.Length || text[pos++] != ':') { endPos = pos; return false; }
            if (!TryReadDigits(text, ref pos, 2, out minute)) { endPos = pos; return false; }
            if (pos < text.Length && text[pos] == ':')
            {
                pos++;
                if (!TryReadDigits(text, ref pos, 2, out second)) { endPos = pos; return false; }
            }
            if (pos < text.Length && text[pos] == '.')
            {
                pos++;
                long scale = 1_000_000L; // 10^6 ticks per tenth of a second (7 digits = 100ns ticks)
                while (pos < text.Length && char.IsAsciiDigit(text[pos]))
                {
                    if (scale >= 1)
                    {
                        fracTicks += (text[pos] - '0') * scale;
                        scale /= 10;
                    }
                    pos++;
                }
            }
        }
        endPos = pos;
        return true;
    }

    private static bool TryReadDigits(string text, ref int pos, int count, out int value)
    {
        value = 0;
        if (pos + count > text.Length) return false;
        for (int i = 0; i < count; i++)
        {
            char c = text[pos + i];
            if (c < '0' || c > '9') return false;
            value = value * 10 + (c - '0');
        }
        pos += count;
        return true;
    }

    private static long ParseCommandCompleteRowCount(string tag)
    {
        // PostgreSQL tags carrying affected row counts:
        // "INSERT <oid> <rows>", "DELETE <rows>", "UPDATE <rows>", "MERGE <rows>", "COPY <rows>"
        int firstSpace = tag.IndexOf(' ');
        if (firstSpace <= 0) return 0;
        string cmd = tag[..firstSpace];
        if (!cmd.Equals("INSERT", StringComparison.OrdinalIgnoreCase)
            && !cmd.Equals("UPDATE", StringComparison.OrdinalIgnoreCase)
            && !cmd.Equals("DELETE", StringComparison.OrdinalIgnoreCase)
            && !cmd.Equals("MERGE", StringComparison.OrdinalIgnoreCase)
            && !cmd.Equals("COPY", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }
        int lastSpace = tag.LastIndexOf(' ');
        if (lastSpace < 0 || lastSpace + 1 >= tag.Length) return 0;
        return long.TryParse(tag[(lastSpace + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out long count)
            ? Math.Max(0L, count)
            : 0L;
    }

    private static string FormatErrorResponse(byte[] payload, int length, bool includeErrorDetail)
    {
        string code = "";
        string message = "";
        string position = "";
        string detail = "";

        int pos = 0;
        while (pos < length)
        {
            byte fieldType = payload[pos++];
            if (fieldType == 0) break;
            string fieldVal = ReadCString(payload, ref pos, length);
            switch (fieldType)
            {
                case (byte)'C': code = fieldVal; break;
                case (byte)'M': message = fieldVal; break;
                case (byte)'P': position = fieldVal; break;
                case (byte)'D': detail = fieldVal; break;
            }
        }

        var sb = new StringBuilder();
        try
        {
            if (code.Length > 0) sb.Append(code).Append(": ");
            sb.Append(message);
            if (position.Length > 0) sb.Append("\n\nPOSITION: ").Append(position);
            if (includeErrorDetail && detail.Length > 0) sb.Append("\n\nDETAIL: ").Append(detail);
            return sb.ToString();
        }
        finally
        {
            sb.Free();
        }
    }

    private static string ReadCString(byte[] buf, ref int pos, int end)
    {
        int start = pos;
        while (pos < end && buf[pos] != 0) pos++;
        string s = Encoding.UTF8.GetString(buf, start, pos - start);
        if (pos < end && buf[pos] == 0) pos++;
        return s;
    }

    private static WebLingoDatabaseException Invalid(string message) => new(WebLingoDatabaseErrorKind.Invalid, message);

    private static WebLingoDatabaseException Failed(string message) => new(WebLingoDatabaseErrorKind.Failed, message);

    /// <summary>Pure-C# RFC 1321 MD5 helper (lowercase 32-char hex) for <c>AuthenticationMD5Password</c>.</summary>
    internal static string ComputeMd5Hex(byte[] input)
    {
        uint[] k =
        {
            0xd76aa478U, 0xe8c7b756U, 0x242070dbU, 0xc1bdceeeU, 0xf57c0fafU, 0x4787c62aU, 0xa8304613U, 0xfd469501U,
            0x698098d8U, 0x8b44f7afU, 0xffff5bb1U, 0x895cd7beU, 0x6b901122U, 0xfd987193U, 0xa679438eU, 0x49b40821U,
            0xf61e2562U, 0xc040b340U, 0x265e5a51U, 0xe9b6c7aaU, 0xd62f105dU, 0x02441453U, 0xd8a1e681U, 0xe7d3fbc8U,
            0x21e1cde6U, 0xc33707d6U, 0xf4d50d87U, 0x455a14edU, 0xa9e3e905U, 0xfcefa3f8U, 0x676f02d9U, 0x8d2a4c8aU,
            0xfffa3942U, 0x8771f681U, 0x6d9d6122U, 0xfde5380cU, 0xa4beea44U, 0x4bdecfa9U, 0xf6bb4b60U, 0xbebfbc70U,
            0x289b7ec6U, 0xeaa127faU, 0xd4ef3085U, 0x04881d05U, 0xd9d4d039U, 0xe6db99e5U, 0x1fa27cf8U, 0xc4ac5665U,
            0xf4292244U, 0x432aff97U, 0xab9423a7U, 0xfc93a039U, 0x655b59c3U, 0x8f0ccc92U, 0xffeff47dU, 0x85845dd1U,
            0x6fa87e4fU, 0xfe2ce6e0U, 0xa3014314U, 0x4e0811a1U, 0xf7537e82U, 0xbd3af235U, 0x2ad7d2bbU, 0xeb86d391U
        };
        int[] s =
        {
            7, 12, 17, 22,  7, 12, 17, 22,  7, 12, 17, 22,  7, 12, 17, 22,
            5,  9, 14, 20,  5,  9, 14, 20,  5,  9, 14, 20,  5,  9, 14, 20,
            4, 11, 16, 23,  4, 11, 16, 23,  4, 11, 16, 23,  4, 11, 16, 23,
            6, 10, 15, 21,  6, 10, 15, 21,  6, 10, 15, 21,  6, 10, 15, 21
        };

        int origLen = input.Length;
        int paddedLen = ((origLen + 8) / 64 + 1) * 64;
        var msg = new byte[paddedLen];
        Buffer.BlockCopy(input, 0, msg, 0, origLen);
        msg[origLen] = 0x80;
        ulong bitLen = (ulong)origLen * 8UL;
        for (int b = 0; b < 8; b++) msg[paddedLen - 8 + b] = (byte)(bitLen >> (8 * b));

        uint a0 = 0x67452301U;
        uint b0 = 0xefcdab89U;
        uint c0 = 0x98badcfeU;
        uint d0 = 0x10325476U;
        var m = new uint[16];

        for (int chunk = 0; chunk < paddedLen; chunk += 64)
        {
            for (int j = 0; j < 16; j++)
            {
                int o = chunk + j * 4;
                m[j] = (uint)msg[o] | ((uint)msg[o + 1] << 8) | ((uint)msg[o + 2] << 16) | ((uint)msg[o + 3] << 24);
            }
            uint a = a0, b = b0, c = c0, d = d0;
            for (int i = 0; i < 64; i++)
            {
                uint f, g;
                if (i < 16) { f = (b & c) | (~b & d); g = (uint)i; }
                else if (i < 32) { f = (d & b) | (~d & c); g = (uint)((5 * i + 1) & 15); }
                else if (i < 48) { f = b ^ c ^ d; g = (uint)((3 * i + 5) & 15); }
                else { f = c ^ (b | ~d); g = (uint)((7 * i) & 15); }

                uint tmp = d;
                d = c;
                c = b;
                uint x = a + f + k[i] + m[g];
                int shift = s[i];
                b = b + ((x << shift) | (x >> (32 - shift)));
                a = tmp;
            }
            a0 += a; b0 += b; c0 += c; d0 += d;
        }

        const string hex = "0123456789abcdef";
        var chars = new char[32];
        uint[] words = { a0, b0, c0, d0 };
        for (int w = 0; w < 4; w++)
        {
            uint val = words[w];
            for (int b = 0; b < 4; b++)
            {
                byte bt = (byte)(val >> (8 * b));
                chars[(w * 4 + b) * 2] = hex[bt >> 4];
                chars[(w * 4 + b) * 2 + 1] = hex[bt & 0xF];
            }
        }
        return new string(chars);
    }

    private sealed class PgPool(int maxSize)
    {
        private readonly ConcurrentQueue<PgSession> _idle = new();
        private int _idleCount;

        public PgSession? TryAcquire()
        {
            while (_idle.TryDequeue(out var session))
            {
                Interlocked.Decrement(ref _idleCount);
                if (!session.IsBroken && session.TxStatus == (byte)'I' && session.IsAlive())
                    return session;
                session.Close();
            }
            return null;
        }

        public bool TryReturn(PgSession session)
        {
            if (session.IsBroken || session.TxStatus != (byte)'I') return false;
            if (Interlocked.Increment(ref _idleCount) > maxSize)
            {
                Interlocked.Decrement(ref _idleCount);
                return false;
            }
            _idle.Enqueue(session);
            return true;
        }

        public void Clear()
        {
            while (_idle.TryDequeue(out var session))
            {
                Interlocked.Decrement(ref _idleCount);
                session.Close();
            }
        }
    }

    private sealed class PgSession
    {
        private readonly PgConfig _config;
        private readonly TcpClient _tcp;
        private Stream _stream;
        private byte[] _writeBuf = new byte[4096];
        private int _writeLen;
        private readonly byte[] _readBuf = new byte[16384];
        private int _readPos;
        private int _readLen;
        private byte[] _msgPayload = new byte[4096];

        public string ServerVersion { get; private set; } = "";
        public byte TxStatus { get; private set; } = (byte)'I';
        public bool IsBroken { get; private set; }

        private PgSession(PgConfig config, TcpClient tcp, Stream stream)
        {
            _config = config;
            _tcp = tcp;
            _stream = stream;
        }

        public static PgSession Connect(PgConfig config)
        {
            Socket socket;
            try
            {
                int timeoutSec = config.TimeoutSeconds <= 0 ? 30 : config.TimeoutSeconds;
                socket = ConnectWithin(config.Host, config.Port, TimeSpan.FromSeconds(timeoutSec));
            }
            catch (Exception ex) when (ex is SocketException or TimeoutException)
            {
                string why = ex is TimeoutException ? "the server did not answer in time" : ex.Message.TrimEnd('.');
                throw Failed($"the database cannot be opened: {why}");
            }

            var tcp = new TcpClient { Client = socket };
            tcp.NoDelay = true;
            int ioTimeoutMs = config.TimeoutSeconds <= 0 ? 0 : (int)Math.Min((long)config.TimeoutSeconds * 1000L, int.MaxValue);
            tcp.ReceiveTimeout = ioTimeoutMs;
            tcp.SendTimeout = ioTimeoutMs;

            var session = new PgSession(config, tcp, tcp.GetStream());
            try
            {
                session.NegotiateSsl();
                session.StartupAndAuthenticate();
                session.ApplyTimeout(null);
                return session;
            }
            catch (WebLingoDatabaseException)
            {
                session.Close();
                throw;
            }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or EndOfStreamException)
            {
                session.Close();
                throw Failed($"the database cannot be opened: {ex.Message.TrimEnd('.')}");
            }
        }

        private static Socket ConnectWithin(string host, int port, TimeSpan timeout)
        {
            long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
            IPAddress[] addresses = IPAddress.TryParse(host, out var given) && given is not null
                ? [given]
                : Dns.GetHostAddresses(host);
            Exception failure = new SocketException((int)SocketError.HostNotFound);

            for (int a = 0; a < addresses.Length; a++)
            {
                var address = addresses[a];
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { Blocking = false };
                try
                {
                    try
                    {
                        socket.Connect(address, port);
                    }
                    catch (SocketException ex) when (ex.SocketErrorCode is SocketError.WouldBlock or SocketError.InProgress)
                    {
                        var writable = new List<Socket>(1) { socket };
                        var failed = new List<Socket>(1) { socket };
                        try
                        {
                            long left = Math.Max(0, deadline - Environment.TickCount64);
                            Socket.Select(null, writable, failed, (int)Math.Min(left * 1000, int.MaxValue));
                            if (writable.Count == 0 && failed.Count == 0) throw new TimeoutException();
                            var err = (SocketError)(int)socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Error)!;
                            if (err != SocketError.Success) throw new SocketException((int)err);
                        }
                        finally
                        {
                            writable.Free();
                            failed.Free();
                        }
                    }
                    socket.Blocking = true;
                    return socket;
                }
                catch (Exception ex) when (ex is SocketException or TimeoutException)
                {
                    socket.Dispose();
                    if (ex is TimeoutException || Environment.TickCount64 >= deadline) throw new TimeoutException();
                    failure = ex;
                }
            }
            throw failure;
        }

        private void NegotiateSsl()
        {
            if (_config.SslMode == PgSslMode.Disable) return;

            var req = new byte[8];
            BinaryPrimitives.WriteInt32BigEndian(req.AsSpan(0, 4), 8);
            BinaryPrimitives.WriteInt32BigEndian(req.AsSpan(4, 4), SslRequestCode);
            _stream.Write(req, 0, 8);
            _stream.Flush();

            int b = _stream.ReadByte();
            if (b == 'S')
            {
                var ssl = new SslStream(_stream, leaveInnerStreamOpen: false);
                var mode = _config.SslMode;
                bool trust = _config.TrustServerCertificate;
                var options = new SslClientAuthenticationOptions
                {
                    TargetHost = _config.Host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    RemoteCertificateValidationCallback = (_, _, _, errors) =>
                    {
                        if (trust || mode is PgSslMode.Allow or PgSslMode.Prefer or PgSslMode.Require) return true;
                        if (mode == PgSslMode.VerifyCA)
                            return (errors & ~SslPolicyErrors.RemoteCertificateNameMismatch) == SslPolicyErrors.None;
                        return errors == SslPolicyErrors.None;
                    }
                };
                try
                {
                    ssl.AuthenticateAsClient(options);
                }
                catch
                {
                    ssl.Dispose();
                    throw;
                }
                _stream = ssl;
            }
            else if (b == 'N')
            {
                if (_config.SslMode is PgSslMode.Require or PgSslMode.VerifyCA or PgSslMode.VerifyFull)
                {
                    throw Failed("the database cannot be opened: the PostgreSQL server does not support SSL");
                }
            }
            else
            {
                throw Failed("the database cannot be opened: unexpected response to PostgreSQL SSLRequest");
            }
        }

        private void StartupAndAuthenticate()
        {
            // StartupMessage has no type byte: int32 length, int32 protocolVersion, key/value cstrings, 0x00.
            _writeLen = 0;
            WriteInt32(0); // placeholder for length
            WriteInt32(ProtocolVersion3);
            WriteCString("user"); WriteCString(_config.Username);
            if (_config.Database.Length > 0) { WriteCString("database"); WriteCString(_config.Database); }
            WriteCString("client_encoding"); WriteCString("UTF8");
            WriteCString("DateStyle"); WriteCString("ISO, MDY");
            if (_config.ApplicationName.Length > 0) { WriteCString("application_name"); WriteCString(_config.ApplicationName); }
            if (_config.SearchPath.Length > 0) { WriteCString("search_path"); WriteCString(_config.SearchPath); }
            WriteByte(0);
            BinaryPrimitives.WriteInt32BigEndian(_writeBuf.AsSpan(0, 4), _writeLen);
            Flush();

            string? scramClientNonce = null;
            string? scramClientFirstBare = null;
            byte[]? scramExpectedServerSig = null;

            while (true)
            {
                ReadMessage(out byte msgType, out byte[] payload, out int payloadLen);
                switch (msgType)
                {
                    case (byte)'R':
                    {
                        if (payloadLen < 4) throw Failed("the database cannot be opened: truncated authentication message");
                        int authType = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(0, 4));
                        switch (authType)
                        {
                            case 0: // AuthenticationOk
                                break;
                            case 3: // AuthenticationCleartextPassword
                            {
                                int start = BeginMessage((byte)'p');
                                WriteCString(_config.Password);
                                EndMessage(start);
                                Flush();
                                break;
                            }
                            case 5: // AuthenticationMD5Password
                            {
                                if (payloadLen < 8) throw Failed("the database cannot be opened: truncated MD5 salt");
                                byte[] innerBytes = Encoding.UTF8.GetBytes(_config.Password + _config.Username);
                                string innerHex = ComputeMd5Hex(innerBytes);
                                var outerBytes = new byte[32 + 4];
                                Encoding.ASCII.GetBytes(innerHex, 0, 32, outerBytes, 0);
                                outerBytes[32] = payload[4];
                                outerBytes[33] = payload[5];
                                outerBytes[34] = payload[6];
                                outerBytes[35] = payload[7];
                                string md5Password = "md5" + ComputeMd5Hex(outerBytes);
                                int start = BeginMessage((byte)'p');
                                WriteCString(md5Password);
                                EndMessage(start);
                                Flush();
                                break;
                            }
                            case 10: // AuthenticationSASL
                            {
                                int pos = 4;
                                bool hasScramSha256 = false;
                                while (pos < payloadLen)
                                {
                                    string mech = ReadCString(payload, ref pos, payloadLen);
                                    if (mech.Length == 0) break;
                                    if (mech == "SCRAM-SHA-256") hasScramSha256 = true;
                                }
                                if (!hasScramSha256)
                                    throw Failed("the database cannot be opened: PostgreSQL server did not offer SCRAM-SHA-256");

                                scramClientNonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
                                scramClientFirstBare = "n=,r=" + scramClientNonce;
                                byte[] clientFirstBytes = Encoding.UTF8.GetBytes("n,," + scramClientFirstBare);

                                int start = BeginMessage((byte)'p');
                                WriteCString("SCRAM-SHA-256");
                                WriteInt32(clientFirstBytes.Length);
                                WriteBytes(clientFirstBytes);
                                EndMessage(start);
                                Flush();
                                break;
                            }
                            case 11: // AuthenticationSASLContinue
                            {
                                if (scramClientNonce is null || scramClientFirstBare is null)
                                    throw Failed("the database cannot be opened: unexpected SCRAM continue message");

                                string serverFirst = Encoding.UTF8.GetString(payload, 4, payloadLen - 4);
                                ParseScramServerFirst(serverFirst, out string combinedNonce, out byte[] salt, out int iterations);
                                if (!combinedNonce.StartsWith(scramClientNonce, StringComparison.Ordinal)
                                    || combinedNonce.Length <= scramClientNonce.Length)
                                {
                                    throw Failed("the database cannot be opened: invalid SCRAM-SHA-256 server nonce");
                                }

                                byte[] pwBytes = Encoding.UTF8.GetBytes(_config.Password);
                                byte[] saltedPassword = Rfc2898DeriveBytes.Pbkdf2(pwBytes, salt, iterations, HashAlgorithmName.SHA256, 32);
                                byte[] clientKey = HMACSHA256.HashData(saltedPassword, Encoding.ASCII.GetBytes("Client Key"));
                                byte[] storedKey = SHA256.HashData(clientKey);
                                string clientFinalNoProof = "c=biws,r=" + combinedNonce;
                                string authMessage = scramClientFirstBare + "," + serverFirst + "," + clientFinalNoProof;
                                byte[] authMessageBytes = Encoding.UTF8.GetBytes(authMessage);
                                byte[] clientSig = HMACSHA256.HashData(storedKey, authMessageBytes);
                                var clientProof = new byte[32];
                                for (int k = 0; k < 32; k++) clientProof[k] = (byte)(clientKey[k] ^ clientSig[k]);

                                byte[] serverKey = HMACSHA256.HashData(saltedPassword, Encoding.ASCII.GetBytes("Server Key"));
                                scramExpectedServerSig = HMACSHA256.HashData(serverKey, authMessageBytes);

                                string clientFinal = clientFinalNoProof + ",p=" + Convert.ToBase64String(clientProof);
                                byte[] clientFinalBytes = Encoding.UTF8.GetBytes(clientFinal);
                                int start = BeginMessage((byte)'p');
                                WriteBytes(clientFinalBytes);
                                EndMessage(start);
                                Flush();
                                break;
                            }
                            case 12: // AuthenticationSASLFinal
                            {
                                string serverFinal = Encoding.UTF8.GetString(payload, 4, payloadLen - 4);
                                byte[]? serverSig = ParseScramServerFinal(serverFinal, out string? scramErr);
                                if (scramErr is not null)
                                    throw Failed($"the database cannot be opened: SCRAM-SHA-256 failed ({scramErr})");
                                if (serverSig is null || scramExpectedServerSig is null
                                    || !CryptographicOperations.FixedTimeEquals(serverSig, scramExpectedServerSig))
                                {
                                    throw Failed("the database cannot be opened: SCRAM-SHA-256 server signature verification failed");
                                }
                                break;
                            }
                            default:
                                throw Failed($"the database cannot be opened: unsupported PostgreSQL authentication type {authType}");
                        }
                        break;
                    }
                    case (byte)'S':
                        HandleParameterStatus(payload, payloadLen);
                        break;
                    case (byte)'K':
                        break; // BackendKeyData
                    case (byte)'N':
                    case (byte)'A':
                        break; // Notice / Notification
                    case (byte)'E':
                        throw Failed($"the database cannot be opened: {FormatErrorResponse(payload, payloadLen, _config.IncludeErrorDetail)}");
                    case (byte)'Z':
                        if (payloadLen >= 1) TxStatus = payload[0];
                        return;
                    default:
                        break;
                }
            }
        }

        private static void ParseScramServerFirst(string serverFirst, out string nonce, out byte[] salt, out int iterations)
        {
            nonce = "";
            string saltB64 = "";
            iterations = 0;
            foreach (string part in serverFirst.Split(','))
            {
                if (part.StartsWith("r=", StringComparison.Ordinal)) nonce = part[2..];
                else if (part.StartsWith("s=", StringComparison.Ordinal)) saltB64 = part[2..];
                else if (part.StartsWith("i=", StringComparison.Ordinal))
                    int.TryParse(part[2..], NumberStyles.Integer, CultureInfo.InvariantCulture, out iterations);
            }
            if (nonce.Length == 0 || saltB64.Length == 0 || iterations < 1)
                throw Failed("the database cannot be opened: malformed SCRAM-SHA-256 server challenge");
            try
            {
                salt = Convert.FromBase64String(saltB64);
            }
            catch (FormatException)
            {
                throw Failed("the database cannot be opened: malformed SCRAM-SHA-256 salt");
            }
        }

        private static byte[]? ParseScramServerFinal(string serverFinal, out string? error)
        {
            error = null;
            foreach (string part in serverFinal.Split(','))
            {
                if (part.StartsWith("e=", StringComparison.Ordinal))
                {
                    error = part[2..];
                    return null;
                }
                if (part.StartsWith("v=", StringComparison.Ordinal))
                {
                    try { return Convert.FromBase64String(part[2..]); }
                    catch (FormatException) { return null; }
                }
            }
            return null;
        }

        private void HandleParameterStatus(byte[] payload, int payloadLen)
        {
            int pos = 0;
            string name = ReadCString(payload, ref pos, payloadLen);
            string val = ReadCString(payload, ref pos, payloadLen);
            if (name == "server_version") ServerVersion = val;
        }

        public void ApplyTimeout(int? timeoutSeconds)
        {
            int seconds = timeoutSeconds ?? _config.CommandTimeoutSeconds;
            int ms = seconds <= 0 ? 0 : (int)Math.Min((long)seconds * 1000L, int.MaxValue);
            _tcp.ReceiveTimeout = ms;
            _tcp.SendTimeout = ms;
        }

        public bool IsAlive()
        {
            try
            {
                if (!_tcp.Connected) return false;
                if (_readPos < _readLen) return true;
                var checkRead = new List<Socket>(1) { _tcp.Client };
                try
                {
                    Socket.Select(checkRead, null, null, 0);
                    return checkRead.Count == 0 || _tcp.Client.Available > 0;
                }
                finally
                {
                    checkRead.Free();
                }
            }
            catch
            {
                return false;
            }
        }

        public void SendExtendedQuery(string sql, List<object?> parameters)
        {
            // 1. Parse (unnamed statement "")
            int start = BeginMessage((byte)'P');
            WriteByte(0); // statement name ""
            WriteCString(sql);
            WriteInt16(0); // 0 param OIDs (let PostgreSQL infer types)
            EndMessage(start);

            // 2. Bind (unnamed portal "", unnamed statement "")
            start = BeginMessage((byte)'B');
            WriteByte(0); // portal name ""
            WriteByte(0); // statement name ""
            WriteInt16(0); // 0 param format codes => all text
            WriteInt16(checked((short)parameters.Count));
            for (int i = 0; i < parameters.Count; i++)
            {
                string? encoded = EncodeParameter(parameters[i]);
                if (encoded is null)
                {
                    WriteInt32(-1);
                }
                else
                {
                    byte[] utf8 = Encoding.UTF8.GetBytes(encoded);
                    WriteInt32(utf8.Length);
                    WriteBytes(utf8);
                }
            }
            WriteInt16(0); // 0 result format codes => all text
            EndMessage(start);

            // 3. Describe Portal ""
            start = BeginMessage((byte)'D');
            WriteByte((byte)'P');
            WriteByte(0);
            EndMessage(start);

            // 4. Execute Portal "" (0 = unlimited rows)
            start = BeginMessage((byte)'E');
            WriteByte(0);
            WriteInt32(0);
            EndMessage(start);

            // 5. Sync
            start = BeginMessage((byte)'S');
            EndMessage(start);

            Flush();
        }

        public void RunSimpleCommand(string sql)
        {
            var empty = new List<object?>();
            try
            {
                SendExtendedQuery(sql, empty);
                string? err = null;
                while (true)
                {
                    ReadMessage(out byte msgType, out byte[] payload, out int payloadLen);
                    switch (msgType)
                    {
                        case (byte)'S': HandleParameterStatus(payload, payloadLen); break;
                        case (byte)'E': err ??= FormatErrorResponse(payload, payloadLen, _config.IncludeErrorDetail); break;
                        case (byte)'Z':
                            if (payloadLen >= 1) TxStatus = payload[0];
                            if (err is not null) throw Failed(err);
                            return;
                    }
                }
            }
            finally
            {
                empty.Free();
            }
        }

        public (string[]? Columns, List<object?[]>? Rows, long Affected) ReadExtendedQueryResult(bool collectRows)
        {
            string[]? columns = null;
            int[]? oids = null;
            List<object?[]>? rows = null;
            long affected = 0;
            string? err = null;

            while (true)
            {
                ReadMessage(out byte msgType, out byte[] payload, out int payloadLen);
                switch (msgType)
                {
                    case (byte)'1': // ParseComplete
                    case (byte)'2': // BindComplete
                    case (byte)'n': // NoData
                    case (byte)'I': // EmptyQueryResponse
                    case (byte)'N': // NoticeResponse
                    case (byte)'A': // NotificationResponse
                        break;
                    case (byte)'S':
                        HandleParameterStatus(payload, payloadLen);
                        break;
                    case (byte)'T':
                        ParseRowDescription(payload, payloadLen, out columns, out oids);
                        if (collectRows) rows = new List<object?[]>();
                        break;
                    case (byte)'D':
                        if (collectRows && oids is not null && rows is not null)
                        {
                            rows.Add(DecodeDataRow(payload, payloadLen, oids));
                        }
                        break;
                    case (byte)'C':
                    {
                        int pos = 0;
                        string tag = ReadCString(payload, ref pos, payloadLen);
                        affected += ParseCommandCompleteRowCount(tag);
                        break;
                    }
                    case (byte)'E':
                        err ??= FormatErrorResponse(payload, payloadLen, _config.IncludeErrorDetail);
                        break;
                    case (byte)'Z':
                        if (payloadLen >= 1) TxStatus = payload[0];
                        if (err is not null)
                        {
                            if (rows is not null) rows.Free();
                            throw Failed(err);
                        }
                        return (columns, rows, affected);
                }
            }
        }

        public bool ReadUntilRowDescription(out string[] columns, out int[] oids, out bool readyReceived)
        {
            columns = [];
            oids = [];
            readyReceived = false;
            string? err = null;

            while (true)
            {
                ReadMessage(out byte msgType, out byte[] payload, out int payloadLen);
                switch (msgType)
                {
                    case (byte)'1':
                    case (byte)'2':
                    case (byte)'N':
                    case (byte)'A':
                        break;
                    case (byte)'S':
                        HandleParameterStatus(payload, payloadLen);
                        break;
                    case (byte)'T':
                        ParseRowDescription(payload, payloadLen, out columns, out oids);
                        return true;
                    case (byte)'n':
                    case (byte)'I':
                        DrainUntilReady(ref err);
                        readyReceived = true;
                        if (err is not null) throw Failed(err);
                        return false;
                    case (byte)'E':
                    {
                        string msg = err ?? FormatErrorResponse(payload, payloadLen, _config.IncludeErrorDetail);
                        err = msg;
                        DrainUntilReady(ref err);
                        readyReceived = true;
                        throw Failed(msg);
                    }
                    case (byte)'Z':
                        if (payloadLen >= 1) TxStatus = payload[0];
                        readyReceived = true;
                        if (err is not null) throw Failed(err);
                        return false;
                }
            }
        }

        public object?[]? ReadNextCursorRow(int[] oids, out bool readyReceived)
        {
            readyReceived = false;
            string? err = null;

            while (true)
            {
                ReadMessage(out byte msgType, out byte[] payload, out int payloadLen);
                switch (msgType)
                {
                    case (byte)'D':
                        return DecodeDataRow(payload, payloadLen, oids);
                    case (byte)'C':
                        DrainUntilReady(ref err);
                        readyReceived = true;
                        if (err is not null) throw Failed(err);
                        return null;
                    case (byte)'Z':
                        if (payloadLen >= 1) TxStatus = payload[0];
                        readyReceived = true;
                        if (err is not null) throw Failed(err);
                        return null;
                    case (byte)'E':
                    {
                        string msg = err ?? FormatErrorResponse(payload, payloadLen, _config.IncludeErrorDetail);
                        err = msg;
                        DrainUntilReady(ref err);
                        readyReceived = true;
                        throw Failed(msg);
                    }
                    case (byte)'S':
                        HandleParameterStatus(payload, payloadLen);
                        break;
                    case (byte)'N':
                    case (byte)'A':
                        break;
                }
            }
        }

        public void DrainUntilReady()
        {
            string? ignored = null;
            DrainUntilReady(ref ignored);
        }

        private void DrainUntilReady(ref string? firstError)
        {
            while (true)
            {
                ReadMessage(out byte msgType, out byte[] payload, out int payloadLen);
                if (msgType == (byte)'S') HandleParameterStatus(payload, payloadLen);
                else if (msgType == (byte)'E' && firstError is null)
                    firstError = FormatErrorResponse(payload, payloadLen, _config.IncludeErrorDetail);
                else if (msgType == (byte)'Z')
                {
                    if (payloadLen >= 1) TxStatus = payload[0];
                    return;
                }
            }
        }

        private static void ParseRowDescription(byte[] payload, int payloadLen, out string[] columns, out int[] oids)
        {
            int pos = 0;
            short count = BinaryPrimitives.ReadInt16BigEndian(payload.AsSpan(pos, 2));
            pos += 2;
            columns = new string[count];
            oids = new int[count];
            for (int i = 0; i < count; i++)
            {
                columns[i] = ReadCString(payload, ref pos, payloadLen);
                pos += 4; // tableOid
                pos += 2; // columnAttrNumber
                oids[i] = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(pos, 4));
                pos += 4;
                pos += 2; // typeSize
                pos += 4; // typeModifier
                pos += 2; // formatCode
            }
        }

        private static object?[] DecodeDataRow(byte[] payload, int payloadLen, int[] oids)
        {
            int pos = 0;
            short count = BinaryPrimitives.ReadInt16BigEndian(payload.AsSpan(pos, 2));
            pos += 2;
            var row = new object?[oids.Length];
            int cols = Math.Min((int)count, oids.Length);
            for (int i = 0; i < cols; i++)
            {
                int fieldLen = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(pos, 4));
                pos += 4;
                if (fieldLen < 0)
                {
                    row[i] = null;
                }
                else
                {
                    if (pos + fieldLen > payloadLen) throw Failed("truncated PostgreSQL DataRow message");
                    row[i] = DecodeValue(oids[i], payload, pos, fieldLen);
                    pos += fieldLen;
                }
            }
            return row;
        }

        public void MarkBroken() => IsBroken = true;

        public void Close()
        {
            IsBroken = true;
            try
            {
                if (_tcp.Connected)
                {
                    var term = new byte[5];
                    term[0] = (byte)'X';
                    BinaryPrimitives.WriteInt32BigEndian(term.AsSpan(1, 4), 4);
                    _stream.Write(term, 0, 5);
                    _stream.Flush();
                }
            }
            catch { }
            try { _stream.Dispose(); } catch { }
            try { _tcp.Dispose(); } catch { }
        }

        private void ReadMessage(out byte msgType, out byte[] payload, out int payloadLen)
        {
            msgType = ReadBufferedByte();
            var lenBytes = new byte[4];
            ReadBufferedBytes(lenBytes, 0, 4);
            int totalLen = BinaryPrimitives.ReadInt32BigEndian(lenBytes);
            if (totalLen < 4)
            {
                IsBroken = true;
                throw Failed($"invalid PostgreSQL message length {totalLen}");
            }
            payloadLen = totalLen - 4;
            if (payloadLen > _msgPayload.Length)
            {
                _msgPayload = new byte[Math.Max(payloadLen, _msgPayload.Length * 2)];
            }
            if (payloadLen > 0) ReadBufferedBytes(_msgPayload, 0, payloadLen);
            payload = _msgPayload;
        }

        private byte ReadBufferedByte()
        {
            if (_readPos >= _readLen) FillReadBuffer();
            return _readBuf[_readPos++];
        }

        private void ReadBufferedBytes(byte[] dest, int offset, int count)
        {
            while (count > 0)
            {
                if (_readPos >= _readLen) FillReadBuffer();
                int avail = _readLen - _readPos;
                int take = avail < count ? avail : count;
                Buffer.BlockCopy(_readBuf, _readPos, dest, offset, take);
                _readPos += take;
                offset += take;
                count -= take;
            }
        }

        private void FillReadBuffer()
        {
            _readPos = 0;
            _readLen = _stream.Read(_readBuf, 0, _readBuf.Length);
            if (_readLen == 0)
            {
                IsBroken = true;
                throw new EndOfStreamException("connection closed unexpectedly by PostgreSQL server");
            }
        }

        private int BeginMessage(byte type)
        {
            WriteByte(type);
            int lenOffset = _writeLen;
            WriteInt32(0);
            return lenOffset;
        }

        private void EndMessage(int lenOffset)
        {
            BinaryPrimitives.WriteInt32BigEndian(_writeBuf.AsSpan(lenOffset, 4), _writeLen - lenOffset);
        }

        private void EnsureWriteCapacity(int additional)
        {
            int needed = _writeLen + additional;
            if (needed <= _writeBuf.Length) return;
            int newSize = Math.Max(needed, _writeBuf.Length * 2);
            var bigger = new byte[newSize];
            Buffer.BlockCopy(_writeBuf, 0, bigger, 0, _writeLen);
            _writeBuf = bigger;
        }

        private void WriteByte(byte value)
        {
            EnsureWriteCapacity(1);
            _writeBuf[_writeLen++] = value;
        }

        private void WriteInt16(short value)
        {
            EnsureWriteCapacity(2);
            BinaryPrimitives.WriteInt16BigEndian(_writeBuf.AsSpan(_writeLen, 2), value);
            _writeLen += 2;
        }

        private void WriteInt32(int value)
        {
            EnsureWriteCapacity(4);
            BinaryPrimitives.WriteInt32BigEndian(_writeBuf.AsSpan(_writeLen, 4), value);
            _writeLen += 4;
        }

        private void WriteBytes(byte[] bytes)
        {
            if (bytes.Length == 0) return;
            EnsureWriteCapacity(bytes.Length);
            Buffer.BlockCopy(bytes, 0, _writeBuf, _writeLen, bytes.Length);
            _writeLen += bytes.Length;
        }

        private void WriteCString(string text)
        {
            if (text.Length > 0) WriteBytes(Encoding.UTF8.GetBytes(text));
            WriteByte(0);
        }

        private void Flush()
        {
            if (_writeLen == 0) return;
            _stream.Write(_writeBuf, 0, _writeLen);
            _stream.Flush();
            _writeLen = 0;
        }
    }

    private sealed class PgConnection(PgConfig config, PgSession session, PgPool? pool, Action? onClose)
        : IWebLingoStreamingDatabaseConnection
    {
        private readonly object _gate = new();
        private PgCursor? _cursor;
        private bool _inTransaction;
        private bool _closed;

        public string Provider => "postgresql";
        public string ServerVersion { get; } = session.ServerVersion;

        public WebLingoDatabaseRows Query(string sql, IReadOnlyList<KeyValuePair<string, object?>> values, int? timeoutSeconds)
            => Run(() =>
            {
                session.ApplyTimeout(timeoutSeconds);
                var statements = SplitStatements(sql);
                string[]? resultColumns = null;
                object?[][]? resultRows = null;
                try
                {
                    for (int i = 0; i < statements.Count; i++)
                    {
                        var (rewritten, bound) = RewriteParameters(statements[i], values);
                        try
                        {
                            session.SendExtendedQuery(rewritten, bound);
                            var (cols, rows, _) = session.ReadExtendedQueryResult(collectRows: true);
                            if (cols is not null)
                            {
                                resultColumns = cols;
                                resultRows = rows is not null ? rows.ToArray() : [];
                            }
                            if (rows is not null) rows.Free();
                        }
                        finally
                        {
                            bound.Free();
                        }
                    }
                    return new WebLingoDatabaseRows(resultColumns ?? [], resultRows ?? []);
                }
                finally
                {
                    statements.Free();
                }
            });

        public IWebLingoDatabaseCursor OpenRows(string sql, IReadOnlyList<KeyValuePair<string, object?>> values, int? timeoutSeconds)
            => Run(() =>
            {
                session.ApplyTimeout(timeoutSeconds);
                var statements = SplitStatements(sql);
                string target;
                try
                {
                    if (statements.Count == 0)
                        return _cursor = new PgCursor(this, session, [], [], alreadyFinished: true);
                    target = statements[0];
                }
                finally
                {
                    statements.Free();
                }

                var (rewritten, bound) = RewriteParameters(target, values);
                try
                {
                    session.SendExtendedQuery(rewritten, bound);
                }
                finally
                {
                    bound.Free();
                }

                bool hasRows = session.ReadUntilRowDescription(out string[] cols, out int[] oids, out bool readyReceived);
                return _cursor = new PgCursor(this, session, cols, oids, alreadyFinished: !hasRows || readyReceived);
            });

        public long Execute(string sql, IReadOnlyList<KeyValuePair<string, object?>> values, int? timeoutSeconds)
            => Run(() =>
            {
                session.ApplyTimeout(timeoutSeconds);
                var statements = SplitStatements(sql);
                long totalAffected = 0;
                try
                {
                    for (int i = 0; i < statements.Count; i++)
                    {
                        var (rewritten, bound) = RewriteParameters(statements[i], values);
                        try
                        {
                            session.SendExtendedQuery(rewritten, bound);
                            var (_, _, affected) = session.ReadExtendedQueryResult(collectRows: false);
                            totalAffected += affected;
                        }
                        finally
                        {
                            bound.Free();
                        }
                    }
                    return totalAffected;
                }
                finally
                {
                    statements.Free();
                }
            });

        public void Begin(string? isolation) => Run(() =>
        {
            if (_inTransaction) throw Invalid("a transaction is open already: a connection's transactions do not nest");
            string beginSql = isolation switch
            {
                null => "BEGIN",
                "readUncommitted" => "BEGIN ISOLATION LEVEL READ UNCOMMITTED",
                "readCommitted" => "BEGIN ISOLATION LEVEL READ COMMITTED",
                "repeatableRead" => "BEGIN ISOLATION LEVEL REPEATABLE READ",
                "serializable" => "BEGIN ISOLATION LEVEL SERIALIZABLE",
                "snapshot" => "BEGIN ISOLATION LEVEL REPEATABLE READ",
                _ => throw Invalid($"'{isolation}' is not an isolation")
            };
            session.ApplyTimeout(null);
            session.RunSimpleCommand(beginSql);
            _inTransaction = true;
            return true;
        });

        public void Commit() => Run(() =>
        {
            if (!_inTransaction) throw Invalid("no transaction is open to commit");
            _inTransaction = false;
            session.ApplyTimeout(null);
            session.RunSimpleCommand("COMMIT");
            return true;
        });

        public void Rollback() => Run(() =>
        {
            if (!_inTransaction) throw Invalid("no transaction is open to roll back");
            _inTransaction = false;
            session.ApplyTimeout(null);
            session.RunSimpleCommand("ROLLBACK");
            return true;
        });

        public void Dispose()
        {
            bool shouldNotify = false;
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                shouldNotify = true;

                try
                {
                    if (_cursor is not null) _cursor.Dispose();
                }
                catch
                {
                    session.MarkBroken();
                }

                if (_inTransaction || (!session.IsBroken && session.TxStatus != (byte)'I'))
                {
                    _inTransaction = false;
                    try
                    {
                        if (!session.IsBroken)
                        {
                            session.ApplyTimeout(null);
                            session.RunSimpleCommand("ROLLBACK");
                        }
                    }
                    catch
                    {
                        session.MarkBroken();
                    }
                }

                if (!config.Pooling || pool is null || !pool.TryReturn(session))
                {
                    session.Close();
                }
            }
            if (shouldNotify && onClose is not null) onClose();
        }

        private T Run<T>(Func<T> operation, bool readingCursor = false)
        {
            lock (_gate)
            {
                if (_closed) throw Invalid("the database is closed");
                if (!readingCursor && _cursor is not null) throw Invalid("a row cursor is open: finish or dispose it first");
                try
                {
                    return operation();
                }
                catch (WebLingoDatabaseException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or SocketException or EndOfStreamException)
                {
                    session.MarkBroken();
                    throw Failed(ex.Message.TrimEnd('.'));
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException
                                           or InvalidCastException or OverflowException)
                {
                    throw Invalid(ex.Message);
                }
            }
        }

        private sealed class PgCursor(PgConnection owner, PgSession session, string[] columns, int[] oids, bool alreadyFinished)
            : IWebLingoDatabaseCursor
        {
            private bool _finished = alreadyFinished;

            public IReadOnlyList<string> Columns => columns;

            public object?[]? Next() => owner.Run<object?[]?>(() =>
            {
                if (owner._cursor != this) return null;
                if (_finished)
                {
                    owner._cursor = null;
                    return null;
                }
                try
                {
                    var row = session.ReadNextCursorRow(oids, out bool readyReceived);
                    if (readyReceived) _finished = true;
                    if (row is not null) return row;
                }
                catch
                {
                    _finished = true;
                    owner._cursor = null;
                    throw;
                }
                _finished = true;
                owner._cursor = null;
                return null;
            }, readingCursor: true);

            public void Dispose()
            {
                lock (owner._gate)
                {
                    if (owner._cursor != this) return;
                    owner._cursor = null;
                    if (!_finished)
                    {
                        _finished = true;
                        try
                        {
                            session.DrainUntilReady();
                        }
                        catch
                        {
                            session.MarkBroken();
                        }
                    }
                }
            }
        }
    }
}
