using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using WebLingo.Platform.Abstractions;

namespace WebLingo.Data.Native;

/// <summary>
/// Pure Native C# MySQL client/server wire-protocol (v10) driver over <see cref="TcpClient"/> and optional
/// <see cref="SslStream"/>, implementing the full WebLingo <c>mysql:</c> database contract (connection string
/// parsing, TLS upgrade via <c>SSLRequest</c>, <c>mysql_native_password</c>, <c>caching_sha2_password</c>,
/// <c>AuthSwitchRequest</c>, <c>COM_QUERY</c>, prepared statements via <c>COM_STMT_PREPARE</c>/<c>COM_STMT_EXECUTE</c>/
/// <c>COM_STMT_CLOSE</c>, text and binary resultset decoding, streaming cursors, transactions with isolation levels,
/// <c>ERR_Packet</c> formatting, and connection pooling).
/// </summary>
internal static class NativeMySql
{
    // Capability flags (MySQL client/server protocol)
    private const uint ClientLongPassword = 0x0000_0001u;
    private const uint ClientLongFlag = 0x0000_0004u;
    private const uint ClientConnectWithDb = 0x0000_0008u;
    private const uint ClientProtocol41 = 0x0000_0200u;
    private const uint ClientSsl = 0x0000_0800u;
    private const uint ClientTransactions = 0x0000_2000u;
    private const uint ClientSecureConnection = 0x0000_8000u;
    private const uint ClientMultiResults = 0x0002_0000u;
    private const uint ClientPluginAuth = 0x0008_0000u;
    private const uint ClientDeprecateEof = 0x0100_0000u;

    // Server status flags
    private const ushort ServerMoreResultsExists = 0x0008;

    // Column flags
    private const ushort UnsignedFlag = 0x0020;

    // Character sets
    private const byte CharsetUtf8Mb4GeneralCi = 45;
    private const ushort CharsetBinary = 63;

    // Commands
    private const byte ComQuit = 0x01;
    private const byte ComQuery = 0x03;
    private const byte ComPing = 0x0E;
    private const byte ComStmtPrepare = 0x16;
    private const byte ComStmtExecute = 0x17;
    private const byte ComStmtClose = 0x19;

    // Field types
    private const byte TypeDecimal = 0x00;
    private const byte TypeTiny = 0x01;
    private const byte TypeShort = 0x02;
    private const byte TypeLong = 0x03;
    private const byte TypeFloat = 0x04;
    private const byte TypeDouble = 0x05;
    private const byte TypeNull = 0x06;
    private const byte TypeTimestamp = 0x07;
    private const byte TypeLongLong = 0x08;
    private const byte TypeInt24 = 0x09;
    private const byte TypeDate = 0x0A;
    private const byte TypeTime = 0x0B;
    private const byte TypeDateTime = 0x0C;
    private const byte TypeYear = 0x0D;
    private const byte TypeNewDate = 0x0E;
    private const byte TypeVarchar = 0x0F;
    private const byte TypeBit = 0x10;
    private const byte TypeTimestamp2 = 0x11;
    private const byte TypeDateTime2 = 0x12;
    private const byte TypeTime2 = 0x13;
    private const byte TypeJson = 0xF5;
    private const byte TypeNewDecimal = 0xF6;
    private const byte TypeEnum = 0xF7;
    private const byte TypeSet = 0xF8;
    private const byte TypeTinyBlob = 0xF9;
    private const byte TypeMediumBlob = 0xFA;
    private const byte TypeLongBlob = 0xFB;
    private const byte TypeBlob = 0xFC;
    private const byte TypeVarString = 0xFD;
    private const byte TypeString = 0xFE;
    private const byte TypeGeometry = 0xFF;

    private const int MaxPacketPayload = 0x00FF_FFFF;

    private static readonly ConcurrentDictionary<string, MySqlPool> Pools = new(StringComparer.Ordinal);

    internal enum MySqlSslMode
    {
        None,
        Preferred,
        Required,
        VerifyCA,
        VerifyFull
    }

    internal sealed class MySqlOptions
    {
        public string Server = "";
        public int Port = 3306;
        public string Database = "";
        public string User = "";
        public string Password = "";
        public MySqlSslMode SslMode = MySqlSslMode.Preferred;
        public bool Pooling = true;
        public int MaxPoolSize = 100;
        public int ConnectionTimeoutSeconds = 15;
        public int DefaultCommandTimeoutSeconds = 30;
        public bool TreatTinyAsBoolean = true;
        public string PoolKey = "";
    }

    internal static IWebLingoDatabaseConnection Open(string rest, bool siteSupplied, NativeConnectionGate? gate)
    {
        if (siteSupplied)
        {
            throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.NotAllowed,
                "a site opens MySQL by a name in wasp.config");
        }

        var options = ParseConnectionString(rest);
        gate?.Learn(options.Pooling ? options.MaxPoolSize : int.MaxValue);

        MySqlPool? pool = options.Pooling
            ? Pools.GetOrAdd(options.PoolKey, _ => new MySqlPool(options.MaxPoolSize))
            : null;

        MySqlTransport? transport = null;
        if (pool is not null)
        {
            transport = pool.TryAcquire();
        }

        if (transport is null)
        {
            try
            {
                transport = Connect(options);
            }
            catch (WebLingoDatabaseException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or InvalidOperationException)
            {
                throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed,
                    $"the database cannot be opened: {NormalizeLineEndings(ex.Message)}");
            }
        }

        return new MySqlNativeConnection(transport, options, pool, gate);
    }

    internal static MySqlOptions ParseConnectionString(string rest)
    {
        var opts = new MySqlOptions { PoolKey = rest };
        int i = 0;
        int len = rest.Length;

        while (i < len)
        {
            while (i < len && (rest[i] == ';' || char.IsWhiteSpace(rest[i]))) i++;
            if (i >= len) break;

            int keyStart = i;
            while (i < len && rest[i] != '=' && rest[i] != ';') i++;
            if (i >= len || rest[i] != '=')
            {
                string bad = rest[keyStart..i].Trim();
                throw Invalid($"invalid MySQL connection string: missing '=' in '{bad}'.");
            }

            string key = rest[keyStart..i].Trim();
            i++; // skip '='

            while (i < len && char.IsWhiteSpace(rest[i])) i++;
            string val;
            if (i < len && (rest[i] == '"' || rest[i] == '\''))
            {
                char quote = rest[i++];
                var sb = new StringBuilder();
                bool closed = false;
                while (i < len)
                {
                    if (rest[i] == quote)
                    {
                        if (i + 1 < len && rest[i + 1] == quote)
                        {
                            sb.Append(quote);
                            i += 2;
                        }
                        else
                        {
                            i++;
                            closed = true;
                            break;
                        }
                    }
                    else
                    {
                        sb.Append(rest[i++]);
                    }
                }
                if (!closed)
                    throw Invalid($"invalid MySQL connection string: unterminated quoted value for '{key}'.");
                val = sb.ToString();
                while (i < len && char.IsWhiteSpace(rest[i])) i++;
                if (i < len && rest[i] == ';') i++;
            }
            else
            {
                int valStart = i;
                while (i < len && rest[i] != ';') i++;
                val = rest[valStart..i].Trim();
                if (i < len && rest[i] == ';') i++;
            }

            if (key.Length == 0)
                throw Invalid("invalid MySQL connection string: empty keyword.");

            ApplyKeyword(opts, key, val);
        }

        if (opts.Server.Length == 0)
            throw Invalid("a MySQL connection string names its server, as Server=name does");

        return opts;
    }

    private static void ApplyKeyword(MySqlOptions opts, string key, string val)
    {
        string normalized = NormalizeKeyword(key);
        switch (normalized)
        {
            case "server":
            case "host":
            case "datasource":
            case "address":
            case "addr":
            case "networkaddress":
                opts.Server = val;
                break;

            case "port":
                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port)
                    || port < 1 || port > 65535)
                {
                    throw Invalid($"invalid MySQL connection string: invalid Port '{val}'.");
                }
                opts.Port = port;
                break;

            case "database":
            case "initialcatalog":
                opts.Database = val;
                break;

            case "user":
            case "userid":
            case "uid":
            case "username":
                opts.User = val;
                break;

            case "password":
            case "pwd":
                opts.Password = val;
                break;

            case "sslmode":
                opts.SslMode = val.ToLowerInvariant() switch
                {
                    "none" or "disabled" => MySqlSslMode.None,
                    "preferred" or "prefered" => MySqlSslMode.Preferred,
                    "required" => MySqlSslMode.Required,
                    "verifyca" or "verify_ca" => MySqlSslMode.VerifyCA,
                    "verifyfull" or "verify_full" or "verifyidentity" or "verify_identity" => MySqlSslMode.VerifyFull,
                    _ => throw Invalid($"invalid MySQL connection string: invalid SslMode '{val}'.")
                };
                break;

            case "pooling":
                if (!TryParseBool(val, out bool pooling))
                    throw Invalid($"invalid MySQL connection string: invalid Pooling '{val}'.");
                opts.Pooling = pooling;
                break;

            case "maximumpoolsize":
            case "maxpoolsize":
                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxPool) || maxPool < 1)
                    throw Invalid($"invalid MySQL connection string: invalid Maximum Pool Size '{val}'.");
                opts.MaxPoolSize = maxPool;
                break;

            case "minimumpoolsize":
            case "minpoolsize":
                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minPool) || minPool < 0)
                    throw Invalid($"invalid MySQL connection string: invalid Minimum Pool Size '{val}'.");
                break;

            case "connectiontimeout":
            case "connecttimeout":
            case "timeout":
                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int connTimeout) || connTimeout < 0)
                    throw Invalid($"invalid MySQL connection string: invalid Connection Timeout '{val}'.");
                opts.ConnectionTimeoutSeconds = connTimeout;
                break;

            case "defaultcommandtimeout":
            case "commandtimeout":
                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cmdTimeout) || cmdTimeout < 0)
                    throw Invalid($"invalid MySQL connection string: invalid Default Command Timeout '{val}'.");
                opts.DefaultCommandTimeoutSeconds = cmdTimeout;
                break;

            case "treattinyasboolean":
                if (!TryParseBool(val, out bool tinyBool))
                    throw Invalid($"invalid MySQL connection string: invalid Treat Tiny As Boolean '{val}'.");
                opts.TreatTinyAsBoolean = tinyBool;
                break;

            case "charset":
            case "characterset":
            case "allowuservariables":
            case "convertzerodatetime":
            case "allowpublickeyretrieval":
            case "connectionreset":
            case "keepalive":
            case "connectionlifetime":
            case "connectionidletimeout":
            case "allowloadlocalinfile":
            case "usecompression":
            case "pipelining":
            case "persistsecurityinfo":
            case "useaffectedrows":
            case "guidformat":
            case "datetimekind":
                // Accepted MySqlConnector compatibility keywords.
                break;

            default:
                throw Invalid($"invalid MySQL connection string: Keyword not supported: '{key}'.");
        }
    }

    private static string NormalizeKeyword(string key)
    {
        var sb = new StringBuilder(key.Length);
        for (int i = 0; i < key.Length; i++)
        {
            char c = key[i];
            if (c != ' ' && c != '\t' && c != '_') sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static bool TryParseBool(string val, out bool result)
    {
        if (bool.TryParse(val, out result)) return true;
        if (val.Equals("yes", StringComparison.OrdinalIgnoreCase) || val == "1") { result = true; return true; }
        if (val.Equals("no", StringComparison.OrdinalIgnoreCase) || val == "0") { result = false; return true; }
        result = false;
        return false;
    }

    private static MySqlTransport Connect(MySqlOptions options)
    {
        var client = new TcpClient();
        try
        {
            client.NoDelay = true;
            int timeoutMs = options.ConnectionTimeoutSeconds > 0
                ? options.ConnectionTimeoutSeconds * 1000
                : Timeout.Infinite;
            client.ReceiveTimeout = timeoutMs;
            client.SendTimeout = timeoutMs;
            client.Connect(options.Server, options.Port);

            Stream stream = client.GetStream();
            var transport = new MySqlTransport(client, stream);
            try
            {
                PerformHandshake(transport, options);
                transport.SetTimeoutSeconds(options.DefaultCommandTimeoutSeconds);
                return transport;
            }
            catch
            {
                transport.Dispose();
                throw;
            }
        }
        catch
        {
            try { client.Dispose(); } catch { }
            throw;
        }
    }

    private static void PerformHandshake(MySqlTransport transport, MySqlOptions options)
    {
        byte[] greeting = transport.ReadPacket(out byte seq);
        if (greeting.Length == 0)
            throw Failed("the MySQL server closed the connection during handshake.");
        if (greeting[0] == 0xFF)
            throw ParseErrorPacket(greeting, protocol41: true);

        int protocolVersion = greeting[0];
        if (protocolVersion != 10)
            throw Failed($"unsupported MySQL protocol version {protocolVersion}.");

        int pos = 1;
        string serverVersion = ReadNullTerminatedUtf8(greeting, ref pos);
        transport.ServerVersion = serverVersion;

        if (pos + 4 + 8 + 1 + 2 > greeting.Length)
            throw Failed("truncated MySQL HandshakeV10 packet.");

        pos += 4; // connection id
        byte[] part1 = new byte[8];
        Buffer.BlockCopy(greeting, pos, part1, 0, 8);
        pos += 8;
        pos += 1; // filler 0x00

        uint serverCaps = BinaryPrimitives.ReadUInt16LittleEndian(greeting.AsSpan(pos, 2));
        pos += 2;

        int authDataLen = 0;
        if (pos < greeting.Length)
        {
            pos += 1; // server charset
            pos += 2; // status flags
            if (pos + 2 <= greeting.Length)
            {
                uint capUpper = BinaryPrimitives.ReadUInt16LittleEndian(greeting.AsSpan(pos, 2));
                serverCaps |= capUpper << 16;
                pos += 2;
            }
            if (pos < greeting.Length)
            {
                authDataLen = greeting[pos++];
            }
            pos += Math.Min(10, Math.Max(0, greeting.Length - pos)); // reserved 10 bytes
        }

        byte[] nonce;
        if ((serverCaps & ClientSecureConnection) != 0 && pos < greeting.Length)
        {
            int part2Len = Math.Max(13, authDataLen - 8);
            if (part2Len > greeting.Length - pos) part2Len = greeting.Length - pos;
            int actualPart2 = part2Len;
            while (actualPart2 > 0 && greeting[pos + actualPart2 - 1] == 0) actualPart2--;
            nonce = new byte[8 + actualPart2];
            Buffer.BlockCopy(part1, 0, nonce, 0, 8);
            Buffer.BlockCopy(greeting, pos, nonce, 8, actualPart2);
            pos += part2Len;
        }
        else
        {
            nonce = part1;
        }

        string authPlugin = "mysql_native_password";
        if ((serverCaps & ClientPluginAuth) != 0 && pos < greeting.Length)
        {
            string parsedPlugin = ReadNullTerminatedUtf8(greeting, ref pos);
            if (parsedPlugin.Length > 0) authPlugin = parsedPlugin;
        }

        bool serverSupportsSsl = (serverCaps & ClientSsl) != 0;
        bool useTls = options.SslMode switch
        {
            MySqlSslMode.None => false,
            MySqlSslMode.Preferred => serverSupportsSsl,
            MySqlSslMode.Required or MySqlSslMode.VerifyCA or MySqlSslMode.VerifyFull => true,
            _ => false
        };

        if (useTls && !serverSupportsSsl)
            throw Failed("the MySQL server does not support SSL/TLS.");

        bool deprecateEof = (serverCaps & ClientDeprecateEof) != 0;
        transport.DeprecateEof = deprecateEof;

        uint clientCaps = ClientLongPassword | ClientLongFlag | ClientProtocol41
            | ClientTransactions | ClientSecureConnection;
        if (options.Database.Length > 0) clientCaps |= ClientConnectWithDb;
        if ((serverCaps & ClientPluginAuth) != 0) clientCaps |= ClientPluginAuth;
        if (deprecateEof) clientCaps |= ClientDeprecateEof;
        if ((serverCaps & ClientMultiResults) != 0) clientCaps |= ClientMultiResults;
        if (useTls) clientCaps |= ClientSsl;

        byte nextSeq = unchecked((byte)(seq + 1));

        if (useTls)
        {
            byte[] sslReq = new byte[32];
            BinaryPrimitives.WriteUInt32LittleEndian(sslReq.AsSpan(0, 4), clientCaps);
            BinaryPrimitives.WriteUInt32LittleEndian(sslReq.AsSpan(4, 4), 0x0100_0000u);
            sslReq[8] = CharsetUtf8Mb4GeneralCi;
            transport.WritePacket(sslReq, nextSeq);
            nextSeq = unchecked((byte)(nextSeq + 1));

            RemoteCertificateValidationCallback callback = options.SslMode switch
            {
                MySqlSslMode.VerifyFull => (_, _, _, errors) => errors == SslPolicyErrors.None,
                MySqlSslMode.VerifyCA => (_, _, _, errors) =>
                    (errors & ~SslPolicyErrors.RemoteCertificateNameMismatch) == SslPolicyErrors.None,
                _ => (_, _, _, _) => true
            };

            var sslStream = new SslStream(transport.Stream, leaveInnerStreamOpen: false, callback);
            sslStream.AuthenticateAsClient(options.Server);
            transport.UpgradeStream(sslStream, isTls: true);
        }

        byte[] authResponse = ComputeAuthResponse(authPlugin, options.Password, nonce);

        using var ms = new MemoryStream(128);
        WriteUInt32LE(ms, clientCaps);
        WriteUInt32LE(ms, 0x0100_0000u); // max packet size (16 MiB)
        ms.WriteByte(CharsetUtf8Mb4GeneralCi);
        for (int z = 0; z < 23; z++) ms.WriteByte(0);

        WriteNullTerminatedUtf8(ms, options.User);

        if ((clientCaps & ClientSecureConnection) != 0)
        {
            ms.WriteByte((byte)authResponse.Length);
            if (authResponse.Length > 0) ms.Write(authResponse, 0, authResponse.Length);
        }
        else
        {
            if (authResponse.Length > 0) ms.Write(authResponse, 0, authResponse.Length);
            ms.WriteByte(0);
        }

        if ((clientCaps & ClientConnectWithDb) != 0)
        {
            WriteNullTerminatedUtf8(ms, options.Database);
        }

        if ((clientCaps & ClientPluginAuth) != 0)
        {
            WriteNullTerminatedUtf8(ms, authPlugin);
        }

        transport.WritePacket(ms.ToArray(), nextSeq);

        // Authentication exchange loop
        string currentPlugin = authPlugin;
        byte[] currentNonce = nonce;

        while (true)
        {
            byte[] reply = transport.ReadPacket(out byte replySeq);
            if (reply.Length == 0)
                throw Failed("the MySQL server closed the connection during authentication.");

            byte tag = reply[0];
            if (tag == 0x00)
            {
                // OK_Packet: authenticated!
                return;
            }
            if (tag == 0xFF)
            {
                throw ParseErrorPacket(reply, protocol41: true);
            }
            if (tag == 0xFE)
            {
                // AuthSwitchRequest
                if (reply.Length == 1)
                    throw Failed("unsupported legacy MySQL old_password authentication.");

                int rpos = 1;
                currentPlugin = ReadNullTerminatedUtf8(reply, ref rpos);
                int remLen = reply.Length - rpos;
                while (remLen > 0 && reply[rpos + remLen - 1] == 0) remLen--;
                currentNonce = new byte[remLen];
                if (remLen > 0) Buffer.BlockCopy(reply, rpos, currentNonce, 0, remLen);

                byte[] switchResponse = ComputeAuthResponse(currentPlugin, options.Password, currentNonce);
                transport.WritePacket(switchResponse, unchecked((byte)(replySeq + 1)));
                continue;
            }
            if (tag == 0x01)
            {
                // AuthMoreData
                if (currentPlugin.Equals("caching_sha2_password", StringComparison.Ordinal) && reply.Length >= 2)
                {
                    byte status = reply[1];
                    if (status == 0x03)
                    {
                        // Fast auth succeeded; server follows immediately with OK_Packet.
                        continue;
                    }
                    if (status == 0x04)
                    {
                        // Full authentication requested: send NUL-terminated password (TLS or cleartext).
                        byte[] pwBytes = Encoding.UTF8.GetBytes(options.Password);
                        byte[] payload = new byte[pwBytes.Length + 1];
                        Buffer.BlockCopy(pwBytes, 0, payload, 0, pwBytes.Length);
                        payload[pwBytes.Length] = 0;
                        transport.WritePacket(payload, unchecked((byte)(replySeq + 1)));
                        continue;
                    }
                }
                throw Failed($"unexpected MySQL AuthMoreData packet for plugin '{currentPlugin}'.");
            }

            throw Failed($"unexpected MySQL authentication packet 0x{tag:X2}.");
        }
    }

    internal static byte[] ComputeAuthResponse(string plugin, string password, byte[] nonce)
    {
        if (password.Length == 0) return Array.Empty<byte>();

        if (plugin.Equals("mysql_native_password", StringComparison.Ordinal))
        {
            byte[] pwBytes = Encoding.UTF8.GetBytes(password);
            byte[] stage1 = SHA1.HashData(pwBytes);
            byte[] stage2 = SHA1.HashData(stage1);
            int nonceLen = Math.Min(nonce.Length, 20);
            byte[] combined = new byte[nonceLen + stage2.Length];
            Buffer.BlockCopy(nonce, 0, combined, 0, nonceLen);
            Buffer.BlockCopy(stage2, 0, combined, nonceLen, stage2.Length);
            byte[] stage3 = SHA1.HashData(combined);
            byte[] result = new byte[stage1.Length];
            for (int i = 0; i < result.Length; i++) result[i] = (byte)(stage1[i] ^ stage3[i]);
            return result;
        }

        if (plugin.Equals("caching_sha2_password", StringComparison.Ordinal))
        {
            byte[] pwBytes = Encoding.UTF8.GetBytes(password);
            byte[] stage1 = SHA256.HashData(pwBytes);
            byte[] stage2 = SHA256.HashData(stage1);
            int nonceLen = Math.Min(nonce.Length, 20);
            byte[] combined = new byte[stage2.Length + nonceLen];
            Buffer.BlockCopy(stage2, 0, combined, 0, stage2.Length);
            Buffer.BlockCopy(nonce, 0, combined, stage2.Length, nonceLen);
            byte[] stage3 = SHA256.HashData(combined);
            byte[] result = new byte[stage1.Length];
            for (int i = 0; i < result.Length; i++) result[i] = (byte)(stage1[i] ^ stage3[i]);
            return result;
        }

        if (plugin.Equals("mysql_clear_password", StringComparison.Ordinal))
        {
            byte[] pwBytes = Encoding.UTF8.GetBytes(password);
            byte[] result = new byte[pwBytes.Length + 1];
            Buffer.BlockCopy(pwBytes, 0, result, 0, pwBytes.Length);
            result[pwBytes.Length] = 0;
            return result;
        }

        return Array.Empty<byte>();
    }

    /// <summary>
    /// Rewrites named <c>@param</c> placeholders to positional <c>?</c> while skipping single-quoted strings,
    /// double-quoted strings, backtick identifiers, <c>--</c> / <c>#</c> line comments, <c>/* */</c> block comments,
    /// and <c>@@system_vars</c>.
    /// </summary>
    internal static (string Sql, object?[] Parameters) RewriteParameters(
        string sql,
        IReadOnlyList<KeyValuePair<string, object?>> values)
    {
        if (values.Count == 0 || !sql.Contains('@'))
            return (sql, Array.Empty<object?>());

        var lookup = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (int v = 0; v < values.Count; v++)
        {
            lookup[values[v].Key] = values[v].Value;
        }

        var sb = new StringBuilder(sql.Length);
        var bound = new List<object?>();
        int i = 0;
        int len = sql.Length;

        while (i < len)
        {
            char c = sql[i];

            // Single-quoted or double-quoted string literal
            if (c == '\'' || c == '"')
            {
                char quote = c;
                sb.Append(c);
                i++;
                while (i < len)
                {
                    char sc = sql[i++];
                    sb.Append(sc);
                    if (sc == '\\' && i < len)
                    {
                        sb.Append(sql[i++]);
                    }
                    else if (sc == quote)
                    {
                        if (i < len && sql[i] == quote)
                        {
                            sb.Append(sql[i++]);
                        }
                        else
                        {
                            break;
                        }
                    }
                }
                continue;
            }

            // Backtick-quoted identifier
            if (c == '`')
            {
                sb.Append(c);
                i++;
                while (i < len)
                {
                    char ic = sql[i++];
                    sb.Append(ic);
                    if (ic == '`')
                    {
                        if (i < len && sql[i] == '`')
                        {
                            sb.Append(sql[i++]);
                        }
                        else
                        {
                            break;
                        }
                    }
                }
                continue;
            }

            // Line comment: -- (followed by whitespace, control char, or EOF)
            if (c == '-' && i + 1 < len && sql[i + 1] == '-'
                && (i + 2 >= len || char.IsWhiteSpace(sql[i + 2]) || char.IsControl(sql[i + 2])))
            {
                sb.Append("--");
                i += 2;
                while (i < len && sql[i] != '\n') sb.Append(sql[i++]);
                continue;
            }

            // Hash line comment: #
            if (c == '#')
            {
                sb.Append(c);
                i++;
                while (i < len && sql[i] != '\n') sb.Append(sql[i++]);
                continue;
            }

            // Block comment: /* ... */
            if (c == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                sb.Append("/*");
                i += 2;
                while (i < len)
                {
                    if (sql[i] == '*' && i + 1 < len && sql[i + 1] == '/')
                    {
                        sb.Append("*/");
                        i += 2;
                        break;
                    }
                    sb.Append(sql[i++]);
                }
                continue;
            }

            // Parameter or @@system_variable
            if (c == '@')
            {
                if (i + 1 < len && sql[i + 1] == '@')
                {
                    sb.Append("@@");
                    i += 2;
                    while (i < len && IsParamPart(sql[i])) sb.Append(sql[i++]);
                    continue;
                }
                if (i + 1 < len && IsParamStart(sql[i + 1]))
                {
                    int start = i + 1;
                    int end = start + 1;
                    while (end < len && IsParamPart(sql[end])) end++;
                    string name = sql[start..end];
                    if (lookup.TryGetValue(name, out object? paramVal))
                    {
                        sb.Append('?');
                        bound.Add(paramVal);
                        i = end;
                        continue;
                    }
                }
            }

            sb.Append(c);
            i++;
        }

        return (sb.ToString(), bound.ToArray());
    }

    private static bool IsParamStart(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_' || c == '$';

    private static bool IsParamPart(char c) =>
        IsParamStart(c) || (c >= '0' && c <= '9');

    private static WebLingoDatabaseException Invalid(string message) =>
        new(WebLingoDatabaseErrorKind.Invalid, message);

    private static WebLingoDatabaseException Failed(string message) =>
        new(WebLingoDatabaseErrorKind.Failed, message);

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n").Replace("\r", "\n");

    private static WebLingoDatabaseException ParseErrorPacket(byte[] packet, bool protocol41)
    {
        if (packet.Length < 3) return Failed("MySQL error.");
        int pos = 3; // skip 0xFF and 2-byte error code
        if (protocol41 && pos < packet.Length && packet[pos] == (byte)'#')
        {
            pos += Math.Min(6, packet.Length - pos); // '#' + 5-byte SQLSTATE
        }
        string msg = pos < packet.Length
            ? Encoding.UTF8.GetString(packet, pos, packet.Length - pos)
            : "MySQL error";
        msg = NormalizeLineEndings(msg);
        if (msg.Length > 0 && !msg.EndsWith('.')) msg += ".";
        return Failed(msg);
    }

    private static string ReadNullTerminatedUtf8(byte[] data, ref int pos)
    {
        int start = pos;
        while (pos < data.Length && data[pos] != 0) pos++;
        string text = Encoding.UTF8.GetString(data, start, pos - start);
        if (pos < data.Length && data[pos] == 0) pos++;
        return text;
    }

    private static void WriteNullTerminatedUtf8(Stream stream, string text)
    {
        if (text.Length > 0)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }
        stream.WriteByte(0);
    }

    private static void WriteUInt16LE(Stream stream, ushort value)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(buf, value);
        stream.Write(buf);
    }

    private static void WriteUInt32LE(Stream stream, uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
        stream.Write(buf);
    }

    private static void WriteInt64LE(Stream stream, long value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buf, value);
        stream.Write(buf);
    }

    private static void WriteLengthEncodedInt(Stream stream, ulong value)
    {
        if (value < 251)
        {
            stream.WriteByte((byte)value);
        }
        else if (value < 0x1_0000)
        {
            stream.WriteByte(0xFC);
            WriteUInt16LE(stream, (ushort)value);
        }
        else if (value < 0x100_0000)
        {
            stream.WriteByte(0xFD);
            stream.WriteByte((byte)(value & 0xFF));
            stream.WriteByte((byte)((value >> 8) & 0xFF));
            stream.WriteByte((byte)((value >> 16) & 0xFF));
        }
        else
        {
            stream.WriteByte(0xFE);
            Span<byte> buf = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(buf, value);
            stream.Write(buf);
        }
    }

    private static void WriteLengthEncodedBytes(Stream stream, byte[] bytes)
    {
        WriteLengthEncodedInt(stream, (ulong)bytes.Length);
        if (bytes.Length > 0) stream.Write(bytes, 0, bytes.Length);
    }

    private static ulong ReadLengthEncodedInt(byte[] data, ref int pos)
    {
        if (pos >= data.Length) throw Failed("unexpected end of MySQL packet.");
        byte first = data[pos++];
        if (first < 0xFB) return first;
        if (first == 0xFC)
        {
            ulong val = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2));
            pos += 2;
            return val;
        }
        if (first == 0xFD)
        {
            ulong val = (ulong)data[pos] | ((ulong)data[pos + 1] << 8) | ((ulong)data[pos + 2] << 16);
            pos += 3;
            return val;
        }
        if (first == 0xFE)
        {
            ulong val = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(pos, 8));
            pos += 8;
            return val;
        }
        throw Failed($"unexpected length-encoded integer marker 0x{first:X2}.");
    }

    private static string ReadLengthEncodedString(byte[] data, ref int pos)
    {
        int len = checked((int)ReadLengthEncodedInt(data, ref pos));
        if (len == 0) return "";
        string text = Encoding.UTF8.GetString(data, pos, len);
        pos += len;
        return text;
    }

    private static void SkipLengthEncodedString(byte[] data, ref int pos)
    {
        int len = checked((int)ReadLengthEncodedInt(data, ref pos));
        pos += len;
    }

    private readonly record struct ColumnMeta(
        string Name,
        ushort CharacterSet,
        uint ColumnLength,
        byte ColumnType,
        ushort Flags,
        byte Decimals)
    {
        public bool IsUnsigned => (Flags & UnsignedFlag) != 0;
        public bool IsBinary => CharacterSet == CharsetBinary || ColumnType == TypeGeometry;
    }

    private static ColumnMeta ParseColumnDefinition(byte[] packet)
    {
        int pos = 0;
        SkipLengthEncodedString(packet, ref pos); // catalog
        SkipLengthEncodedString(packet, ref pos); // schema
        SkipLengthEncodedString(packet, ref pos); // table
        SkipLengthEncodedString(packet, ref pos); // org_table
        string name = ReadLengthEncodedString(packet, ref pos);
        SkipLengthEncodedString(packet, ref pos); // org_name

        _ = ReadLengthEncodedInt(packet, ref pos); // fixed length fields (0x0C)
        ushort charset = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(pos, 2));
        pos += 2;
        uint colLen = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(pos, 4));
        pos += 4;
        byte colType = packet[pos++];
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(pos, 2));
        pos += 2;
        byte decimals = pos < packet.Length ? packet[pos++] : (byte)0;

        return new ColumnMeta(name, charset, colLen, colType, flags, decimals);
    }

    private static (ulong AffectedRows, ulong LastInsertId, ushort StatusFlags) ParseOkPacket(byte[] packet)
    {
        int pos = 1; // skip 0x00 or 0xFE
        ulong affected = ReadLengthEncodedInt(packet, ref pos);
        ulong lastId = ReadLengthEncodedInt(packet, ref pos);
        ushort status = pos + 2 <= packet.Length
            ? BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(pos, 2))
            : (ushort)0;
        return (affected, lastId, status);
    }

    private static bool IsEndOfRowsPacket(byte[] packet, bool deprecateEof, out ushort statusFlags)
    {
        statusFlags = 0;
        if (packet.Length == 0 || packet[0] != 0xFE || packet.Length >= 9) return false;

        if (deprecateEof)
        {
            (_, _, statusFlags) = ParseOkPacket(packet);
        }
        else if (packet.Length >= 5)
        {
            statusFlags = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(3, 2));
        }
        return true;
    }

    private static object?[] DecodeTextRow(byte[] packet, ColumnMeta[] columns, bool treatTinyAsBoolean)
    {
        var row = new object?[columns.Length];
        int pos = 0;
        for (int i = 0; i < columns.Length; i++)
        {
            if (pos >= packet.Length) throw Failed("truncated MySQL text row packet.");
            if (packet[pos] == 0xFB)
            {
                pos++;
                row[i] = null;
                continue;
            }
            int len = checked((int)ReadLengthEncodedInt(packet, ref pos));
            row[i] = DecodeTextValue(packet, pos, len, columns[i], treatTinyAsBoolean);
            pos += len;
        }
        return row;
    }

    private static object? DecodeTextValue(byte[] data, int offset, int length, ColumnMeta col, bool treatTinyAsBoolean)
    {
        switch (col.ColumnType)
        {
            case TypeNull:
                return null;

            case TypeTiny:
            {
                string s = Encoding.UTF8.GetString(data, offset, length);
                long v = long.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture);
                if (treatTinyAsBoolean && col.ColumnLength == 1 && !col.IsUnsigned) return v != 0;
                return v;
            }

            case TypeShort:
            case TypeLong:
            case TypeInt24:
            case TypeYear:
            {
                string s = Encoding.UTF8.GetString(data, offset, length);
                return long.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture);
            }

            case TypeLongLong:
            {
                string s = Encoding.UTF8.GetString(data, offset, length);
                if (col.IsUnsigned)
                {
                    ulong u = ulong.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture);
                    if (u <= long.MaxValue) return (long)u;
                    return (decimal)u;
                }
                return long.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture);
            }

            case TypeFloat:
            {
                string s = Encoding.UTF8.GetString(data, offset, length);
                return (double)float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            case TypeDouble:
            {
                string s = Encoding.UTF8.GetString(data, offset, length);
                return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            case TypeDecimal:
            case TypeNewDecimal:
            {
                string s = Encoding.UTF8.GetString(data, offset, length);
                return decimal.Parse(s, NumberStyles.Number, CultureInfo.InvariantCulture);
            }

            case TypeDate:
            case TypeNewDate:
            case TypeDateTime:
            case TypeDateTime2:
            case TypeTimestamp:
            case TypeTimestamp2:
            {
                string s = Encoding.UTF8.GetString(data, offset, length);
                return ParseMySqlDateText(s);
            }

            case TypeBit:
            {
                if (length > 8)
                {
                    byte[] raw = new byte[length];
                    Buffer.BlockCopy(data, offset, raw, 0, length);
                    return raw;
                }
                ulong bits = 0;
                for (int b = 0; b < length; b++) bits = (bits << 8) | data[offset + b];
                if (bits <= long.MaxValue) return (long)bits;
                return (decimal)bits;
            }

            case TypeJson:
            case TypeEnum:
            case TypeSet:
            case TypeTime:
            case TypeTime2:
                return Encoding.UTF8.GetString(data, offset, length);

            default:
                if (col.IsBinary)
                {
                    byte[] raw = new byte[length];
                    if (length > 0) Buffer.BlockCopy(data, offset, raw, 0, length);
                    return raw;
                }
                return Encoding.UTF8.GetString(data, offset, length);
        }
    }

    private static object?[] DecodeBinaryRow(byte[] packet, ColumnMeta[] columns, bool treatTinyAsBoolean)
    {
        if (packet.Length == 0 || packet[0] != 0x00)
            throw Failed("invalid MySQL binary row packet header.");

        int bitmapLen = (columns.Length + 7 + 2) / 8;
        int pos = 1 + bitmapLen;
        if (pos > packet.Length) throw Failed("truncated MySQL binary row null bitmap.");

        var row = new object?[columns.Length];
        for (int i = 0; i < columns.Length; i++)
        {
            int bitPos = i + 2;
            bool isNull = (packet[1 + (bitPos >> 3)] & (1 << (bitPos & 7))) != 0;
            if (isNull)
            {
                row[i] = null;
                continue;
            }
            row[i] = DecodeBinaryValue(packet, ref pos, columns[i], treatTinyAsBoolean);
        }
        return row;
    }

    private static object? DecodeBinaryValue(byte[] data, ref int pos, ColumnMeta col, bool treatTinyAsBoolean)
    {
        switch (col.ColumnType)
        {
            case TypeNull:
                return null;

            case TypeTiny:
            {
                byte raw = data[pos++];
                if (treatTinyAsBoolean && col.ColumnLength == 1 && !col.IsUnsigned) return raw != 0;
                return col.IsUnsigned ? (long)raw : (long)unchecked((sbyte)raw);
            }

            case TypeShort:
            case TypeYear:
            {
                ushort u = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2));
                pos += 2;
                return (col.IsUnsigned || col.ColumnType == TypeYear) ? (long)u : (long)unchecked((short)u);
            }

            case TypeLong:
            case TypeInt24:
            {
                uint u = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
                pos += 4;
                return col.IsUnsigned ? (long)u : (long)unchecked((int)u);
            }

            case TypeLongLong:
            {
                ulong u = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(pos, 8));
                pos += 8;
                if (col.IsUnsigned)
                {
                    if (u <= long.MaxValue) return (long)u;
                    return (decimal)u;
                }
                return unchecked((long)u);
            }

            case TypeFloat:
            {
                int bits = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4));
                pos += 4;
                return (double)BitConverter.Int32BitsToSingle(bits);
            }

            case TypeDouble:
            {
                long bits = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(pos, 8));
                pos += 8;
                return BitConverter.Int64BitsToDouble(bits);
            }

            case TypeDecimal:
            case TypeNewDecimal:
            {
                string s = ReadLengthEncodedString(data, ref pos);
                return decimal.Parse(s, NumberStyles.Number, CultureInfo.InvariantCulture);
            }

            case TypeDate:
            case TypeNewDate:
            case TypeDateTime:
            case TypeDateTime2:
            case TypeTimestamp:
            case TypeTimestamp2:
            {
                byte len = data[pos++];
                if (len == 0) return DateTimeOffset.MinValue;
                int year = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2));
                int month = data[pos + 2];
                int day = data[pos + 3];
                int hour = 0, minute = 0, second = 0;
                uint microsecond = 0;
                if (len >= 7)
                {
                    hour = data[pos + 4];
                    minute = data[pos + 5];
                    second = data[pos + 6];
                }
                if (len >= 11)
                {
                    microsecond = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 7, 4));
                }
                pos += len;
                if (year == 0 || month == 0 || day == 0) return DateTimeOffset.MinValue;
                var dt = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local)
                    .AddTicks(microsecond * 10L);
                return new DateTimeOffset(dt);
            }

            case TypeTime:
            case TypeTime2:
            {
                byte len = data[pos++];
                if (len == 0) return "00:00:00";
                bool neg = data[pos] != 0;
                uint days = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 1, 4));
                byte hour = data[pos + 5];
                byte minute = data[pos + 6];
                byte second = data[pos + 7];
                uint micro = len >= 12 ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 8, 4)) : 0u;
                pos += len;
                ulong totalHours = (ulong)days * 24u + hour;
                string sign = neg ? "-" : "";
                return micro > 0
                    ? string.Format(CultureInfo.InvariantCulture, "{0}{1:00}:{2:00}:{3:00}.{4:000000}", sign, totalHours, minute, second, micro)
                    : string.Format(CultureInfo.InvariantCulture, "{0}{1:00}:{2:00}:{3:00}", sign, totalHours, minute, second);
            }

            case TypeBit:
            {
                int len = checked((int)ReadLengthEncodedInt(data, ref pos));
                if (len > 8)
                {
                    byte[] raw = new byte[len];
                    Buffer.BlockCopy(data, pos, raw, 0, len);
                    pos += len;
                    return raw;
                }
                ulong bits = 0;
                for (int b = 0; b < len; b++) bits = (bits << 8) | data[pos + b];
                pos += len;
                if (bits <= long.MaxValue) return (long)bits;
                return (decimal)bits;
            }

            case TypeJson:
            case TypeEnum:
            case TypeSet:
                return ReadLengthEncodedString(data, ref pos);

            default:
            {
                int len = checked((int)ReadLengthEncodedInt(data, ref pos));
                if (col.IsBinary)
                {
                    byte[] raw = new byte[len];
                    if (len > 0) Buffer.BlockCopy(data, pos, raw, 0, len);
                    pos += len;
                    return raw;
                }
                string text = len == 0 ? "" : Encoding.UTF8.GetString(data, pos, len);
                pos += len;
                return text;
            }
        }
    }

    private static DateTimeOffset ParseMySqlDateText(string text)
    {
        if (text.StartsWith("0000-00-00", StringComparison.Ordinal))
            return DateTimeOffset.MinValue;
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dto))
            return dto;
        throw Failed($"invalid MySQL date value '{text}'.");
    }

    private static byte[] BuildStmtExecutePacket(uint stmtId, object?[] parameters)
    {
        using var ms = new MemoryStream(64 + parameters.Length * 16);
        ms.WriteByte(ComStmtExecute);
        WriteUInt32LE(ms, stmtId);
        ms.WriteByte(0x00); // CURSOR_TYPE_NO_CURSOR
        WriteUInt32LE(ms, 1u); // iteration_count = 1

        if (parameters.Length > 0)
        {
            int nullBitmapLen = (parameters.Length + 7) / 8;
            byte[] nullBitmap = new byte[nullBitmapLen];
            for (int i = 0; i < parameters.Length; i++)
            {
                if (parameters[i] is null)
                {
                    nullBitmap[i >> 3] |= (byte)(1 << (i & 7));
                }
            }
            ms.Write(nullBitmap, 0, nullBitmap.Length);
            ms.WriteByte(0x01); // new_params_bind_flag = 1

            // Type descriptors
            for (int i = 0; i < parameters.Length; i++)
            {
                byte fieldType = parameters[i] switch
                {
                    null => TypeNull,
                    bool => TypeTiny,
                    long or int or short or sbyte or byte or ushort or uint => TypeLongLong,
                    double => TypeDouble,
                    float => TypeFloat,
                    decimal => TypeNewDecimal,
                    byte[] => TypeLongBlob,
                    DateTimeOffset => TypeDateTime,
                    _ => TypeVarString
                };
                ms.WriteByte(fieldType);
                ms.WriteByte(0x00); // signed
            }

            // Binary values
            for (int i = 0; i < parameters.Length; i++)
            {
                object? val = parameters[i];
                if (val is null) continue;

                switch (val)
                {
                    case bool b:
                        ms.WriteByte(b ? (byte)1 : (byte)0);
                        break;
                    case long l:
                        WriteInt64LE(ms, l);
                        break;
                    case int n:
                        WriteInt64LE(ms, n);
                        break;
                    case short s:
                        WriteInt64LE(ms, s);
                        break;
                    case sbyte sb:
                        WriteInt64LE(ms, sb);
                        break;
                    case byte ub:
                        WriteInt64LE(ms, ub);
                        break;
                    case ushort us:
                        WriteInt64LE(ms, us);
                        break;
                    case uint ui:
                        WriteInt64LE(ms, ui);
                        break;
                    case double d:
                        WriteInt64LE(ms, BitConverter.DoubleToInt64Bits(d));
                        break;
                    case float f:
                        WriteUInt32LE(ms, unchecked((uint)BitConverter.SingleToInt32Bits(f)));
                        break;
                    case decimal m:
                        WriteLengthEncodedBytes(ms, Encoding.UTF8.GetBytes(m.ToString(CultureInfo.InvariantCulture)));
                        break;
                    case byte[] bytes:
                        WriteLengthEncodedBytes(ms, bytes);
                        break;
                    case DateTimeOffset dto:
                        WriteBinaryDateTime(ms, dto.LocalDateTime);
                        break;
                    case string str:
                        WriteLengthEncodedBytes(ms, Encoding.UTF8.GetBytes(str));
                        break;
                    default:
                        string fallback = Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
                        WriteLengthEncodedBytes(ms, Encoding.UTF8.GetBytes(fallback));
                        break;
                }
            }
        }

        return ms.ToArray();
    }

    private static void WriteBinaryDateTime(Stream ms, DateTime dt)
    {
        uint microsecond = (uint)((dt.Ticks % TimeSpan.TicksPerSecond) / 10L);
        if (microsecond != 0)
        {
            ms.WriteByte(11);
            WriteUInt16LE(ms, (ushort)dt.Year);
            ms.WriteByte((byte)dt.Month);
            ms.WriteByte((byte)dt.Day);
            ms.WriteByte((byte)dt.Hour);
            ms.WriteByte((byte)dt.Minute);
            ms.WriteByte((byte)dt.Second);
            WriteUInt32LE(ms, microsecond);
        }
        else if (dt.Hour != 0 || dt.Minute != 0 || dt.Second != 0)
        {
            ms.WriteByte(7);
            WriteUInt16LE(ms, (ushort)dt.Year);
            ms.WriteByte((byte)dt.Month);
            ms.WriteByte((byte)dt.Day);
            ms.WriteByte((byte)dt.Hour);
            ms.WriteByte((byte)dt.Minute);
            ms.WriteByte((byte)dt.Second);
        }
        else
        {
            ms.WriteByte(4);
            WriteUInt16LE(ms, (ushort)dt.Year);
            ms.WriteByte((byte)dt.Month);
            ms.WriteByte((byte)dt.Day);
        }
    }

    private sealed class MySqlPool(int maxSize)
    {
        private readonly ConcurrentQueue<MySqlTransport> _idle = new();
        private readonly int _maxSize = maxSize;

        public MySqlTransport? TryAcquire()
        {
            while (_idle.TryDequeue(out var transport))
            {
                if (transport.IsBroken)
                {
                    transport.Dispose();
                    continue;
                }
                if (transport.TryPing())
                {
                    return transport;
                }
                transport.Dispose();
            }
            return null;
        }

        public void Return(MySqlTransport transport)
        {
            if (transport.IsBroken || _idle.Count >= _maxSize)
            {
                transport.SendQuitAndDispose();
                return;
            }
            _idle.Enqueue(transport);
        }
    }

    private sealed class MySqlTransport(TcpClient client, Stream stream) : IDisposable
    {
        private readonly TcpClient _client = client;
        private Stream _stream = stream;
        private readonly byte[] _readBuf = new byte[8192];
        private int _readPos;
        private int _readLen;
        private bool _disposed;

        public Stream Stream => _stream;
        public string ServerVersion { get; set; } = "";
        public bool DeprecateEof { get; set; }
        public bool IsTls { get; private set; }
        public bool IsBroken { get; set; }

        public void UpgradeStream(Stream newStream, bool isTls)
        {
            _stream = newStream;
            IsTls = isTls;
            _readPos = 0;
            _readLen = 0;
        }

        public void SetTimeoutSeconds(int seconds)
        {
            int ms = seconds > 0 ? seconds * 1000 : Timeout.Infinite;
            _stream.ReadTimeout = ms;
            _stream.WriteTimeout = ms;
        }

        public bool TryPing()
        {
            try
            {
                WritePacket([ComPing], 0);
                byte[] reply = ReadPacket(out _);
                return reply.Length > 0 && reply[0] == 0x00;
            }
            catch
            {
                IsBroken = true;
                return false;
            }
        }

        public void SendStmtClose(uint stmtId)
        {
            byte[] payload = new byte[5];
            payload[0] = ComStmtClose;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(1, 4), stmtId);
            WritePacket(payload, 0);
        }

        public void SendQuitAndDispose()
        {
            if (!_disposed && !IsBroken)
            {
                try { WritePacket([ComQuit], 0); } catch { }
            }
            Dispose();
        }

        public void WritePacket(byte[] payload, byte startSeq)
        {
            Span<byte> header = stackalloc byte[4];
            byte seq = startSeq;
            int offset = 0;
            do
            {
                int chunk = Math.Min(payload.Length - offset, MaxPacketPayload);
                header[0] = (byte)(chunk & 0xFF);
                header[1] = (byte)((chunk >> 8) & 0xFF);
                header[2] = (byte)((chunk >> 16) & 0xFF);
                header[3] = seq;
                seq = unchecked((byte)(seq + 1));

                _stream.Write(header);
                if (chunk > 0) _stream.Write(payload, offset, chunk);
                offset += chunk;

                if (chunk < MaxPacketPayload) break;
            }
            while (true);
            _stream.Flush();
        }

        public byte[] ReadPacket(out byte lastSeq)
        {
            Span<byte> header = stackalloc byte[4];
            ReadExact(header);
            int length = header[0] | (header[1] << 8) | (header[2] << 16);
            lastSeq = header[3];

            if (length < MaxPacketPayload)
            {
                byte[] single = new byte[length];
                if (length > 0) ReadExact(single);
                return single;
            }

            using var ms = new MemoryStream(length + 4096);
            byte[] chunkBuf = new byte[length];
            ReadExact(chunkBuf);
            ms.Write(chunkBuf, 0, length);

            while (length == MaxPacketPayload)
            {
                ReadExact(header);
                length = header[0] | (header[1] << 8) | (header[2] << 16);
                lastSeq = header[3];
                if (length > 0)
                {
                    if (chunkBuf.Length < length) chunkBuf = new byte[length];
                    ReadExact(chunkBuf.AsSpan(0, length));
                    ms.Write(chunkBuf, 0, length);
                }
            }
            return ms.ToArray();
        }

        private void ReadExact(Span<byte> dest)
        {
            int filled = 0;
            while (filled < dest.Length)
            {
                int avail = _readLen - _readPos;
                if (avail > 0)
                {
                    int take = Math.Min(avail, dest.Length - filled);
                    _readBuf.AsSpan(_readPos, take).CopyTo(dest.Slice(filled, take));
                    _readPos += take;
                    filled += take;
                    continue;
                }
                int n = _stream.Read(_readBuf, 0, _readBuf.Length);
                if (n <= 0)
                {
                    IsBroken = true;
                    throw new IOException("the MySQL server closed the connection unexpectedly.");
                }
                _readPos = 0;
                _readLen = n;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _stream.Dispose(); } catch { }
            try { _client.Dispose(); } catch { }
        }
    }

    private sealed class MySqlNativeConnection(
        MySqlTransport transport,
        MySqlOptions options,
        MySqlPool? pool,
        NativeConnectionGate? gate)
        : IWebLingoStreamingDatabaseConnection
    {
        private readonly object _gate = new();
        private MySqlTransport? _transport = transport;
        private readonly MySqlOptions _options = options;
        private readonly MySqlPool? _pool = pool;
        private readonly NativeConnectionGate? _connGate = gate;
        private bool _inTransaction;
        private MySqlCursor? _cursor;
        private bool _closed;

        public string Provider => "mysql";
        public string ServerVersion { get; } = transport.ServerVersion;

        public WebLingoDatabaseRows Query(string sql, IReadOnlyList<KeyValuePair<string, object?>> values, int? timeoutSeconds)
            => Run(() =>
            {
                ApplyTimeout(timeoutSeconds);
                var (rewritten, parameters) = RewriteParameters(sql, values);
                if (parameters.Length == 0)
                {
                    return QueryText(rewritten);
                }
                return QueryPrepared(rewritten, parameters);
            });

        public IWebLingoDatabaseCursor OpenRows(string sql, IReadOnlyList<KeyValuePair<string, object?>> values, int? timeoutSeconds)
            => Run(() =>
            {
                ApplyTimeout(timeoutSeconds);
                var (rewritten, parameters) = RewriteParameters(sql, values);
                if (parameters.Length == 0)
                {
                    return OpenRowsText(rewritten);
                }
                return OpenRowsPrepared(rewritten, parameters);
            });

        public long Execute(string sql, IReadOnlyList<KeyValuePair<string, object?>> values, int? timeoutSeconds)
            => Run(() =>
            {
                ApplyTimeout(timeoutSeconds);
                var (rewritten, parameters) = RewriteParameters(sql, values);
                if (parameters.Length == 0)
                {
                    return ExecuteText(rewritten);
                }
                return ExecutePrepared(rewritten, parameters);
            });

        public void Begin(string? isolation) => Run(() =>
        {
            if (_inTransaction) throw Invalid("a transaction is open already: a connection's transactions do not nest");
            ApplyTimeout(null);
            switch (isolation)
            {
                case null:
                    ExecuteText("START TRANSACTION");
                    break;
                case "readUncommitted":
                    ExecuteText("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED");
                    ExecuteText("START TRANSACTION");
                    break;
                case "readCommitted":
                    ExecuteText("SET TRANSACTION ISOLATION LEVEL READ COMMITTED");
                    ExecuteText("START TRANSACTION");
                    break;
                case "repeatableRead":
                    ExecuteText("SET TRANSACTION ISOLATION LEVEL REPEATABLE READ");
                    ExecuteText("START TRANSACTION");
                    break;
                case "serializable":
                    ExecuteText("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE");
                    ExecuteText("START TRANSACTION");
                    break;
                case "snapshot":
                    ExecuteText("SET TRANSACTION ISOLATION LEVEL REPEATABLE READ");
                    ExecuteText("START TRANSACTION WITH CONSISTENT SNAPSHOT");
                    break;
                default:
                    throw Invalid($"'{isolation}' is not an isolation");
            }
            _inTransaction = true;
            return true;
        });

        public void Commit() => Run(() =>
        {
            if (!_inTransaction) throw Invalid("no transaction is open to commit");
            _inTransaction = false;
            ApplyTimeout(null);
            ExecuteText("COMMIT");
            return true;
        });

        public void Rollback() => Run(() =>
        {
            if (!_inTransaction) throw Invalid("no transaction is open to roll back");
            _inTransaction = false;
            ApplyTimeout(null);
            ExecuteText("ROLLBACK");
            return true;
        });

        public void Dispose()
        {
            bool released = false;
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                released = true;

                try { _cursor?.Dispose(); } catch { if (_transport is not null) _transport.IsBroken = true; }

                if (_inTransaction && _transport is not null && !_transport.IsBroken)
                {
                    _inTransaction = false;
                    try
                    {
                        ApplyTimeout(null);
                        ExecuteText("ROLLBACK");
                    }
                    catch
                    {
                        _transport.IsBroken = true;
                    }
                }
                else
                {
                    _inTransaction = false;
                }

                var t = _transport;
                _transport = null;
                if (t is not null)
                {
                    if (_pool is not null && !t.IsBroken) _pool.Return(t);
                    else t.SendQuitAndDispose();
                }
            }
            if (released) _connGate?.Leave();
        }

        private void ApplyTimeout(int? timeoutSeconds)
        {
            int seconds = timeoutSeconds ?? _options.DefaultCommandTimeoutSeconds;
            _transport!.SetTimeoutSeconds(seconds);
        }

        private T Run<T>(Func<T> operation, bool readingCursor = false)
        {
            lock (_gate)
            {
                if (_closed || _transport is null) throw Invalid("the database is closed");
                if (!readingCursor && _cursor is not null) throw Invalid("a row cursor is open: finish or dispose it first");
                try
                {
                    return operation();
                }
                catch (WebLingoDatabaseException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or SocketException)
                {
                    if (_transport is not null) _transport.IsBroken = true;
                    throw Failed(NormalizeLineEndings(ex.Message));
                }
            }
        }

        private void SendComQuery(string sql)
        {
            byte[] sqlBytes = Encoding.UTF8.GetBytes(sql);
            byte[] payload = new byte[1 + sqlBytes.Length];
            payload[0] = ComQuery;
            Buffer.BlockCopy(sqlBytes, 0, payload, 1, sqlBytes.Length);
            _transport!.WritePacket(payload, 0);
        }

        private WebLingoDatabaseRows QueryText(string sql)
        {
            SendComQuery(sql);
            return ReadFullResultSet(isBinary: false);
        }

        private long ExecuteText(string sql)
        {
            SendComQuery(sql);
            return ReadNonQueryResult();
        }

        private IWebLingoDatabaseCursor OpenRowsText(string sql)
        {
            SendComQuery(sql);
            return OpenCursorFromStream(isBinary: false, stmtId: 0);
        }

        private (uint StmtId, int NumParams) PrepareStatement(string sql)
        {
            var t = _transport!;
            byte[] sqlBytes = Encoding.UTF8.GetBytes(sql);
            byte[] payload = new byte[1 + sqlBytes.Length];
            payload[0] = ComStmtPrepare;
            Buffer.BlockCopy(sqlBytes, 0, payload, 1, sqlBytes.Length);
            t.WritePacket(payload, 0);

            byte[] resp = t.ReadPacket(out _);
            if (resp.Length == 0) throw Failed("unexpected end of MySQL stream.");
            if (resp[0] == 0xFF) throw ParseErrorPacket(resp, protocol41: true);
            if (resp[0] != 0x00 || resp.Length < 12)
                throw Failed("invalid COM_STMT_PREPARE_OK packet.");

            uint stmtId = BinaryPrimitives.ReadUInt32LittleEndian(resp.AsSpan(1, 4));
            ushort numCols = BinaryPrimitives.ReadUInt16LittleEndian(resp.AsSpan(5, 2));
            ushort numParams = BinaryPrimitives.ReadUInt16LittleEndian(resp.AsSpan(7, 2));

            if (numParams > 0)
            {
                for (int i = 0; i < numParams; i++) _ = t.ReadPacket(out _);
                if (!t.DeprecateEof) _ = t.ReadPacket(out _);
            }
            if (numCols > 0)
            {
                for (int i = 0; i < numCols; i++) _ = t.ReadPacket(out _);
                if (!t.DeprecateEof) _ = t.ReadPacket(out _);
            }
            return (stmtId, numParams);
        }

        private WebLingoDatabaseRows QueryPrepared(string sql, object?[] parameters)
        {
            var (stmtId, _) = PrepareStatement(sql);
            try
            {
                byte[] execPacket = BuildStmtExecutePacket(stmtId, parameters);
                _transport!.WritePacket(execPacket, 0);
                return ReadFullResultSet(isBinary: true);
            }
            finally
            {
                TryCloseStmt(stmtId);
            }
        }

        private long ExecutePrepared(string sql, object?[] parameters)
        {
            var (stmtId, _) = PrepareStatement(sql);
            try
            {
                byte[] execPacket = BuildStmtExecutePacket(stmtId, parameters);
                _transport!.WritePacket(execPacket, 0);
                return ReadNonQueryResult();
            }
            finally
            {
                TryCloseStmt(stmtId);
            }
        }

        private IWebLingoDatabaseCursor OpenRowsPrepared(string sql, object?[] parameters)
        {
            var (stmtId, _) = PrepareStatement(sql);
            try
            {
                byte[] execPacket = BuildStmtExecutePacket(stmtId, parameters);
                _transport!.WritePacket(execPacket, 0);
                return OpenCursorFromStream(isBinary: true, stmtId: stmtId);
            }
            catch
            {
                TryCloseStmt(stmtId);
                throw;
            }
        }

        private void TryCloseStmt(uint stmtId)
        {
            if (stmtId == 0 || _transport is null || _transport.IsBroken) return;
            try { _transport.SendStmtClose(stmtId); }
            catch { _transport.IsBroken = true; }
        }

        private WebLingoDatabaseRows ReadFullResultSet(bool isBinary)
        {
            var t = _transport!;
            string[]? resultCols = null;
            object?[][]? resultRows = null;

            while (true)
            {
                byte[] first = t.ReadPacket(out _);
                if (first.Length == 0) throw Failed("unexpected end of MySQL stream.");
                if (first[0] == 0xFF) throw ParseErrorPacket(first, protocol41: true);
                if (first[0] == 0xFB) throw Failed("LOAD DATA LOCAL INFILE is not supported.");

                ushort statusFlags;
                if (first[0] == 0x00)
                {
                    (_, _, statusFlags) = ParseOkPacket(first);
                }
                else
                {
                    int pos = 0;
                    int colCount = checked((int)ReadLengthEncodedInt(first, ref pos));
                    var metas = ReadColumnMetadata(colCount);
                    var colNames = new string[colCount];
                    for (int i = 0; i < colCount; i++) colNames[i] = metas[i].Name;

                    var rows = new List<object?[]>();
                    try
                    {
                        while (true)
                        {
                            byte[] pkt = t.ReadPacket(out _);
                            if (pkt.Length == 0) throw Failed("unexpected end of MySQL resultset.");
                            if (pkt[0] == 0xFF) throw ParseErrorPacket(pkt, protocol41: true);
                            if (IsEndOfRowsPacket(pkt, t.DeprecateEof, out statusFlags)) break;

                            rows.Add(isBinary
                                ? DecodeBinaryRow(pkt, metas, _options.TreatTinyAsBoolean)
                                : DecodeTextRow(pkt, metas, _options.TreatTinyAsBoolean));
                        }
                        resultCols = colNames;
                        resultRows = rows.ToArray();
                    }
                    finally
                    {
                        rows.Free();
                    }
                }

                if ((statusFlags & ServerMoreResultsExists) == 0) break;
            }

            return new WebLingoDatabaseRows(resultCols ?? Array.Empty<string>(), resultRows ?? Array.Empty<object?[]>());
        }

        private long ReadNonQueryResult()
        {
            var t = _transport!;
            long totalAffected = 0;

            while (true)
            {
                byte[] first = t.ReadPacket(out _);
                if (first.Length == 0) throw Failed("unexpected end of MySQL stream.");
                if (first[0] == 0xFF) throw ParseErrorPacket(first, protocol41: true);
                if (first[0] == 0xFB) throw Failed("LOAD DATA LOCAL INFILE is not supported.");

                ushort statusFlags;
                if (first[0] == 0x00)
                {
                    var (affected, _, st) = ParseOkPacket(first);
                    statusFlags = st;
                    totalAffected += (long)affected;
                }
                else
                {
                    int pos = 0;
                    int colCount = checked((int)ReadLengthEncodedInt(first, ref pos));
                    _ = ReadColumnMetadata(colCount);
                    while (true)
                    {
                        byte[] pkt = t.ReadPacket(out _);
                        if (pkt.Length == 0) throw Failed("unexpected end of MySQL resultset.");
                        if (pkt[0] == 0xFF) throw ParseErrorPacket(pkt, protocol41: true);
                        if (IsEndOfRowsPacket(pkt, t.DeprecateEof, out statusFlags)) break;
                    }
                }

                if ((statusFlags & ServerMoreResultsExists) == 0) break;
            }

            return Math.Max(0L, totalAffected);
        }

        private IWebLingoDatabaseCursor OpenCursorFromStream(bool isBinary, uint stmtId)
        {
            var t = _transport!;
            byte[] first = t.ReadPacket(out _);
            if (first.Length == 0) throw Failed("unexpected end of MySQL stream.");
            if (first[0] == 0xFF) throw ParseErrorPacket(first, protocol41: true);
            if (first[0] == 0xFB) throw Failed("LOAD DATA LOCAL INFILE is not supported.");

            if (first[0] == 0x00)
            {
                var (_, _, statusFlags) = ParseOkPacket(first);
                DrainMoreResults(statusFlags);
                TryCloseStmt(stmtId);
                return _cursor = new MySqlCursor(this, Array.Empty<ColumnMeta>(), Array.Empty<string>(), isBinary, 0, exhausted: true);
            }

            int pos = 0;
            int colCount = checked((int)ReadLengthEncodedInt(first, ref pos));
            var metas = ReadColumnMetadata(colCount);
            var colNames = new string[colCount];
            for (int i = 0; i < colCount; i++) colNames[i] = metas[i].Name;

            return _cursor = new MySqlCursor(this, metas, colNames, isBinary, stmtId, exhausted: false);
        }

        private ColumnMeta[] ReadColumnMetadata(int colCount)
        {
            var t = _transport!;
            var metas = new ColumnMeta[colCount];
            for (int i = 0; i < colCount; i++)
            {
                byte[] colPkt = t.ReadPacket(out _);
                if (colPkt.Length > 0 && colPkt[0] == 0xFF) throw ParseErrorPacket(colPkt, protocol41: true);
                metas[i] = ParseColumnDefinition(colPkt);
            }
            if (!t.DeprecateEof)
            {
                byte[] eof = t.ReadPacket(out _);
                if (eof.Length > 0 && eof[0] == 0xFF) throw ParseErrorPacket(eof, protocol41: true);
            }
            return metas;
        }

        private void DrainMoreResults(ushort statusFlags)
        {
            var t = _transport!;
            while ((statusFlags & ServerMoreResultsExists) != 0)
            {
                byte[] first = t.ReadPacket(out _);
                if (first.Length == 0) break;
                if (first[0] == 0xFF) throw ParseErrorPacket(first, protocol41: true);
                if (first[0] == 0x00)
                {
                    (_, _, statusFlags) = ParseOkPacket(first);
                    continue;
                }
                int pos = 0;
                int colCount = checked((int)ReadLengthEncodedInt(first, ref pos));
                _ = ReadColumnMetadata(colCount);
                while (true)
                {
                    byte[] pkt = t.ReadPacket(out _);
                    if (pkt.Length == 0) return;
                    if (pkt[0] == 0xFF) throw ParseErrorPacket(pkt, protocol41: true);
                    if (IsEndOfRowsPacket(pkt, t.DeprecateEof, out statusFlags)) break;
                }
            }
        }

        private sealed class MySqlCursor(
            MySqlNativeConnection owner,
            ColumnMeta[] metas,
            string[] columns,
            bool isBinary,
            uint stmtId,
            bool exhausted)
            : IWebLingoDatabaseCursor
        {
            private bool _exhausted = exhausted;
            private uint _stmtId = stmtId;

            public IReadOnlyList<string> Columns => columns;

            public object?[]? Next() => owner.Run<object?[]?>(() =>
            {
                if (owner._cursor != this) return null;
                if (_exhausted)
                {
                    FinishCursor();
                    return null;
                }
                var t = owner._transport!;
                try
                {
                    byte[] pkt = t.ReadPacket(out _);
                    if (pkt.Length == 0) throw Failed("unexpected end of MySQL resultset.");
                    if (pkt[0] == 0xFF)
                    {
                        _exhausted = true;
                        throw ParseErrorPacket(pkt, protocol41: true);
                    }
                    if (IsEndOfRowsPacket(pkt, t.DeprecateEof, out ushort statusFlags))
                    {
                        _exhausted = true;
                        owner.DrainMoreResults(statusFlags);
                        FinishCursor();
                        return null;
                    }
                    return isBinary
                        ? DecodeBinaryRow(pkt, metas, owner._options.TreatTinyAsBoolean)
                        : DecodeTextRow(pkt, metas, owner._options.TreatTinyAsBoolean);
                }
                catch
                {
                    _exhausted = true;
                    FinishCursor();
                    throw;
                }
            }, readingCursor: true);

            public void Dispose()
            {
                lock (owner._gate)
                {
                    if (owner._cursor != this) return;
                    if (!_exhausted && owner._transport is not null && !owner._transport.IsBroken)
                    {
                        try
                        {
                            var t = owner._transport;
                            while (true)
                            {
                                byte[] pkt = t.ReadPacket(out _);
                                if (pkt.Length == 0 || pkt[0] == 0xFF) break;
                                if (IsEndOfRowsPacket(pkt, t.DeprecateEof, out ushort statusFlags))
                                {
                                    owner.DrainMoreResults(statusFlags);
                                    break;
                                }
                            }
                        }
                        catch
                        {
                            owner._transport.IsBroken = true;
                        }
                    }
                    _exhausted = true;
                    FinishCursor();
                }
            }

            private void FinishCursor()
            {
                if (owner._cursor == this) owner._cursor = null;
                uint id = _stmtId;
                _stmtId = 0;
                if (id != 0) owner.TryCloseStmt(id);
            }
        }
    }
}
