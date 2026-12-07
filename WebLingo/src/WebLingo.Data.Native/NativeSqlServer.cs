using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;
using WebLingo.Platform.Abstractions;

namespace WebLingo.Data.Native;

/// <summary>
/// Pure Native C# SQL Server TDS 7.4 wire-protocol driver (<c>sqlserver:</c>) over <see cref="TcpClient"/> and optional
/// TDS-framed <see cref="SslStream"/>, supporting SQL Server authentication, Windows Negotiate SSPI via
/// <c>secur32.dll</c>, <c>SQL_BATCH</c>, <c>sp_executesql</c> RPC with typed <c>@name</c> parameters, streaming cursors,
/// transactions with <c>ENVCHANGE</c> descriptor propagation, and connection pooling.
/// </summary>
internal static class NativeSqlServer
{
    private const uint TdsVersion74 = 0x74000004u;
    private const int DefaultPort = 1433;
    private const int DefaultPacketSize = 4096;
    private const int DefaultMaxPoolSize = 100;
    private const int DefaultConnectTimeoutSeconds = 15;
    private const int DefaultCommandTimeoutSeconds = 30;

    // TDS packet types
    private const byte PacketSqlBatch = 0x01;
    private const byte PacketRpcRequest = 0x03;
    private const byte PacketTabularResult = 0x04;
    private const byte PacketSspi = 0x11;
    private const byte PacketPreLogin = 0x12;
    private const byte PacketLogin7 = 0x14;

    // TDS packet status flags
    private const byte StatusNormal = 0x00;
    private const byte StatusEom = 0x01;

    // PRELOGIN tokens & encryption levels
    private const byte PreLoginVersion = 0x00;
    private const byte PreLoginEncryption = 0x01;
    private const byte PreLoginInstOpt = 0x02;
    private const byte PreLoginThreadId = 0x03;
    private const byte PreLoginMars = 0x04;
    private const byte PreLoginTerminator = 0xFF;

    private const byte EncryptOff = 0x00;
    private const byte EncryptOn = 0x01;
    private const byte EncryptNotSup = 0x02;
    private const byte EncryptReq = 0x03;

    // TDS response tokens
    private const byte TokenReturnStatus = 0x79;
    private const byte TokenColMetaData = 0x81;
    private const byte TokenError = 0xAA;
    private const byte TokenInfo = 0xAB;
    private const byte TokenReturnValue = 0xAC;
    private const byte TokenLoginAck = 0xAD;
    private const byte TokenFeatureExtAck = 0xAE;
    private const byte TokenOrder = 0xA9;
    private const byte TokenRow = 0xD1;
    private const byte TokenNbcRow = 0xD2;
    private const byte TokenEnvChange = 0xE3;
    private const byte TokenSessionState = 0xE4;
    private const byte TokenSspi = 0xED;
    private const byte TokenDone = 0xFD;
    private const byte TokenDoneProc = 0xFE;
    private const byte TokenDoneInProc = 0xFF;

    // DONE status flags
    private const ushort DoneMore = 0x0001;
    private const ushort DoneError = 0x0002;
    private const ushort DoneCount = 0x0010;

    // ENVCHANGE types
    private const byte EnvDatabase = 1;
    private const byte EnvLanguage = 2;
    private const byte EnvCharSet = 3;
    private const byte EnvPacketSize = 4;
    private const byte EnvBeginTransaction = 8;
    private const byte EnvCommitTransaction = 9;
    private const byte EnvRollbackTransaction = 10;
    private const byte EnvEnlistDtc = 17;
    private const byte EnvResetConnection = 18;

    // TDS data type IDs
    private const byte TypeNull = 0x1F;
    private const byte TypeImage = 0x22;
    private const byte TypeText = 0x23;
    private const byte TypeGuid = 0x24;
    private const byte TypeVarBinaryLegacy = 0x25;
    private const byte TypeIntN = 0x26;
    private const byte TypeVarCharLegacy = 0x27;
    private const byte TypeDate = 0x28;
    private const byte TypeTime = 0x29;
    private const byte TypeDateTime2 = 0x2A;
    private const byte TypeDateTimeOffset = 0x2B;
    private const byte TypeBinaryLegacy = 0x2D;
    private const byte TypeCharLegacy = 0x2F;
    private const byte TypeTinyInt = 0x30;
    private const byte TypeBit = 0x32;
    private const byte TypeSmallInt = 0x34;
    private const byte TypeDecimalLegacy = 0x37;
    private const byte TypeInt = 0x38;
    private const byte TypeSmallDateTime = 0x3A;
    private const byte TypeReal = 0x3B;
    private const byte TypeMoney = 0x3C;
    private const byte TypeDateTime = 0x3D;
    private const byte TypeFloat = 0x3E;
    private const byte TypeNumericLegacy = 0x3F;
    private const byte TypeNText = 0x63;
    private const byte TypeBitN = 0x68;
    private const byte TypeDecimalN = 0x6A;
    private const byte TypeNumericN = 0x6C;
    private const byte TypeFloatN = 0x6D;
    private const byte TypeMoneyN = 0x6E;
    private const byte TypeDateTimeN = 0x6F;
    private const byte TypeSmallMoney = 0x7A;
    private const byte TypeBigInt = 0x7F;
    private const byte TypeBigVarBin = 0xA5;
    private const byte TypeBigVarChar = 0xA7;
    private const byte TypeBigBinary = 0xAD;
    private const byte TypeBigChar = 0xAF;
    private const byte TypeNVarChar = 0xE7;
    private const byte TypeNChar = 0xEF;
    private const byte TypeXml = 0xF1;

    private const ushort PlpMarker = 0xFFFF;
    private const ulong PlpNull = 0xFFFFFFFFFFFFFFFFUL;
    private const ushort RpcProcIdSpExecuteSql = 10;

    // Default SQL_Latin1_General_CP1_CI_AS collation (5 bytes)
    private static readonly byte[] DefaultCollation = [0x09, 0x04, 0xD0, 0x00, 0x34];

    private static readonly long TicksAt1900 = new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).Ticks;
    private static readonly ConcurrentDictionary<string, ConnectionPool> s_pools = new(StringComparer.Ordinal);

    internal enum EncryptMode
    {
        Optional,
        Mandatory
    }

    internal sealed class SqlServerConfig
    {
        public string Host { get; init; } = "";
        public int Port { get; init; } = DefaultPort;
        public string InstanceName { get; init; } = "";
        public string ServerRaw { get; init; } = "";
        public string Database { get; init; } = "";
        public string UserId { get; init; } = "";
        public string Password { get; init; } = "";
        public bool IntegratedSecurity { get; init; }
        public EncryptMode Encrypt { get; init; } = EncryptMode.Optional;
        public bool TrustServerCertificate { get; init; }
        public bool Pooling { get; init; } = true;
        public int MaxPoolSize { get; init; } = DefaultMaxPoolSize;
        public int ConnectTimeoutSeconds { get; init; } = DefaultConnectTimeoutSeconds;
        public int CommandTimeoutSeconds { get; init; } = DefaultCommandTimeoutSeconds;
        public int PacketSize { get; init; } = DefaultPacketSize;
        public string ApplicationName { get; init; } = "WebLingo";
        public string WorkstationId { get; init; } = "";
        public string PoolKey { get; init; } = "";
    }

    internal static SqlServerConfig ParseConnectionString(string rest)
    {
        string serverRaw = "";
        string database = "";
        string userId = "";
        string password = "";
        bool integratedSecurity = false;
        EncryptMode encrypt = EncryptMode.Optional;
        bool trustServerCertificate = false;
        bool pooling = true;
        int maxPoolSize = DefaultMaxPoolSize;
        int connectTimeout = DefaultConnectTimeoutSeconds;
        int commandTimeout = DefaultCommandTimeoutSeconds;
        int packetSize = DefaultPacketSize;
        string appName = "WebLingo";
        string workstationId = "";

        foreach (var rawPart in SplitConnectionString(rest))
        {
            var part = rawPart.Trim();
            if (part.Length == 0) continue;
            int eq = part.IndexOf('=');
            if (eq <= 0)
                throw Invalid($"'{rest}' is not a SQL Server connection string: missing '=' in '{part}'");
            string key = part[..eq].Trim();
            string val = UnquoteValue(part[(eq + 1)..].Trim());

            if (KeyIs(key, "Server", "Data Source", "Address", "Addr", "Network Address"))
            {
                serverRaw = val;
            }
            else if (KeyIs(key, "Database", "Initial Catalog"))
            {
                database = val;
            }
            else if (KeyIs(key, "User ID", "UID", "User"))
            {
                userId = val;
            }
            else if (KeyIs(key, "Password", "PWD"))
            {
                password = val;
            }
            else if (KeyIs(key, "Integrated Security", "Trusted_Connection"))
            {
                integratedSecurity = ParseIntegratedSecurity(rest, key, val);
            }
            else if (KeyIs(key, "Encrypt"))
            {
                encrypt = ParseEncrypt(rest, val);
            }
            else if (KeyIs(key, "TrustServerCertificate", "Trust Server Certificate"))
            {
                trustServerCertificate = ParseBoolOption(rest, key, val);
            }
            else if (KeyIs(key, "Pooling"))
            {
                pooling = ParseBoolOption(rest, key, val);
            }
            else if (KeyIs(key, "Max Pool Size"))
            {
                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxPoolSize) || maxPoolSize < 1)
                    throw Invalid($"'{rest}' is not a SQL Server connection string: invalid Max Pool Size '{val}'");
            }
            else if (KeyIs(key, "Min Pool Size"))
            {
                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minPool) || minPool < 0)
                    throw Invalid($"'{rest}' is not a SQL Server connection string: invalid Min Pool Size '{val}'");
            }
            else if (KeyIs(key, "Connect Timeout", "Connection Timeout", "Timeout"))
            {
                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out connectTimeout) || connectTimeout < 0)
                    throw Invalid($"'{rest}' is not a SQL Server connection string: invalid Connect Timeout '{val}'");
            }
            else if (KeyIs(key, "Command Timeout"))
            {
                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out commandTimeout) || commandTimeout < 0)
                    throw Invalid($"'{rest}' is not a SQL Server connection string: invalid Command Timeout '{val}'");
            }
            else if (KeyIs(key, "Packet Size"))
            {
                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out packetSize) || packetSize < 512 || packetSize > 32767)
                    throw Invalid($"'{rest}' is not a SQL Server connection string: invalid Packet Size '{val}'");
            }
            else if (KeyIs(key, "Application Name", "App"))
            {
                appName = val;
            }
            else if (KeyIs(key, "Workstation ID", "WSID"))
            {
                workstationId = val;
            }
            else if (KeyIs(key, "MultipleActiveResultSets", "Persist Security Info", "ConnectRetryCount",
                         "ConnectRetryInterval", "ApplicationIntent", "MultiSubnetFailover",
                         "Column Encryption Setting", "Authentication", "Type System Version", "Enlist",
                         "Connection Lifetime", "Load Balance Timeout", "Replication", "Transaction Binding"))
            {
                // Accepted for compatibility with Microsoft.Data.SqlClient connection strings.
            }
            else
            {
                throw Invalid($"'{rest}' is not a SQL Server connection string: Keyword not supported: '{key}'.");
            }
        }

        if (serverRaw.Length == 0)
            throw Invalid("a SQL Server connection string names its server, as Server=name does");

        ParseServerAddress(serverRaw, rest, out string host, out int port, out string instanceName);

        if (workstationId.Length == 0)
        {
            try { workstationId = Environment.MachineName; }
            catch { workstationId = "localhost"; }
        }

        string poolKey = string.Concat(
            host.ToLowerInvariant(), "|",
            port.ToString(CultureInfo.InvariantCulture), "|",
            instanceName.ToLowerInvariant(), "|",
            database, "|",
            integratedSecurity ? "SSPI" : userId, "|",
            integratedSecurity ? "" : password, "|",
            encrypt == EncryptMode.Mandatory ? "E1" : "E0", "|",
            trustServerCertificate ? "T1" : "T0", "|",
            packetSize.ToString(CultureInfo.InvariantCulture));

        return new SqlServerConfig
        {
            Host = host,
            Port = port,
            InstanceName = instanceName,
            ServerRaw = serverRaw,
            Database = database,
            UserId = userId,
            Password = password,
            IntegratedSecurity = integratedSecurity,
            Encrypt = encrypt,
            TrustServerCertificate = trustServerCertificate,
            Pooling = pooling,
            MaxPoolSize = maxPoolSize,
            ConnectTimeoutSeconds = connectTimeout,
            CommandTimeoutSeconds = commandTimeout,
            PacketSize = packetSize,
            ApplicationName = appName,
            WorkstationId = workstationId,
            PoolKey = poolKey
        };
    }

    internal static IWebLingoStreamingDatabaseConnection Open(SqlServerConfig config, Action? onDisposeGate)
    {
        try
        {
            TdsSession? session = null;
            ConnectionPool? pool = config.Pooling
                ? s_pools.GetOrAdd(config.PoolKey, _ => new ConnectionPool(config.MaxPoolSize))
                : null;

            if (pool is not null)
            {
                while (pool.TryTake(out var candidate))
                {
                    if (candidate.IsHealthy)
                    {
                        session = candidate;
                        break;
                    }
                    candidate.Close();
                }
            }

            if (session is null)
            {
                session = TdsSession.Connect(config);
            }

            return new SqlServerNativeConnection(session, config, pool, onDisposeGate);
        }
        catch (WebLingoDatabaseException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed,
                $"the database cannot be opened: {NormalizeNewlines(ex.Message)}");
        }
    }

    private static List<string> SplitConnectionString(string text)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        char quote = '\0';
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                current.Append(c);
                if (c == quote)
                {
                    if (i + 1 < text.Length && text[i + 1] == quote)
                    {
                        current.Append(text[++i]);
                    }
                    else
                    {
                        quote = '\0';
                    }
                }
            }
            else if (c == '"' || c == '\'')
            {
                quote = c;
                current.Append(c);
            }
            else if (c == ';')
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts;
    }

    private static string UnquoteValue(string val)
    {
        if (val.Length >= 2)
        {
            if (val[0] == '"' && val[^1] == '"') return val[1..^1].Replace("\"\"", "\"");
            if (val[0] == '\'' && val[^1] == '\'') return val[1..^1].Replace("''", "'");
        }
        return val;
    }

    private static bool KeyIs(string key, params string[] names)
    {
        for (int i = 0; i < names.Length; i++)
        {
            if (key.Equals(names[i], StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool ParseIntegratedSecurity(string rest, string key, string val)
    {
        if (val.Equals("true", StringComparison.OrdinalIgnoreCase)
            || val.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || val.Equals("sspi", StringComparison.OrdinalIgnoreCase))
            return true;
        if (val.Equals("false", StringComparison.OrdinalIgnoreCase)
            || val.Equals("no", StringComparison.OrdinalIgnoreCase))
            return false;
        throw Invalid($"'{rest}' is not a SQL Server connection string: invalid {key} '{val}'");
    }

    private static EncryptMode ParseEncrypt(string rest, string val)
    {
        if (val.Equals("true", StringComparison.OrdinalIgnoreCase)
            || val.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || val.Equals("mandatory", StringComparison.OrdinalIgnoreCase)
            || val.Equals("strict", StringComparison.OrdinalIgnoreCase))
            return EncryptMode.Mandatory;
        if (val.Equals("false", StringComparison.OrdinalIgnoreCase)
            || val.Equals("no", StringComparison.OrdinalIgnoreCase)
            || val.Equals("optional", StringComparison.OrdinalIgnoreCase))
            return EncryptMode.Optional;
        throw Invalid($"'{rest}' is not a SQL Server connection string: invalid Encrypt '{val}'");
    }

    private static bool ParseBoolOption(string rest, string key, string val)
    {
        if (val.Equals("true", StringComparison.OrdinalIgnoreCase) || val.Equals("yes", StringComparison.OrdinalIgnoreCase))
            return true;
        if (val.Equals("false", StringComparison.OrdinalIgnoreCase) || val.Equals("no", StringComparison.OrdinalIgnoreCase))
            return false;
        throw Invalid($"'{rest}' is not a SQL Server connection string: invalid {key} '{val}'");
    }

    private static void ParseServerAddress(string serverRaw, string rest, out string host, out int port, out string instanceName)
    {
        string addr = serverRaw.Trim();
        if (addr.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
            addr = addr[4..].Trim();

        port = DefaultPort;
        instanceName = "";

        int comma = addr.LastIndexOf(',');
        if (comma >= 0)
        {
            string portPart = addr[(comma + 1)..].Trim();
            addr = addr[..comma].Trim();
            if (!int.TryParse(portPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port <= 0 || port > 65535)
                throw Invalid($"'{rest}' is not a SQL Server connection string: invalid port '{portPart}'");
        }

        int slash = addr.IndexOf('\\');
        if (slash >= 0)
        {
            instanceName = addr[(slash + 1)..].Trim();
            addr = addr[..slash].Trim();
        }

        if (addr.Length >= 2 && addr[0] == '[' && addr[^1] == ']')
            addr = addr[1..^1];

        if (addr.Length == 0 || addr == "." || addr.Equals("(local)", StringComparison.OrdinalIgnoreCase))
            addr = "localhost";

        host = addr;
    }

    private static WebLingoDatabaseException Invalid(string message) => new(WebLingoDatabaseErrorKind.Invalid, message);

    private static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n").Replace("\r", "\n");

    private sealed class ConnectionPool(int maxSize)
    {
        private readonly ConcurrentQueue<TdsSession> _idle = new();
        private int _count;

        public bool TryTake(out TdsSession session)
        {
            if (_idle.TryDequeue(out session!))
            {
                Interlocked.Decrement(ref _count);
                return true;
            }
            return false;
        }

        public void Return(TdsSession session)
        {
            if (!session.IsHealthy || session.TransactionDescriptor != 0)
            {
                session.Close();
                return;
            }
            if (Interlocked.Increment(ref _count) <= maxSize)
            {
                _idle.Enqueue(session);
            }
            else
            {
                Interlocked.Decrement(ref _count);
                session.Close();
            }
        }
    }

    private sealed class ColumnMeta
    {
        public string Name { get; init; } = "";
        public byte TypeId { get; init; }
        public ushort MaxLength { get; init; }
        public byte Precision { get; init; }
        public byte Scale { get; init; }
        public bool IsPlp { get; init; }
        public bool IsUtf8 { get; init; }
    }

    /// <summary>
    /// Wraps a TCP <see cref="NetworkStream"/> for the TDS PRELOGIN TLS handshake: during handshake, outgoing TLS
    /// records are framed inside TDS <c>PRELOGIN</c> (<c>0x12</c>) packets and incoming records are unwrapped from
    /// server TDS packets; once <see cref="HandshakeComplete"/> is set, reads and writes pass through directly.
    /// </summary>
    private sealed class TdsTlsStream(Stream inner, int packetSize) : Stream
    {
        private readonly Stream _inner = inner;
        private readonly int _maxPayload = Math.Max(512, packetSize) - 8;
        private byte[] _rxBuf = [];
        private int _rxPos;
        private int _rxLen;
        private byte _txPacketId = 1;
        public bool HandshakeComplete { get; set; }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => _inner.CanWrite;
        public override bool CanTimeout => _inner.CanTimeout;
        public override int ReadTimeout { get => _inner.ReadTimeout; set => _inner.ReadTimeout = value; }
        public override int WriteTimeout { get => _inner.WriteTimeout; set => _inner.WriteTimeout = value; }
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count <= 0) return 0;
            if (_rxPos < _rxLen)
            {
                int take = Math.Min(count, _rxLen - _rxPos);
                Buffer.BlockCopy(_rxBuf, _rxPos, buffer, offset, take);
                _rxPos += take;
                return take;
            }
            if (HandshakeComplete)
                return _inner.Read(buffer, offset, count);

            if (!ReadNextTdsPacket()) return 0;
            int n = Math.Min(count, _rxLen - _rxPos);
            Buffer.BlockCopy(_rxBuf, _rxPos, buffer, offset, n);
            _rxPos += n;
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0) return 0;
            if (_rxPos < _rxLen)
            {
                int take = Math.Min(buffer.Length, _rxLen - _rxPos);
                new ReadOnlySpan<byte>(_rxBuf, _rxPos, take).CopyTo(buffer);
                _rxPos += take;
                return take;
            }
            if (HandshakeComplete)
                return _inner.Read(buffer);

            if (!ReadNextTdsPacket()) return 0;
            int n = Math.Min(buffer.Length, _rxLen - _rxPos);
            new ReadOnlySpan<byte>(_rxBuf, _rxPos, n).CopyTo(buffer);
            _rxPos += n;
            return n;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count <= 0) return;
            if (HandshakeComplete)
            {
                _inner.Write(buffer, offset, count);
                return;
            }
            WriteFramed(new ReadOnlySpan<byte>(buffer, offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.Length == 0) return;
            if (HandshakeComplete)
            {
                _inner.Write(buffer);
                return;
            }
            WriteFramed(buffer);
        }

        private void WriteFramed(ReadOnlySpan<byte> data)
        {
            int pos = 0;
            while (pos < data.Length)
            {
                int chunk = Math.Min(_maxPayload, data.Length - pos);
                bool last = pos + chunk >= data.Length;
                int total = chunk + 8;
                var pkt = new byte[total];
                pkt[0] = PacketPreLogin;
                pkt[1] = last ? StatusEom : StatusNormal;
                pkt[2] = (byte)(total >> 8);
                pkt[3] = (byte)(total & 0xFF);
                pkt[4] = 0;
                pkt[5] = 0;
                pkt[6] = _txPacketId++;
                pkt[7] = 0;
                data.Slice(pos, chunk).CopyTo(new Span<byte>(pkt, 8, chunk));
                _inner.Write(pkt, 0, total);
                pos += chunk;
            }
            _inner.Flush();
        }

        private bool ReadNextTdsPacket()
        {
            var header = new byte[8];
            int got = ReadAtLeast(_inner, header, 0, 8);
            if (got == 0) return false;
            if (got < 8) throw new IOException("Unexpected EOF reading TDS TLS handshake header.");
            int totalLen = (header[2] << 8) | header[3];
            if (totalLen < 8) throw new IOException($"Invalid TDS packet length {totalLen} during TLS handshake.");
            int payloadLen = totalLen - 8;
            if (_rxBuf.Length < payloadLen) _rxBuf = new byte[payloadLen];
            if (payloadLen > 0)
            {
                int r = ReadAtLeast(_inner, _rxBuf, 0, payloadLen);
                if (r < payloadLen) throw new IOException("Unexpected EOF reading TDS TLS handshake payload.");
            }
            _rxPos = 0;
            _rxLen = payloadLen;
            return true;
        }

        private static int ReadAtLeast(Stream stream, byte[] buf, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int r = stream.Read(buf, offset + total, count - total);
                if (r <= 0) break;
                total += r;
            }
            return total;
        }

        protected override void Dispose(bool disposing)
        {
            // Inner stream lifecycle is owned by TdsSession.
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Windows SSPI Negotiate client over <c>secur32.dll</c> for SQL Server Integrated Security
    /// (<c>Integrated Security=true|SSPI</c> / <c>Trusted_Connection=true</c>).
    /// </summary>
    private sealed unsafe class SspiNegotiateClient : IDisposable
    {
#if MACOS
        public SspiNegotiateClient(string spn)
        {
            _ = spn;
            throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed,
                "Integrated Security (SSPI) is only supported on Windows.");
        }

        public byte[] Step(byte[]? serverToken)
        {
            _ = serverToken;
            throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed,
                "Integrated Security (SSPI) is only supported on Windows.");
        }

        public void Dispose() { }
#else
        private const uint SECPKG_CRED_OUTBOUND = 2;
        private const uint SECURITY_NATIVE_DREP = 0x10;
        private const uint ISC_REQ_ALLOCATE_MEMORY = 0x00000100;
        private const uint ISC_REQ_CONNECTION = 0x00000800;
        private const uint SECBUFFER_TOKEN = 2;
        private const int SEC_E_OK = 0;
        private const int SEC_I_CONTINUE_NEEDED = 0x00090312;

        [DllImport("secur32.dll")]
        private static extern int AcquireCredentialsHandleW(
            char* principal, char* package, uint credentialUse, void* logonId, void* authData,
            void* getKeyFn, void* getKeyArg, long* credential, long* expiry);

        [DllImport("secur32.dll")]
        private static extern int FreeCredentialsHandle(long* credential);

        [DllImport("secur32.dll")]
        private static extern int InitializeSecurityContextW(
            long* credential, long* context, char* targetName, uint contextReq, uint reserved1,
            uint targetDataRep, void* input, uint reserved2, long* newContext, void* output,
            uint* contextAttr, long* expiry);

        [DllImport("secur32.dll")]
        private static extern int DeleteSecurityContext(long* context);

        [DllImport("secur32.dll")]
        private static extern int FreeContextBuffer(void* contextBuffer);

        private readonly string _spn;
        private long _credLo, _credHi;
        private bool _hasCred;
        private long _ctxLo, _ctxHi;
        private bool _hasCtx;
        private bool _disposed;

        public SspiNegotiateClient(string spn)
        {
            if (!OperatingSystem.IsWindows())
                throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed,
                    "Integrated Security (SSPI) is only supported on Windows.");
            _spn = spn;
            long* cred = stackalloc long[2];
            long expiry = 0;
            string pkg = "Negotiate";
            int status;
            fixed (char* pPkg = pkg)
            {
                status = AcquireCredentialsHandleW(
                    null, pPkg, SECPKG_CRED_OUTBOUND, null, null, null, null, cred, &expiry);
            }
            if (status != SEC_E_OK)
                throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed,
                    $"SSPI AcquireCredentialsHandleW failed (0x{unchecked((uint)status):x8}).");
            _credLo = cred[0];
            _credHi = cred[1];
            _hasCred = true;
        }

        public byte[] Step(byte[]? serverToken)
        {
            long* cred = stackalloc long[2];
            cred[0] = _credLo;
            cred[1] = _credHi;
            long* ctx = stackalloc long[2];
            ctx[0] = _ctxLo;
            ctx[1] = _ctxHi;

            byte* outBuf = stackalloc byte[16];
            *(uint*)(outBuf + 0) = 0;
            *(uint*)(outBuf + 4) = SECBUFFER_TOKEN;
            *(void**)(outBuf + 8) = null;

            byte* outDesc = stackalloc byte[16];
            *(uint*)(outDesc + 0) = 0; // SECBUFFER_VERSION
            *(uint*)(outDesc + 4) = 1;
            *(void**)(outDesc + 8) = outBuf;

            byte* inBuf = stackalloc byte[16];
            byte* inDesc = stackalloc byte[16];
            void* inDescPtr = null;

            uint outAttr = 0;
            long expiry = 0;
            int status;

            byte[] inputBytes = serverToken ?? [];
            fixed (char* pSpn = _spn)
            fixed (byte* pIn = inputBytes)
            {
                if (serverToken is not null && serverToken.Length > 0)
                {
                    *(uint*)(inBuf + 0) = (uint)serverToken.Length;
                    *(uint*)(inBuf + 4) = SECBUFFER_TOKEN;
                    *(void**)(inBuf + 8) = pIn;

                    *(uint*)(inDesc + 0) = 0;
                    *(uint*)(inDesc + 4) = 1;
                    *(void**)(inDesc + 8) = inBuf;
                    inDescPtr = inDesc;
                }

                status = InitializeSecurityContextW(
                    cred,
                    _hasCtx ? ctx : null,
                    _spn.Length > 0 ? pSpn : null,
                    ISC_REQ_ALLOCATE_MEMORY | ISC_REQ_CONNECTION,
                    0,
                    SECURITY_NATIVE_DREP,
                    inDescPtr,
                    0,
                    ctx,
                    outDesc,
                    &outAttr,
                    &expiry);
            }

            if (status == SEC_E_OK || status == SEC_I_CONTINUE_NEEDED)
            {
                _ctxLo = ctx[0];
                _ctxHi = ctx[1];
                _hasCtx = true;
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

            if (status != SEC_E_OK && status != SEC_I_CONTINUE_NEEDED)
                throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed,
                    $"SSPI InitializeSecurityContextW failed (0x{unchecked((uint)status):x8}).");

            return result;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_hasCtx)
            {
                long* ctx = stackalloc long[2];
                ctx[0] = _ctxLo;
                ctx[1] = _ctxHi;
                DeleteSecurityContext(ctx);
                _hasCtx = false;
            }
            if (_hasCred)
            {
                long* cred = stackalloc long[2];
                cred[0] = _credLo;
                cred[1] = _credHi;
                FreeCredentialsHandle(cred);
                _hasCred = false;
            }
        }
#endif
    }

    /// <summary>
    /// Reads a multi-packet TDS response token stream seamlessly across packet boundaries until EOM.
    /// </summary>
    private sealed class TdsMessageReader(Stream stream)
    {
        private readonly Stream _stream = stream;
        private readonly byte[] _header = new byte[8];
        private byte[] _payload = new byte[4096];
        private int _pos;
        private int _len;
        private bool _eom;
        private bool _started;

        public bool AtEnd => _started && _eom && _pos >= _len;

        public bool HasMoreBytes()
        {
            if (_pos < _len) return true;
            if (_started && _eom) return false;
            return FetchNextPacket();
        }

        public byte ReadByte()
        {
            EnsureAvailable(1);
            return _payload[_pos++];
        }

        public ushort ReadUInt16LE()
        {
            int b0 = ReadByte();
            int b1 = ReadByte();
            return (ushort)(b0 | (b1 << 8));
        }

        public short ReadInt16LE() => unchecked((short)ReadUInt16LE());

        public uint ReadUInt32LE()
        {
            uint b0 = ReadByte();
            uint b1 = ReadByte();
            uint b2 = ReadByte();
            uint b3 = ReadByte();
            return b0 | (b1 << 8) | (b2 << 16) | (b3 << 24);
        }

        public int ReadInt32LE() => unchecked((int)ReadUInt32LE());

        public ulong ReadUInt64LE()
        {
            ulong lo = ReadUInt32LE();
            ulong hi = ReadUInt32LE();
            return lo | (hi << 32);
        }

        public long ReadInt64LE() => unchecked((long)ReadUInt64LE());

        public ulong ReadVarUIntLE(int byteCount)
        {
            ulong v = 0;
            for (int i = 0; i < byteCount; i++)
                v |= ((ulong)ReadByte()) << (i * 8);
            return v;
        }

        public byte[] ReadBytes(int count)
        {
            if (count <= 0) return [];
            var result = new byte[count];
            int filled = 0;
            while (filled < count)
            {
                if (_pos >= _len)
                {
                    if (!FetchNextPacket())
                        throw new IOException("Unexpected end of TDS message.");
                }
                int take = Math.Min(count - filled, _len - _pos);
                Buffer.BlockCopy(_payload, _pos, result, filled, take);
                _pos += take;
                filled += take;
            }
            return result;
        }

        public void SkipBytes(int count)
        {
            int remaining = count;
            while (remaining > 0)
            {
                if (_pos >= _len)
                {
                    if (!FetchNextPacket())
                        throw new IOException("Unexpected end of TDS message.");
                }
                int take = Math.Min(remaining, _len - _pos);
                _pos += take;
                remaining -= take;
            }
        }

        public string ReadBVarChar()
        {
            int charLen = ReadByte();
            if (charLen == 0) return "";
            var bytes = ReadBytes(charLen * 2);
            return Encoding.Unicode.GetString(bytes, 0, bytes.Length);
        }

        public string ReadUsVarChar()
        {
            int charLen = ReadUInt16LE();
            if (charLen == 0) return "";
            var bytes = ReadBytes(charLen * 2);
            return Encoding.Unicode.GetString(bytes, 0, bytes.Length);
        }

        public byte[]? ReadPlp()
        {
            ulong totalLen = ReadUInt64LE();
            if (totalLen == PlpNull) return null;
            using var ms = totalLen < 0x1000000UL ? new MemoryStream((int)totalLen) : new MemoryStream();
            while (true)
            {
                uint chunkLen = ReadUInt32LE();
                if (chunkLen == 0) break;
                var chunk = ReadBytes((int)chunkLen);
                ms.Write(chunk, 0, chunk.Length);
            }
            return ms.ToArray();
        }

        public void DrainToEnd()
        {
            _pos = _len;
            while (!_started || !_eom)
            {
                if (!FetchNextPacket()) break;
                _pos = _len;
            }
        }

        private void EnsureAvailable(int needed)
        {
            while (_len - _pos < needed)
            {
                if (_pos < _len)
                {
                    // Rare edge: only used for needed==1 so _pos == _len always holds here.
                    return;
                }
                if (!FetchNextPacket())
                    throw new IOException("Unexpected end of TDS response stream.");
            }
        }

        private bool FetchNextPacket()
        {
            if (_started && _eom) return false;
            int got = ReadExact(_stream, _header, 0, 8);
            if (got == 0)
            {
                _started = true;
                _eom = true;
                _pos = 0;
                _len = 0;
                return false;
            }
            if (got < 8)
                throw new IOException("Unexpected EOF reading TDS packet header.");

            byte status = _header[1];
            int totalLen = (_header[2] << 8) | _header[3];
            if (totalLen < 8)
                throw new IOException($"Malformed TDS packet length {totalLen}.");

            int payloadLen = totalLen - 8;
            if (_payload.Length < payloadLen) _payload = new byte[payloadLen];
            if (payloadLen > 0)
            {
                int r = ReadExact(_stream, _payload, 0, payloadLen);
                if (r < payloadLen)
                    throw new IOException("Unexpected EOF reading TDS packet payload.");
            }
            _started = true;
            _eom = (status & StatusEom) != 0;
            _pos = 0;
            _len = payloadLen;
            return _len > 0 || !_eom;
        }

        private static int ReadExact(Stream stream, byte[] buf, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int r = stream.Read(buf, offset + total, count - total);
                if (r <= 0) break;
                total += r;
            }
            return total;
        }
    }

    /// <summary>
    /// Little-endian binary writer for constructing TDS payloads (PRELOGIN, LOGIN7, SQL_BATCH, RPC_REQUEST).
    /// </summary>
    private sealed class TdsBufferWriter
    {
        private readonly MemoryStream _ms = new(256);

        public int Length => (int)_ms.Length;

        public void WriteByte(byte value) => _ms.WriteByte(value);

        public void WriteBytes(byte[] data)
        {
            if (data.Length > 0) _ms.Write(data, 0, data.Length);
        }

        public void WriteUInt16LE(ushort value)
        {
            _ms.WriteByte((byte)(value & 0xFF));
            _ms.WriteByte((byte)(value >> 8));
        }

        public void WriteInt16LE(short value) => WriteUInt16LE(unchecked((ushort)value));

        public void WriteUInt16BE(ushort value)
        {
            _ms.WriteByte((byte)(value >> 8));
            _ms.WriteByte((byte)(value & 0xFF));
        }

        public void WriteUInt32LE(uint value)
        {
            _ms.WriteByte((byte)(value & 0xFF));
            _ms.WriteByte((byte)((value >> 8) & 0xFF));
            _ms.WriteByte((byte)((value >> 16) & 0xFF));
            _ms.WriteByte((byte)((value >> 24) & 0xFF));
        }

        public void WriteInt32LE(int value) => WriteUInt32LE(unchecked((uint)value));

        public void WriteUInt64LE(ulong value)
        {
            WriteUInt32LE((uint)(value & 0xFFFFFFFFUL));
            WriteUInt32LE((uint)(value >> 32));
        }

        public void WriteInt64LE(long value) => WriteUInt64LE(unchecked((ulong)value));

        public void WriteVarUIntLE(ulong value, int byteCount)
        {
            for (int i = 0; i < byteCount; i++)
                _ms.WriteByte((byte)((value >> (i * 8)) & 0xFF));
        }

        public void WritePlp(byte[]? data)
        {
            if (data is null)
            {
                WriteUInt64LE(PlpNull);
                return;
            }
            WriteUInt64LE((ulong)data.Length);
            int pos = 0;
            while (pos < data.Length)
            {
                int chunk = Math.Min(65536, data.Length - pos);
                WriteUInt32LE((uint)chunk);
                _ms.Write(data, pos, chunk);
                pos += chunk;
            }
            WriteUInt32LE(0);
        }

        public byte[] ToArray() => _ms.ToArray();
    }

    /// <summary>
    /// Physical TDS 7.4 connection session owning the TCP socket, optional TLS stream, negotiated packet size,
    /// server version, and active transaction descriptor.
    /// </summary>
    private sealed class TdsSession
    {
        private readonly TcpClient _client;
        private readonly NetworkStream _netStream;
        private SslStream? _sslStream;
        private TdsTlsStream? _tlsWrapper;
        private Stream _stream;
        private int _packetSize;
        private byte _packetId = 1;
        private bool _broken;
        private bool _closed;

        public string ServerVersion { get; private set; } = "";
        public ulong TransactionDescriptor { get; set; }
        public bool IsHealthy => !_closed && !_broken && _client.Connected;

        private TdsSession(TcpClient client, NetworkStream netStream, int packetSize)
        {
            _client = client;
            _netStream = netStream;
            _stream = netStream;
            _packetSize = packetSize;
        }

        public static TdsSession Connect(SqlServerConfig config)
        {
            var client = new TcpClient();
            try
            {
                int connectMs = config.ConnectTimeoutSeconds > 0 ? config.ConnectTimeoutSeconds * 1000 : Timeout.Infinite;
                client.NoDelay = true;
                client.ReceiveTimeout = connectMs;
                client.SendTimeout = connectMs;
                client.Connect(config.Host, config.Port);
                var netStream = client.GetStream();
                netStream.ReadTimeout = connectMs;
                netStream.WriteTimeout = connectMs;

                var session = new TdsSession(client, netStream, config.PacketSize);
                try
                {
                    session.Handshake(config);
                    return session;
                }
                catch
                {
                    session.Close();
                    throw;
                }
            }
            catch
            {
                try { client.Dispose(); } catch { }
                throw;
            }
        }

        public void SetTimeout(int? timeoutSeconds, int defaultSeconds)
        {
            int seconds = timeoutSeconds ?? defaultSeconds;
            int ms = seconds > 0 ? seconds * 1000 : Timeout.Infinite;
            try
            {
                _client.ReceiveTimeout = ms;
                _client.SendTimeout = ms;
                _stream.ReadTimeout = ms;
                _stream.WriteTimeout = ms;
            }
            catch
            {
                // Ignore if underlying stream does not support timeout mutation.
            }
        }

        public void MarkBroken() => _broken = true;

        public void Close()
        {
            if (_closed) return;
            _closed = true;
            _broken = true;
            try { _sslStream?.Dispose(); } catch { }
            try { _tlsWrapper?.Dispose(); } catch { }
            try { _netStream.Dispose(); } catch { }
            try { _client.Dispose(); } catch { }
        }

        private void Handshake(SqlServerConfig config)
        {
            byte requestedEncrypt = config.Encrypt == EncryptMode.Mandatory ? EncryptOn : EncryptOff;
            byte serverEncrypt = ExchangePreLogin(config.InstanceName, requestedEncrypt);

            bool doTls;
            bool loginOnlyTls = false;

            if (config.Encrypt == EncryptMode.Mandatory)
            {
                if (serverEncrypt != EncryptOn && serverEncrypt != EncryptReq)
                {
                    throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed,
                        "the database cannot be opened: the SQL Server does not support encryption");
                }
                doTls = true;
            }
            else
            {
                if (serverEncrypt == EncryptNotSup)
                {
                    doTls = false;
                }
                else if (serverEncrypt == EncryptOff)
                {
                    doTls = true;
                    loginOnlyTls = true;
                }
                else
                {
                    doTls = true;
                }
            }

            if (doTls)
            {
                StartTls(config);
            }

            PerformLogin(config, loginOnlyTls);
        }

        private byte ExchangePreLogin(string instanceName, byte encryptFlag)
        {
            byte[] instBytes = instanceName.Length > 0 ? Encoding.ASCII.GetBytes(instanceName) : [];
            int instLen = instBytes.Length + 1; // null-terminated

            // 5 option descriptors (5 bytes each) + 1 terminator = 26 bytes
            const ushort headerLen = 26;
            ushort offVersion = headerLen;
            ushort offEncrypt = (ushort)(offVersion + 6);
            ushort offInst = (ushort)(offEncrypt + 1);
            ushort offThread = (ushort)(offInst + instLen);
            ushort offMars = (ushort)(offThread + 4);

            var w = new TdsBufferWriter();
            WritePreLoginOpt(w, PreLoginVersion, offVersion, 6);
            WritePreLoginOpt(w, PreLoginEncryption, offEncrypt, 1);
            WritePreLoginOpt(w, PreLoginInstOpt, offInst, (ushort)instLen);
            WritePreLoginOpt(w, PreLoginThreadId, offThread, 4);
            WritePreLoginOpt(w, PreLoginMars, offMars, 1);
            w.WriteByte(PreLoginTerminator);

            // VERSION (6 bytes)
            w.WriteByte(0x01); w.WriteByte(0x00); w.WriteByte(0x00); w.WriteByte(0x00);
            w.WriteByte(0x00); w.WriteByte(0x00);
            // ENCRYPTION (1 byte)
            w.WriteByte(encryptFlag);
            // INSTOPT (null-terminated ASCII)
            w.WriteBytes(instBytes);
            w.WriteByte(0x00);
            // THREADID (4 bytes)
            int pid;
            try { pid = Environment.ProcessId; } catch { pid = 1; }
            w.WriteInt32LE(pid);
            // MARS (1 byte: OFF)
            w.WriteByte(0x00);

            SendPacket(PacketPreLogin, w.ToArray());

            byte[] resp = ReadWholeMessage();
            byte serverEncrypt = EncryptNotSup;
            int pos = 0;
            while (pos < resp.Length)
            {
                byte token = resp[pos++];
                if (token == PreLoginTerminator) break;
                if (pos + 4 > resp.Length) break;
                int optOffset = (resp[pos] << 8) | resp[pos + 1];
                int optLen = (resp[pos + 2] << 8) | resp[pos + 3];
                pos += 4;
                if (token == PreLoginEncryption && optLen >= 1 && optOffset < resp.Length)
                {
                    serverEncrypt = resp[optOffset];
                }
            }
            return serverEncrypt;
        }

        private static void WritePreLoginOpt(TdsBufferWriter w, byte token, ushort offset, ushort length)
        {
            w.WriteByte(token);
            w.WriteUInt16BE(offset);
            w.WriteUInt16BE(length);
        }

        private void StartTls(SqlServerConfig config)
        {
            var wrapper = new TdsTlsStream(_netStream, _packetSize);
            var ssl = new SslStream(wrapper, leaveInnerStreamOpen: true);
            try
            {
                var opts = new SslClientAuthenticationOptions
                {
                    TargetHost = config.Host,
                    EnabledSslProtocols = SslProtocols.Tls12,
                    RemoteCertificateValidationCallback = config.TrustServerCertificate
                        ? static (_, _, _, _) => true
                        : null
                };
                ssl.AuthenticateAsClient(opts);
                wrapper.HandshakeComplete = true;
                _tlsWrapper = wrapper;
                _sslStream = ssl;
                _stream = ssl;
            }
            catch
            {
                try { ssl.Dispose(); } catch { }
                try { wrapper.Dispose(); } catch { }
                throw;
            }
        }

        private void DisableTlsKeepSocket()
        {
            _stream = _netStream;
            var ssl = _sslStream;
            var wrapper = _tlsWrapper;
            _sslStream = null;
            _tlsWrapper = null;
            try { ssl?.Dispose(); } catch { }
            try { wrapper?.Dispose(); } catch { }
        }

        private void PerformLogin(SqlServerConfig config, bool loginOnlyTls)
        {
            SspiNegotiateClient? sspi = null;
            try
            {
                byte[] sspiBlob = [];
                if (config.IntegratedSecurity)
                {
                    string spn = $"MSSQLSvc/{config.Host}:{config.Port}";
                    sspi = new SspiNegotiateClient(spn);
                    sspiBlob = sspi.Step(null);
                }

                byte[] login7 = BuildLogin7(config, sspiBlob);
                SendPacket(PacketLogin7, login7);

                if (loginOnlyTls)
                {
                    DisableTlsKeepSocket();
                }

                bool loggedIn = false;
                while (!loggedIn)
                {
                    var reader = new TdsMessageReader(_stream);
                    byte[]? serverSspiToken = null;
                    string? errorMessage = null;
                    bool gotLoginAck = false;

                    while (reader.HasMoreBytes())
                    {
                        byte token = reader.ReadByte();
                        switch (token)
                        {
                            case TokenLoginAck:
                                ParseLoginAck(reader);
                                gotLoginAck = true;
                                break;
                            case TokenEnvChange:
                                ParseEnvChange(reader);
                                break;
                            case TokenSspi:
                            {
                                int sspiLen = reader.ReadUInt16LE();
                                serverSspiToken = reader.ReadBytes(sspiLen);
                                break;
                            }
                            case TokenError:
                            {
                                string msg = ParseErrorOrInfo(reader);
                                errorMessage = errorMessage is null ? msg : errorMessage + "\n" + msg;
                                break;
                            }
                            case TokenInfo:
                                ParseErrorOrInfo(reader);
                                break;
                            case TokenFeatureExtAck:
                                SkipFeatureExtAck(reader);
                                break;
                            case TokenDone:
                            case TokenDoneProc:
                            case TokenDoneInProc:
                                reader.SkipBytes(12); // status(2) + curCmd(2) + rowCount(8)
                                break;
                            default:
                                reader.DrainToEnd();
                                break;
                        }
                    }

                    if (errorMessage is not null)
                    {
                        throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed,
                            $"the database cannot be opened: {NormalizeNewlines(errorMessage)}");
                    }

                    if (serverSspiToken is not null)
                    {
                        if (sspi is null)
                            throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed,
                                "the database cannot be opened: server requested SSPI continuation without Integrated Security");
                        byte[] nextBlob = sspi.Step(serverSspiToken);
                        SendPacket(PacketSspi, nextBlob);
                        continue;
                    }

                    if (gotLoginAck)
                    {
                        loggedIn = true;
                        break;
                    }

                    throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed,
                        "the database cannot be opened: SQL Server closed login without LOGINACK");
                }
            }
            finally
            {
                sspi?.Dispose();
            }
        }

        private static byte[] BuildLogin7(SqlServerConfig config, byte[] sspiBlob)
        {
            string hostName = config.WorkstationId;
            string userName = config.IntegratedSecurity ? "" : config.UserId;
            string password = config.IntegratedSecurity ? "" : config.Password;
            string appName = config.ApplicationName;
            string serverName = config.ServerRaw;
            string cltIntName = "WebLingo";
            string language = "";
            string database = config.Database;

            byte[] hostBytes = Encoding.Unicode.GetBytes(hostName);
            byte[] userBytes = Encoding.Unicode.GetBytes(userName);
            byte[] passBytes = ObfuscatePassword(password);
            byte[] appBytes = Encoding.Unicode.GetBytes(appName);
            byte[] serverBytes = Encoding.Unicode.GetBytes(serverName);
            byte[] cltIntBytes = Encoding.Unicode.GetBytes(cltIntName);
            byte[] langBytes = Encoding.Unicode.GetBytes(language);
            byte[] dbBytes = Encoding.Unicode.GetBytes(database);

            const int fixedLen = 94;
            int offHost = fixedLen;
            int offUser = offHost + hostBytes.Length;
            int offPass = offUser + userBytes.Length;
            int offApp = offPass + passBytes.Length;
            int offServer = offApp + appBytes.Length;
            int offCltInt = offServer + serverBytes.Length;
            int offLang = offCltInt + cltIntBytes.Length;
            int offDb = offLang + langBytes.Length;
            int offSspi = offDb + dbBytes.Length;
            int totalLen = offSspi + sspiBlob.Length;

            var w = new TdsBufferWriter();
            w.WriteInt32LE(totalLen);
            w.WriteUInt32LE(TdsVersion74);
            w.WriteInt32LE(config.PacketSize);
            w.WriteUInt32LE(0x07000000u); // ClientProgVer
            int pid;
            try { pid = Environment.ProcessId; } catch { pid = 1; }
            w.WriteInt32LE(pid);
            w.WriteUInt32LE(0); // ConnectionID
            w.WriteByte(0xE0); // OptionFlags1: fUseDB | fDatabase | fSetLang
            w.WriteByte(config.IntegratedSecurity ? (byte)0x83 : (byte)0x03); // OptionFlags2: fIntSecurity | fODBC | fInitLangFatal
            w.WriteByte(0x00); // TypeFlags
            w.WriteByte(0x00); // OptionFlags3
            w.WriteInt32LE(0); // ClientTimeZone
            w.WriteUInt32LE(0x00000409u); // ClientLCID (en-US)

            // Offset/length table (chars for strings, bytes for SSPI)
            w.WriteUInt16LE((ushort)offHost); w.WriteUInt16LE((ushort)hostName.Length);
            w.WriteUInt16LE((ushort)offUser); w.WriteUInt16LE((ushort)userName.Length);
            w.WriteUInt16LE((ushort)offPass); w.WriteUInt16LE((ushort)password.Length);
            w.WriteUInt16LE((ushort)offApp); w.WriteUInt16LE((ushort)appName.Length);
            w.WriteUInt16LE((ushort)offServer); w.WriteUInt16LE((ushort)serverName.Length);
            w.WriteUInt16LE(0); w.WriteUInt16LE(0); // Unused
            w.WriteUInt16LE((ushort)offCltInt); w.WriteUInt16LE((ushort)cltIntName.Length);
            w.WriteUInt16LE((ushort)offLang); w.WriteUInt16LE((ushort)language.Length);
            w.WriteUInt16LE((ushort)offDb); w.WriteUInt16LE((ushort)database.Length);

            // ClientID (6 bytes)
            for (int i = 0; i < 6; i++) w.WriteByte(0);

            // SSPI offset & length
            ushort cbSspi = sspiBlob.Length < 65535 ? (ushort)sspiBlob.Length : (ushort)0xFFFF;
            uint cbSspiLong = sspiBlob.Length >= 65535 ? (uint)sspiBlob.Length : 0u;
            w.WriteUInt16LE((ushort)offSspi); w.WriteUInt16LE(cbSspi);

            // AtchDBFile (unused)
            w.WriteUInt16LE((ushort)totalLen); w.WriteUInt16LE(0);
            // ChangePassword (unused)
            w.WriteUInt16LE((ushort)totalLen); w.WriteUInt16LE(0);
            // cbSSPILong
            w.WriteUInt32LE(cbSspiLong);

            // Variable payload
            w.WriteBytes(hostBytes);
            w.WriteBytes(userBytes);
            w.WriteBytes(passBytes);
            w.WriteBytes(appBytes);
            w.WriteBytes(serverBytes);
            w.WriteBytes(cltIntBytes);
            w.WriteBytes(langBytes);
            w.WriteBytes(dbBytes);
            w.WriteBytes(sspiBlob);

            return w.ToArray();
        }

        internal static byte[] ObfuscatePassword(string password)
        {
            if (password.Length == 0) return [];
            byte[] bytes = Encoding.Unicode.GetBytes(password);
            for (int i = 0; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                bytes[i] = (byte)(((b << 4) | (b >> 4)) ^ 0xA5);
            }
            return bytes;
        }

        public void SendSqlBatch(string sql)
        {
            var w = new TdsBufferWriter();
            WriteAllHeaders(w, TransactionDescriptor);
            w.WriteBytes(Encoding.Unicode.GetBytes(sql));
            SendPacket(PacketSqlBatch, w.ToArray());
        }

        public void SendRpcExecuteSql(string sql, IReadOnlyList<KeyValuePair<string, object?>> values)
        {
            var declBuilder = new StringBuilder();
            for (int i = 0; i < values.Count; i++)
            {
                if (i > 0) declBuilder.Append(',');
                string paramName = FormatParamName(values[i].Key);
                declBuilder.Append(paramName).Append(' ').Append(SqlTypeDeclaration(values[i].Value));
            }
            string paramDecls = declBuilder.ToString();

            var w = new TdsBufferWriter();
            WriteAllHeaders(w, TransactionDescriptor);

            // ProcName: 0xFFFF + ProcID 10 (sp_executesql)
            w.WriteUInt16LE(0xFFFF);
            w.WriteUInt16LE(RpcProcIdSpExecuteSql);
            // OptionFlags
            w.WriteUInt16LE(0x0000);

            // Param 1: @stmt (unnamed) NVARCHAR(MAX) PLP
            WriteRpcStringParam(w, "", sql);
            // Param 2: @params (unnamed) NVARCHAR(MAX) PLP
            WriteRpcStringParam(w, "", paramDecls);

            // User parameters
            for (int i = 0; i < values.Count; i++)
            {
                string paramName = FormatParamName(values[i].Key);
                WriteRpcTypedParam(w, paramName, values[i].Value);
            }

            SendPacket(PacketRpcRequest, w.ToArray());
        }

        private static string FormatParamName(string name) =>
            name.StartsWith('@') ? name : "@" + name;

        private static string SqlTypeDeclaration(object? value) => value switch
        {
            null => "NVARCHAR(MAX)",
            bool => "BIT",
            long or int or short or byte or sbyte or ushort or uint => "BIGINT",
            double or float => "FLOAT",
            decimal m => $"DECIMAL(38,{GetDecimalScale(m)})",
            string => "NVARCHAR(MAX)",
            byte[] => "VARBINARY(MAX)",
            DateTimeOffset => "DATETIMEOFFSET(7)",
            _ => "NVARCHAR(MAX)"
        };

        private static byte GetDecimalScale(decimal m)
        {
            int[] bits = decimal.GetBits(m);
            return (byte)((bits[3] >> 16) & 0xFF);
        }

        private static void WriteRpcParamHeader(TdsBufferWriter w, string paramName)
        {
            w.WriteByte((byte)paramName.Length);
            if (paramName.Length > 0) w.WriteBytes(Encoding.Unicode.GetBytes(paramName));
            w.WriteByte(0x00); // StatusFlags (input)
        }

        private static void WriteRpcStringParam(TdsBufferWriter w, string paramName, string? text)
        {
            WriteRpcParamHeader(w, paramName);
            w.WriteByte(TypeNVarChar);
            w.WriteUInt16LE(PlpMarker);
            w.WriteBytes(DefaultCollation);
            w.WritePlp(text is null ? null : Encoding.Unicode.GetBytes(text));
        }

        private static void WriteRpcTypedParam(TdsBufferWriter w, string paramName, object? value)
        {
            switch (value)
            {
                case null:
                    WriteRpcStringParam(w, paramName, null);
                    break;
                case string s:
                    WriteRpcStringParam(w, paramName, s);
                    break;
                case bool b:
                    WriteRpcParamHeader(w, paramName);
                    w.WriteByte(TypeBitN);
                    w.WriteByte(1); // maxLen
                    w.WriteByte(1); // valueLen
                    w.WriteByte(b ? (byte)1 : (byte)0);
                    break;
                case long l:
                    WriteRpcInt64Param(w, paramName, l);
                    break;
                case int n:
                    WriteRpcInt64Param(w, paramName, n);
                    break;
                case short s16:
                    WriteRpcInt64Param(w, paramName, s16);
                    break;
                case byte u8:
                    WriteRpcInt64Param(w, paramName, u8);
                    break;
                case sbyte s8:
                    WriteRpcInt64Param(w, paramName, s8);
                    break;
                case ushort u16:
                    WriteRpcInt64Param(w, paramName, u16);
                    break;
                case uint u32:
                    WriteRpcInt64Param(w, paramName, u32);
                    break;
                case double d:
                    WriteRpcDoubleParam(w, paramName, d);
                    break;
                case float f:
                    WriteRpcDoubleParam(w, paramName, f);
                    break;
                case decimal m:
                {
                    int[] bits = decimal.GetBits(m);
                    bool isNeg = (bits[3] & int.MinValue) != 0;
                    byte scale = (byte)((bits[3] >> 16) & 0xFF);
                    WriteRpcParamHeader(w, paramName);
                    w.WriteByte(TypeDecimalN);
                    w.WriteByte(17); // maxLen (1 sign + 16 magnitude)
                    w.WriteByte(38); // precision
                    w.WriteByte(scale);
                    w.WriteByte(17); // valueLen
                    w.WriteByte(isNeg ? (byte)0 : (byte)1); // TDS: 1=positive, 0=negative
                    w.WriteInt32LE(bits[0]);
                    w.WriteInt32LE(bits[1]);
                    w.WriteInt32LE(bits[2]);
                    w.WriteInt32LE(0);
                    break;
                }
                case byte[] bytes:
                    WriteRpcParamHeader(w, paramName);
                    w.WriteByte(TypeBigVarBin);
                    w.WriteUInt16LE(PlpMarker);
                    w.WritePlp(bytes);
                    break;
                case DateTimeOffset dto:
                {
                    DateTime utc = dto.UtcDateTime;
                    long days = utc.Date.Ticks / TimeSpan.TicksPerDay;
                    long time100ns = utc.TimeOfDay.Ticks;
                    short offsetMinutes = (short)(dto.Offset.Ticks / TimeSpan.TicksPerMinute);
                    WriteRpcParamHeader(w, paramName);
                    w.WriteByte(TypeDateTimeOffset);
                    w.WriteByte(7); // scale = 7 (100ns)
                    w.WriteByte(10); // valueLen = 5(time) + 3(date) + 2(offset)
                    w.WriteVarUIntLE((ulong)time100ns, 5);
                    w.WriteVarUIntLE((ulong)days, 3);
                    w.WriteInt16LE(offsetMinutes);
                    break;
                }
                default:
                    WriteRpcStringParam(w, paramName, Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
                    break;
            }
        }

        private static void WriteRpcInt64Param(TdsBufferWriter w, string paramName, long value)
        {
            WriteRpcParamHeader(w, paramName);
            w.WriteByte(TypeIntN);
            w.WriteByte(8); // maxLen
            w.WriteByte(8); // valueLen
            w.WriteInt64LE(value);
        }

        private static void WriteRpcDoubleParam(TdsBufferWriter w, string paramName, double value)
        {
            WriteRpcParamHeader(w, paramName);
            w.WriteByte(TypeFloatN);
            w.WriteByte(8); // maxLen
            w.WriteByte(8); // valueLen
            w.WriteInt64LE(BitConverter.DoubleToInt64Bits(value));
        }

        private static void WriteAllHeaders(TdsBufferWriter w, ulong txDescriptor)
        {
            // ALL_HEADERS: TotalLength (4) + HeaderLength (4) + HeaderType (2) + TxDesc (8) + OutstandingReqCount (4) = 22
            w.WriteInt32LE(22);
            w.WriteInt32LE(18);
            w.WriteUInt16LE(0x0002); // Transaction Descriptor
            w.WriteUInt64LE(txDescriptor);
            w.WriteInt32LE(1);
        }

        private void SendPacket(byte packetType, byte[] payload)
        {
            int maxPayload = Math.Max(512, _packetSize) - 8;
            int pos = 0;
            do
            {
                int chunk = Math.Min(maxPayload, payload.Length - pos);
                bool last = pos + chunk >= payload.Length;
                int total = chunk + 8;
                var pkt = new byte[total];
                pkt[0] = packetType;
                pkt[1] = last ? StatusEom : StatusNormal;
                pkt[2] = (byte)(total >> 8);
                pkt[3] = (byte)(total & 0xFF);
                pkt[4] = 0;
                pkt[5] = 0;
                pkt[6] = _packetId++;
                pkt[7] = 0;
                if (chunk > 0) Buffer.BlockCopy(payload, pos, pkt, 8, chunk);
                _stream.Write(pkt, 0, total);
                pos += chunk;
            }
            while (pos < payload.Length);
            _stream.Flush();
        }

        private byte[] ReadWholeMessage()
        {
            var reader = new TdsMessageReader(_stream);
            using var ms = new MemoryStream();
            while (reader.HasMoreBytes())
            {
                ms.WriteByte(reader.ReadByte());
            }
            return ms.ToArray();
        }

        public TdsMessageReader CreateResponseReader() => new(_stream);

        public (string[] Columns, List<object?[]> Rows, long AffectedRows) ReadFullResponse()
        {
            var reader = new TdsMessageReader(_stream);
            ColumnMeta[]? currentMeta = null;
            string[]? resultColumns = null;
            List<object?[]>? resultRows = null;
            long affectedRows = 0;
            string? errorMessage = null;

            while (reader.HasMoreBytes())
            {
                byte token = reader.ReadByte();
                switch (token)
                {
                    case TokenColMetaData:
                    {
                        var meta = ParseColMetaData(reader);
                        if (meta is not null)
                        {
                            currentMeta = meta;
                            var cols = new string[meta.Length];
                            for (int i = 0; i < meta.Length; i++) cols[i] = meta[i].Name;
                            resultColumns = cols;
                            resultRows = new List<object?[]>();
                        }
                        break;
                    }
                    case TokenRow:
                    {
                        if (currentMeta is null)
                            throw new IOException("Received TDS ROW token without COLMETADATA.");
                        var row = ParseRow(reader, currentMeta);
                        resultRows?.Add(row);
                        break;
                    }
                    case TokenNbcRow:
                    {
                        if (currentMeta is null)
                            throw new IOException("Received TDS NBCROW token without COLMETADATA.");
                        var row = ParseNbcRow(reader, currentMeta);
                        resultRows?.Add(row);
                        break;
                    }
                    case TokenDone:
                    case TokenDoneProc:
                    case TokenDoneInProc:
                    {
                        ushort status = reader.ReadUInt16LE();
                        reader.ReadUInt16LE(); // curCmd
                        long rowCount = reader.ReadInt64LE();
                        if ((status & DoneCount) != 0 && rowCount > 0)
                        {
                            affectedRows += rowCount;
                        }
                        break;
                    }
                    case TokenReturnStatus:
                        reader.ReadInt32LE();
                        break;
                    case TokenReturnValue:
                        SkipReturnValue(reader);
                        break;
                    case TokenEnvChange:
                        ParseEnvChange(reader);
                        break;
                    case TokenError:
                    {
                        string msg = ParseErrorOrInfo(reader);
                        errorMessage = errorMessage is null ? msg : errorMessage + "\n" + msg;
                        break;
                    }
                    case TokenInfo:
                        ParseErrorOrInfo(reader);
                        break;
                    case TokenOrder:
                    {
                        int len = reader.ReadUInt16LE();
                        reader.SkipBytes(len);
                        break;
                    }
                    case TokenFeatureExtAck:
                        SkipFeatureExtAck(reader);
                        break;
                    case TokenSessionState:
                    {
                        int len = reader.ReadInt32LE();
                        reader.SkipBytes(len);
                        break;
                    }
                    case TokenLoginAck:
                        ParseLoginAck(reader);
                        break;
                    default:
                        reader.DrainToEnd();
                        throw new IOException($"Unsupported TDS response token 0x{token:X2}.");
                }
            }

            if (errorMessage is not null)
            {
                throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed, NormalizeNewlines(errorMessage));
            }

            return (resultColumns ?? [], resultRows ?? [], affectedRows);
        }

        private void ParseLoginAck(TdsMessageReader reader)
        {
            int len = reader.ReadUInt16LE();
            byte[] data = reader.ReadBytes(len);
            if (data.Length < 10) return;
            int progChars = data[5];
            int verOff = 6 + progChars * 2;
            if (verOff + 4 <= data.Length)
            {
                byte major = data[verOff];
                byte minor = data[verOff + 1];
                int build = (data[verOff + 2] << 8) | data[verOff + 3];
                ServerVersion = $"{major:D2}.{minor:D2}.{build:D4}";
            }
        }

        public void ParseEnvChange(TdsMessageReader reader)
        {
            int len = reader.ReadUInt16LE();
            byte[] data = reader.ReadBytes(len);
            if (data.Length == 0) return;
            byte envType = data[0];
            switch (envType)
            {
                case EnvPacketSize:
                {
                    if (data.Length >= 2)
                    {
                        int chars = data[1];
                        if (2 + chars * 2 <= data.Length)
                        {
                            string s = Encoding.Unicode.GetString(data, 2, chars * 2);
                            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int negotiated)
                                && negotiated >= 512 && negotiated <= 32767)
                            {
                                _packetSize = negotiated;
                            }
                        }
                    }
                    break;
                }
                case EnvBeginTransaction:
                case EnvEnlistDtc:
                {
                    if (data.Length >= 10 && data[1] == 8)
                    {
                        TransactionDescriptor = ReadUInt64LEFromArray(data, 2);
                    }
                    break;
                }
                case EnvCommitTransaction:
                case EnvRollbackTransaction:
                case EnvResetConnection:
                {
                    TransactionDescriptor = 0;
                    break;
                }
                case EnvDatabase:
                case EnvLanguage:
                case EnvCharSet:
                default:
                    break;
            }
        }

        public static string ParseErrorOrInfo(TdsMessageReader reader)
        {
            int len = reader.ReadUInt16LE();
            byte[] data = reader.ReadBytes(len);
            if (data.Length < 8) return "";
            // number(4) + state(1) + class(1) + msgLen(2) + msgText(msgLen*2)
            int msgChars = data[6] | (data[7] << 8);
            int msgBytes = msgChars * 2;
            if (8 + msgBytes <= data.Length)
                return Encoding.Unicode.GetString(data, 8, msgBytes);
            return "";
        }

        public static void SkipFeatureExtAck(TdsMessageReader reader)
        {
            while (true)
            {
                byte id = reader.ReadByte();
                if (id == 0xFF) break;
                int ackLen = reader.ReadInt32LE();
                reader.SkipBytes(ackLen);
            }
        }

        public static void SkipReturnValue(TdsMessageReader reader)
        {
            reader.ReadUInt16LE(); // ordinal
            reader.ReadBVarChar(); // paramName
            reader.ReadByte(); // status
            reader.ReadUInt32LE(); // userType
            reader.ReadUInt16LE(); // flags
            var meta = ParseTypeInfo(reader, "");
            ReadColumnValue(reader, meta);
        }

        public static ColumnMeta[]? ParseColMetaData(TdsMessageReader reader)
        {
            ushort count = reader.ReadUInt16LE();
            if (count == 0xFFFF) return null;
            var cols = new ColumnMeta[count];
            for (int i = 0; i < count; i++)
            {
                reader.ReadUInt32LE(); // UserType (TDS 7.2+ is 4 bytes)
                reader.ReadUInt16LE(); // Flags
                var meta = ParseTypeInfo(reader, "");
                string name = reader.ReadBVarChar();
                cols[i] = new ColumnMeta
                {
                    Name = name,
                    TypeId = meta.TypeId,
                    MaxLength = meta.MaxLength,
                    Precision = meta.Precision,
                    Scale = meta.Scale,
                    IsPlp = meta.IsPlp,
                    IsUtf8 = meta.IsUtf8
                };
            }
            return cols;
        }

        private static ColumnMeta ParseTypeInfo(TdsMessageReader reader, string name)
        {
            byte typeId = reader.ReadByte();
            ushort maxLen = 0;
            byte precision = 0;
            byte scale = 0;
            bool isPlp = false;
            bool isUtf8 = false;

            switch (typeId)
            {
                // Fixed-length types
                case TypeNull:
                case TypeTinyInt:
                case TypeBit:
                case TypeSmallInt:
                case TypeInt:
                case TypeBigInt:
                case TypeReal:
                case TypeFloat:
                case TypeMoney:
                case TypeSmallMoney:
                case TypeDateTime:
                case TypeSmallDateTime:
                case TypeDate:
                    break;

                // 1-byte max length
                case TypeGuid:
                case TypeIntN:
                case TypeBitN:
                case TypeFloatN:
                case TypeMoneyN:
                case TypeDateTimeN:
                case TypeVarBinaryLegacy:
                case TypeBinaryLegacy:
                case TypeVarCharLegacy:
                case TypeCharLegacy:
                    maxLen = reader.ReadByte();
                    break;

                // Decimal / Numeric
                case TypeDecimalN:
                case TypeNumericN:
                case TypeDecimalLegacy:
                case TypeNumericLegacy:
                    maxLen = reader.ReadByte();
                    precision = reader.ReadByte();
                    scale = reader.ReadByte();
                    break;

                // TDS 7.3+ scale-only date/time
                case TypeTime:
                case TypeDateTime2:
                case TypeDateTimeOffset:
                    scale = reader.ReadByte();
                    break;

                // 2-byte max length binary
                case TypeBigVarBin:
                case TypeBigBinary:
                    maxLen = reader.ReadUInt16LE();
                    isPlp = typeId == TypeBigVarBin && maxLen == PlpMarker;
                    break;

                // 2-byte max length + 5-byte collation string
                case TypeBigVarChar:
                case TypeBigChar:
                case TypeNVarChar:
                case TypeNChar:
                {
                    maxLen = reader.ReadUInt16LE();
                    isPlp = (typeId == TypeBigVarChar || typeId == TypeNVarChar) && maxLen == PlpMarker;
                    var collation = reader.ReadBytes(5);
                    isUtf8 = (collation[2] & 0x08) != 0;
                    break;
                }

                // Legacy LOB types
                case TypeText:
                case TypeNText:
                {
                    reader.ReadInt32LE(); // maxLen
                    var collation = reader.ReadBytes(5);
                    isUtf8 = (collation[2] & 0x08) != 0;
                    SkipTableName(reader);
                    break;
                }
                case TypeImage:
                    reader.ReadInt32LE(); // maxLen
                    SkipTableName(reader);
                    break;

                case TypeXml:
                {
                    byte schemaPresent = reader.ReadByte();
                    if (schemaPresent == 1)
                    {
                        reader.ReadBVarChar();
                        reader.ReadBVarChar();
                        reader.ReadUsVarChar();
                    }
                    isPlp = true;
                    break;
                }

                default:
                    throw new IOException($"Unsupported TDS column type 0x{typeId:X2}.");
            }

            return new ColumnMeta
            {
                Name = name,
                TypeId = typeId,
                MaxLength = maxLen,
                Precision = precision,
                Scale = scale,
                IsPlp = isPlp,
                IsUtf8 = isUtf8
            };
        }

        private static void SkipTableName(TdsMessageReader reader)
        {
            byte numParts = reader.ReadByte();
            for (int i = 0; i < numParts; i++)
            {
                reader.ReadUsVarChar();
            }
        }

        public static object?[] ParseRow(TdsMessageReader reader, ColumnMeta[] columns)
        {
            var row = new object?[columns.Length];
            for (int i = 0; i < columns.Length; i++)
            {
                row[i] = ReadColumnValue(reader, columns[i]);
            }
            return row;
        }

        public static object?[] ParseNbcRow(TdsMessageReader reader, ColumnMeta[] columns)
        {
            int bitmapLen = (columns.Length + 7) / 8;
            byte[] bitmap = reader.ReadBytes(bitmapLen);
            var row = new object?[columns.Length];
            for (int i = 0; i < columns.Length; i++)
            {
                bool isNull = (bitmap[i / 8] & (1 << (i % 8))) != 0;
                row[i] = isNull ? null : ReadColumnValue(reader, columns[i]);
            }
            return row;
        }

        private static object? ReadColumnValue(TdsMessageReader reader, ColumnMeta col)
        {
            switch (col.TypeId)
            {
                case TypeNull:
                    return null;

                case TypeBit:
                    return reader.ReadByte() != 0;

                case TypeBitN:
                {
                    byte len = reader.ReadByte();
                    if (len == 0) return null;
                    return reader.ReadByte() != 0;
                }

                case TypeTinyInt:
                    return (long)reader.ReadByte();

                case TypeSmallInt:
                    return (long)reader.ReadInt16LE();

                case TypeInt:
                    return (long)reader.ReadInt32LE();

                case TypeBigInt:
                    return reader.ReadInt64LE();

                case TypeIntN:
                {
                    byte len = reader.ReadByte();
                    return len switch
                    {
                        0 => null,
                        1 => (long)reader.ReadByte(),
                        2 => (long)reader.ReadInt16LE(),
                        4 => (long)reader.ReadInt32LE(),
                        8 => reader.ReadInt64LE(),
                        _ => throw new IOException($"Invalid INTN length {len}.")
                    };
                }

                case TypeReal:
                    return (double)BitConverter.Int32BitsToSingle(reader.ReadInt32LE());

                case TypeFloat:
                    return BitConverter.Int64BitsToDouble(reader.ReadInt64LE());

                case TypeFloatN:
                {
                    byte len = reader.ReadByte();
                    return len switch
                    {
                        0 => null,
                        4 => (double)BitConverter.Int32BitsToSingle(reader.ReadInt32LE()),
                        8 => BitConverter.Int64BitsToDouble(reader.ReadInt64LE()),
                        _ => throw new IOException($"Invalid FLTN length {len}.")
                    };
                }

                case TypeDecimalN:
                case TypeNumericN:
                case TypeDecimalLegacy:
                case TypeNumericLegacy:
                {
                    byte len = reader.ReadByte();
                    if (len == 0) return null;
                    byte sign = reader.ReadByte(); // 0=negative, 1=positive
                    int magBytes = len - 1;
                    byte[] raw = reader.ReadBytes(magBytes);
                    return DecodeDecimal(raw, sign == 0, col.Scale);
                }

                case TypeMoney:
                    return ReadMoney8(reader);

                case TypeSmallMoney:
                    return reader.ReadInt32LE() / 10000m;

                case TypeMoneyN:
                {
                    byte len = reader.ReadByte();
                    return len switch
                    {
                        0 => null,
                        4 => reader.ReadInt32LE() / 10000m,
                        8 => ReadMoney8(reader),
                        _ => throw new IOException($"Invalid MONEYN length {len}.")
                    };
                }

                case TypeNVarChar:
                case TypeNChar:
                {
                    if (col.IsPlp)
                    {
                        byte[]? bytes = reader.ReadPlp();
                        return bytes is null ? null : Encoding.Unicode.GetString(bytes, 0, bytes.Length);
                    }
                    ushort usLen = reader.ReadUInt16LE();
                    if (usLen == 0xFFFF) return null;
                    byte[] raw = reader.ReadBytes(usLen);
                    return Encoding.Unicode.GetString(raw, 0, raw.Length);
                }

                case TypeBigVarChar:
                case TypeBigChar:
                {
                    Encoding enc = col.IsUtf8 ? Encoding.UTF8 : Encoding.Latin1;
                    if (col.IsPlp)
                    {
                        byte[]? bytes = reader.ReadPlp();
                        return bytes is null ? null : enc.GetString(bytes, 0, bytes.Length);
                    }
                    ushort usLen = reader.ReadUInt16LE();
                    if (usLen == 0xFFFF) return null;
                    byte[] raw = reader.ReadBytes(usLen);
                    return enc.GetString(raw, 0, raw.Length);
                }

                case TypeVarCharLegacy:
                case TypeCharLegacy:
                {
                    byte len = reader.ReadByte();
                    if (len == 0) return null;
                    byte[] raw = reader.ReadBytes(len);
                    return Encoding.Latin1.GetString(raw, 0, raw.Length);
                }

                case TypeBigVarBin:
                case TypeBigBinary:
                {
                    if (col.IsPlp) return reader.ReadPlp();
                    ushort usLen = reader.ReadUInt16LE();
                    if (usLen == 0xFFFF) return null;
                    return reader.ReadBytes(usLen);
                }

                case TypeVarBinaryLegacy:
                case TypeBinaryLegacy:
                {
                    byte len = reader.ReadByte();
                    if (len == 0) return null;
                    return reader.ReadBytes(len);
                }

                case TypeText:
                case TypeNText:
                case TypeImage:
                {
                    byte textPtrLen = reader.ReadByte();
                    if (textPtrLen == 0) return null;
                    reader.SkipBytes(textPtrLen + 8); // textPtr + 8-byte timestamp
                    int dataLen = reader.ReadInt32LE();
                    byte[] raw = reader.ReadBytes(dataLen);
                    if (col.TypeId == TypeImage) return raw;
                    if (col.TypeId == TypeNText) return Encoding.Unicode.GetString(raw, 0, raw.Length);
                    Encoding enc = col.IsUtf8 ? Encoding.UTF8 : Encoding.Latin1;
                    return enc.GetString(raw, 0, raw.Length);
                }

                case TypeXml:
                {
                    byte[]? bytes = reader.ReadPlp();
                    return bytes is null ? null : Encoding.Unicode.GetString(bytes, 0, bytes.Length);
                }

                case TypeGuid:
                {
                    byte len = reader.ReadByte();
                    if (len == 0) return null;
                    if (len != 16) throw new IOException($"Invalid UNIQUEIDENTIFIER length {len}.");
                    byte[] b = reader.ReadBytes(16);
                    int a = b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24);
                    short c = (short)(b[4] | (b[5] << 8));
                    short d = (short)(b[6] | (b[7] << 8));
                    var guid = new Guid(a, c, d, b[8], b[9], b[10], b[11], b[12], b[13], b[14], b[15]);
                    return guid.ToString();
                }

                case TypeDate:
                {
                    byte len = reader.ReadByte();
                    if (len == 0) return null;
                    if (len != 3) throw new IOException($"Invalid DATE length {len}.");
                    long days = (long)reader.ReadVarUIntLE(3);
                    return new DateTimeOffset(new DateTime(days * TimeSpan.TicksPerDay, DateTimeKind.Local));
                }

                case TypeTime:
                {
                    byte len = reader.ReadByte();
                    if (len == 0) return null;
                    long ticks = (long)reader.ReadVarUIntLE(len) * TimeScaleFactor(col.Scale);
                    return new TimeSpan(ticks).ToString();
                }

                case TypeDateTime2:
                {
                    byte len = reader.ReadByte();
                    if (len == 0) return null;
                    int timeLen = len - 3;
                    long timeTicks = (long)reader.ReadVarUIntLE(timeLen) * TimeScaleFactor(col.Scale);
                    long days = (long)reader.ReadVarUIntLE(3);
                    long ticks = days * TimeSpan.TicksPerDay + timeTicks;
                    return new DateTimeOffset(new DateTime(ticks, DateTimeKind.Local));
                }

                case TypeDateTimeOffset:
                {
                    byte len = reader.ReadByte();
                    if (len == 0) return null;
                    int timeLen = len - 5;
                    long timeTicks = (long)reader.ReadVarUIntLE(timeLen) * TimeScaleFactor(col.Scale);
                    long days = (long)reader.ReadVarUIntLE(3);
                    short offsetMinutes = reader.ReadInt16LE();
                    long utcTicks = days * TimeSpan.TicksPerDay + timeTicks;
                    var offset = TimeSpan.FromMinutes(offsetMinutes);
                    return new DateTimeOffset(utcTicks + offset.Ticks, offset);
                }

                case TypeDateTime:
                    return ReadDateTime8(reader);

                case TypeSmallDateTime:
                    return ReadSmallDateTime4(reader);

                case TypeDateTimeN:
                {
                    byte len = reader.ReadByte();
                    return len switch
                    {
                        0 => null,
                        4 => ReadSmallDateTime4(reader),
                        8 => ReadDateTime8(reader),
                        _ => throw new IOException($"Invalid DATETIMN length {len}.")
                    };
                }

                default:
                    throw new IOException($"Unsupported TDS column type 0x{col.TypeId:X2}.");
            }
        }

        private static decimal ReadMoney8(TdsMessageReader reader)
        {
            int hi = reader.ReadInt32LE();
            uint lo = reader.ReadUInt32LE();
            long raw = ((long)hi << 32) | lo;
            return raw / 10000m;
        }

        private static DateTimeOffset ReadDateTime8(TdsMessageReader reader)
        {
            int daysSince1900 = reader.ReadInt32LE();
            uint ticks300 = reader.ReadUInt32LE();
            long ms = (ticks300 * 10L + 1L) / 3L;
            long ticks = TicksAt1900 + (long)daysSince1900 * TimeSpan.TicksPerDay + ms * TimeSpan.TicksPerMillisecond;
            return new DateTimeOffset(new DateTime(ticks, DateTimeKind.Local));
        }

        private static DateTimeOffset ReadSmallDateTime4(TdsMessageReader reader)
        {
            ushort daysSince1900 = reader.ReadUInt16LE();
            ushort mins = reader.ReadUInt16LE();
            long ticks = TicksAt1900 + (long)daysSince1900 * TimeSpan.TicksPerDay + (long)mins * TimeSpan.TicksPerMinute;
            return new DateTimeOffset(new DateTime(ticks, DateTimeKind.Local));
        }

        private static long TimeScaleFactor(byte scale) => scale switch
        {
            0 => 10_000_000L,
            1 => 1_000_000L,
            2 => 100_000L,
            3 => 10_000L,
            4 => 1_000L,
            5 => 100L,
            6 => 10L,
            _ => 1L
        };

        private static decimal DecodeDecimal(byte[] raw, bool isNegative, byte scale)
        {
            uint w0 = ReadUInt32LEPad(raw, 0);
            uint w1 = ReadUInt32LEPad(raw, 4);
            uint w2 = ReadUInt32LEPad(raw, 8);
            uint w3 = ReadUInt32LEPad(raw, 12);

            int curScale = scale;
            while (w3 != 0 || curScale > 28)
            {
                if (curScale == 0)
                    throw new OverflowException("SQL Server DECIMAL value exceeds .NET decimal range.");
                // Divide 128-bit unsigned integer (w3,w2,w1,w0) by 10
                ulong rem = 0;
                rem = (rem << 32) | w3; w3 = (uint)(rem / 10); rem %= 10;
                rem = (rem << 32) | w2; w2 = (uint)(rem / 10); rem %= 10;
                rem = (rem << 32) | w1; w1 = (uint)(rem / 10); rem %= 10;
                rem = (rem << 32) | w0; w0 = (uint)(rem / 10);
                curScale--;
            }

            return new decimal(unchecked((int)w0), unchecked((int)w1), unchecked((int)w2), isNegative, (byte)curScale);
        }

        private static uint ReadUInt32LEPad(byte[] data, int offset)
        {
            uint v = 0;
            for (int i = 0; i < 4 && offset + i < data.Length; i++)
                v |= ((uint)data[offset + i]) << (i * 8);
            return v;
        }

        private static ulong ReadUInt64LEFromArray(byte[] data, int offset)
        {
            ulong lo = ReadUInt32LEPad(data, offset);
            ulong hi = ReadUInt32LEPad(data, offset + 4);
            return lo | (hi << 32);
        }
    }

    private sealed class SqlServerNativeConnection(
        TdsSession session,
        SqlServerConfig config,
        ConnectionPool? pool,
        Action? onDisposeGate)
        : IWebLingoStreamingDatabaseConnection
    {
        private readonly object _sync = new();
        private TdsSession? _session = session;
        private bool _inTransaction;
        private SqlServerCursor? _cursor;
        private bool _closed;

        public string Provider => "sqlserver";
        public string ServerVersion { get; } = session.ServerVersion;

        public WebLingoDatabaseRows Query(string sql, IReadOnlyList<KeyValuePair<string, object?>> values, int? timeoutSeconds)
            => Run(s =>
            {
                s.SetTimeout(timeoutSeconds, config.CommandTimeoutSeconds);
                SendStatement(s, sql, values);
                var (cols, rows, _) = s.ReadFullResponse();
                return new WebLingoDatabaseRows(cols, rows);
            });

        public IWebLingoDatabaseCursor OpenRows(string sql, IReadOnlyList<KeyValuePair<string, object?>> values, int? timeoutSeconds)
            => Run<IWebLingoDatabaseCursor>(s =>
            {
                s.SetTimeout(timeoutSeconds, config.CommandTimeoutSeconds);
                SendStatement(s, sql, values);
                var reader = s.CreateResponseReader();
                var cursor = SqlServerCursor.Open(this, s, reader);
                _cursor = cursor;
                return cursor;
            });

        public long Execute(string sql, IReadOnlyList<KeyValuePair<string, object?>> values, int? timeoutSeconds)
            => Run(s =>
            {
                s.SetTimeout(timeoutSeconds, config.CommandTimeoutSeconds);
                SendStatement(s, sql, values);
                var (_, _, affected) = s.ReadFullResponse();
                return Math.Max(0L, affected);
            });

        public void Begin(string? isolation) => Run(s =>
        {
            if (_inTransaction)
                throw Invalid("a transaction is open already: a connection's transactions do not nest");
            string beginSql = isolation switch
            {
                null => "BEGIN TRANSACTION",
                "readUncommitted" => "SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; BEGIN TRANSACTION",
                "readCommitted" => "SET TRANSACTION ISOLATION LEVEL READ COMMITTED; BEGIN TRANSACTION",
                "repeatableRead" => "SET TRANSACTION ISOLATION LEVEL REPEATABLE READ; BEGIN TRANSACTION",
                "serializable" => "SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRANSACTION",
                "snapshot" => "SET TRANSACTION ISOLATION LEVEL SNAPSHOT; BEGIN TRANSACTION",
                _ => throw Invalid($"'{isolation}' is not an isolation")
            };
            s.SetTimeout(null, config.CommandTimeoutSeconds);
            s.SendSqlBatch(beginSql);
            s.ReadFullResponse();
            _inTransaction = true;
            return true;
        });

        public void Commit() => Run(s =>
        {
            if (!_inTransaction) throw Invalid("no transaction is open to commit");
            _inTransaction = false;
            s.SetTimeout(null, config.CommandTimeoutSeconds);
            s.SendSqlBatch("COMMIT TRANSACTION");
            s.ReadFullResponse();
            s.TransactionDescriptor = 0;
            return true;
        });

        public void Rollback() => Run(s =>
        {
            if (!_inTransaction) throw Invalid("no transaction is open to roll back");
            _inTransaction = false;
            s.SetTimeout(null, config.CommandTimeoutSeconds);
            s.SendSqlBatch("ROLLBACK TRANSACTION");
            s.ReadFullResponse();
            s.TransactionDescriptor = 0;
            return true;
        });

        public void Dispose()
        {
            bool releaseGate = false;
            lock (_sync)
            {
                if (_closed) return;
                _closed = true;
                releaseGate = true;
                try { _cursor?.Dispose(); } catch { }
                var s = _session;
                _session = null;
                if (s is not null)
                {
                    if (_inTransaction)
                    {
                        _inTransaction = false;
                        try
                        {
                            if (s.IsHealthy)
                            {
                                s.SendSqlBatch("ROLLBACK TRANSACTION");
                                s.ReadFullResponse();
                                s.TransactionDescriptor = 0;
                            }
                        }
                        catch
                        {
                            s.MarkBroken();
                        }
                    }

                    if (pool is not null && s.IsHealthy && s.TransactionDescriptor == 0)
                    {
                        pool.Return(s);
                    }
                    else
                    {
                        s.Close();
                    }
                }
            }
            if (releaseGate)
            {
                onDisposeGate?.Invoke();
            }
        }

        private static void SendStatement(TdsSession s, string sql, IReadOnlyList<KeyValuePair<string, object?>> values)
        {
            if (values.Count == 0) s.SendSqlBatch(sql);
            else s.SendRpcExecuteSql(sql, values);
        }

        private T Run<T>(Func<TdsSession, T> operation, bool readingCursor = false)
        {
            lock (_sync)
            {
                if (_closed || _session is null) throw Invalid("the database is closed");
                if (!readingCursor && _cursor is not null) throw Invalid("a row cursor is open: finish or dispose it first");
                try
                {
                    return operation(_session);
                }
                catch (WebLingoDatabaseException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException)
                {
                    _session.MarkBroken();
                    throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed, NormalizeNewlines(ex.Message));
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException
                                           or InvalidCastException or OverflowException)
                {
                    throw Invalid(ex.Message);
                }
            }
        }

        private sealed class SqlServerCursor : IWebLingoDatabaseCursor
        {
            private readonly SqlServerNativeConnection _owner;
            private readonly TdsSession _session;
            private readonly TdsMessageReader _reader;
            private readonly ColumnMeta[] _meta;
            private readonly string[] _columns;
            private string? _pendingError;
            private bool _finished;

            private SqlServerCursor(
                SqlServerNativeConnection owner,
                TdsSession session,
                TdsMessageReader reader,
                ColumnMeta[] meta,
                string[] columns,
                bool finished)
            {
                _owner = owner;
                _session = session;
                _reader = reader;
                _meta = meta;
                _columns = columns;
                _finished = finished;
            }

            public static SqlServerCursor Open(SqlServerNativeConnection owner, TdsSession session, TdsMessageReader reader)
            {
                string? errorMessage = null;
                while (reader.HasMoreBytes())
                {
                    byte token = reader.ReadByte();
                    switch (token)
                    {
                        case TokenColMetaData:
                        {
                            var meta = TdsSession.ParseColMetaData(reader);
                            if (meta is not null)
                            {
                                var cols = new string[meta.Length];
                                for (int i = 0; i < meta.Length; i++) cols[i] = meta[i].Name;
                                return new SqlServerCursor(owner, session, reader, meta, cols, finished: false);
                            }
                            break;
                        }
                        case TokenDone:
                        case TokenDoneProc:
                        case TokenDoneInProc:
                            reader.SkipBytes(12);
                            break;
                        case TokenReturnStatus:
                            reader.ReadInt32LE();
                            break;
                        case TokenReturnValue:
                            TdsSession.SkipReturnValue(reader);
                            break;
                        case TokenEnvChange:
                            session.ParseEnvChange(reader);
                            break;
                        case TokenError:
                        {
                            string msg = TdsSession.ParseErrorOrInfo(reader);
                            errorMessage = errorMessage is null ? msg : errorMessage + "\n" + msg;
                            break;
                        }
                        case TokenInfo:
                            TdsSession.ParseErrorOrInfo(reader);
                            break;
                        case TokenOrder:
                        {
                            int len = reader.ReadUInt16LE();
                            reader.SkipBytes(len);
                            break;
                        }
                        case TokenFeatureExtAck:
                            TdsSession.SkipFeatureExtAck(reader);
                            break;
                        case TokenSessionState:
                        {
                            int len = reader.ReadInt32LE();
                            reader.SkipBytes(len);
                            break;
                        }
                        default:
                            reader.DrainToEnd();
                            throw new IOException($"Unsupported TDS token 0x{token:X2} while opening cursor.");
                    }
                }

                if (errorMessage is not null)
                {
                    throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed, NormalizeNewlines(errorMessage));
                }

                return new SqlServerCursor(owner, session, reader, [], [], finished: true);
            }

            public IReadOnlyList<string> Columns => _columns;

            public object?[]? Next() => _owner.Run<object?[]?>(_ =>
            {
                if (_owner._cursor != this) return null;
                if (_finished)
                {
                    Dispose();
                    return null;
                }
                try
                {
                    while (_reader.HasMoreBytes())
                    {
                        byte token = _reader.ReadByte();
                        switch (token)
                        {
                            case TokenRow:
                                return TdsSession.ParseRow(_reader, _meta);
                            case TokenNbcRow:
                                return TdsSession.ParseNbcRow(_reader, _meta);
                            case TokenDone:
                            case TokenDoneProc:
                            case TokenDoneInProc:
                                _reader.SkipBytes(12);
                                break;
                            case TokenReturnStatus:
                                _reader.ReadInt32LE();
                                break;
                            case TokenReturnValue:
                                TdsSession.SkipReturnValue(_reader);
                                break;
                            case TokenEnvChange:
                                _session.ParseEnvChange(_reader);
                                break;
                            case TokenError:
                            {
                                string msg = TdsSession.ParseErrorOrInfo(_reader);
                                _pendingError = _pendingError is null ? msg : _pendingError + "\n" + msg;
                                break;
                            }
                            case TokenInfo:
                                TdsSession.ParseErrorOrInfo(_reader);
                                break;
                            case TokenOrder:
                            {
                                int len = _reader.ReadUInt16LE();
                                _reader.SkipBytes(len);
                                break;
                            }
                            case TokenColMetaData:
                            {
                                // Subsequent result set: drain remainder of message.
                                _reader.DrainToEnd();
                                _finished = true;
                                break;
                            }
                            default:
                                _reader.DrainToEnd();
                                _finished = true;
                                break;
                        }
                        if (_finished) break;
                    }

                    _finished = true;
                    string? err = _pendingError;
                    Dispose();
                    if (err is not null)
                    {
                        throw new WebLingoDatabaseException(WebLingoDatabaseErrorKind.Failed, NormalizeNewlines(err));
                    }
                    return null;
                }
                catch
                {
                    _finished = true;
                    Dispose();
                    throw;
                }
            }, readingCursor: true);

            public void Dispose()
            {
                lock (_owner._sync)
                {
                    if (_owner._cursor != this) return;
                    _owner._cursor = null;
                    if (!_finished)
                    {
                        _finished = true;
                        try
                        {
                            // Drain remaining TDS tokens cleanly so the connection stays synchronized.
                            while (_reader.HasMoreBytes())
                            {
                                byte token = _reader.ReadByte();
                                switch (token)
                                {
                                    case TokenRow:
                                        TdsSession.ParseRow(_reader, _meta);
                                        break;
                                    case TokenNbcRow:
                                        TdsSession.ParseNbcRow(_reader, _meta);
                                        break;
                                    case TokenDone:
                                    case TokenDoneProc:
                                    case TokenDoneInProc:
                                        _reader.SkipBytes(12);
                                        break;
                                    case TokenReturnStatus:
                                        _reader.ReadInt32LE();
                                        break;
                                    case TokenEnvChange:
                                        _session.ParseEnvChange(_reader);
                                        break;
                                    case TokenError:
                                    case TokenInfo:
                                        TdsSession.ParseErrorOrInfo(_reader);
                                        break;
                                    default:
                                        _reader.DrainToEnd();
                                        break;
                                }
                            }
                        }
                        catch
                        {
                            _session.MarkBroken();
                        }
                    }
                }
            }
        }
    }
}
