using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using WebLingo.Platform.Abstractions;
namespace WebLingo.Platform.DotNet;

/// <summary>
/// The network on .NET and Native C# (specification, section 7.9): HTTP through WinHTTP (<c>winhttp.dll</c>) in Native C#
/// builds and <see cref="System.Net.Http.HttpClient"/> in .NET 10 builds, following no redirect so every host reached is
/// one the application may; TCP through <see cref="TcpClient"/> in both builds.
/// </summary>
public sealed class DotNetNetwork(IReadOnlyCollection<string>? allowed = null) : IWebLingoNetwork
{
    /// <summary>The largest body a response may have, which is read whole.</summary>
    public const int MaxBody = 64 * 1024 * 1024;

#if !NATIVE_CSHARP
    private static readonly System.Net.Http.HttpClient Client = new(new System.Net.Http.SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(30)
    })
    {
        Timeout = TimeSpan.FromSeconds(100)
    };
#endif

    public bool Allows(string host)
    {
        if (allowed is null) return true;
        foreach (var name in allowed)
        {
            if (string.Equals(name, host, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public WebLingoHttpIncoming Send(WebLingoHttpOutgoing request)
    {
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var address) || address is null || address.Scheme is not ("http" or "https"))
        {
            throw new WebLingoNetworkException(WebLingoNetworkErrorKind.InvalidAddress, $"'{request.Url}' is not an http or https address");
        }
        Check(address.Host);
#if NATIVE_CSHARP && MACOS
        return SendNativeHttp(request, address);
#elif NATIVE_CSHARP
        return SendWinHttp(request, address);
#else
        return SendDotNet(request, address);
#endif
    }

#if !NATIVE_CSHARP
    private static WebLingoHttpIncoming SendDotNet(WebLingoHttpOutgoing request, Uri address)
    {
        using var message = new System.Net.Http.HttpRequestMessage(new System.Net.Http.HttpMethod(request.Method), address);
        if (request.Body is { } body) message.Content = new System.Net.Http.ByteArrayContent(body);
        foreach (var (name, value) in request.Headers)
        {
            if (message.Headers.TryAddWithoutValidation(name, value)) continue;
            message.Content ??= new System.Net.Http.ByteArrayContent([]);
            if (!message.Content.Headers.TryAddWithoutValidation(name, value))
            {
                throw new WebLingoNetworkException(WebLingoNetworkErrorKind.InvalidAddress, $"'{name}' is not a header a request may have");
            }
        }
        try
        {
            using var response = Client.Send(message, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
            var headers = new List<KeyValuePair<string, string>>();
            foreach (var (name, values) in response.Headers) headers.Add(new(name.ToLowerInvariant(), string.Join(", ", values)));
            foreach (var (name, values) in response.Content.Headers) headers.Add(new(name.ToLowerInvariant(), string.Join(", ", values)));
            using var stream = response.Content.ReadAsStream();
            using var read = new MemoryStream();
            var buffer = new byte[81920];
            for (int count; (count = stream.Read(buffer, 0, buffer.Length)) > 0;)
            {
                if (read.Length + count > MaxBody)
                {
                    throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{request.Url}' gave a body larger than {MaxBody / (1024 * 1024)} MB");
                }
                read.Write(buffer, 0, count);
            }
            return new WebLingoHttpIncoming((int)response.StatusCode, headers, read.ToArray());
        }
        catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or IOException or TaskCanceledException or OperationCanceledException)
        {
            throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed,
                exception is TaskCanceledException or OperationCanceledException ? $"'{request.Url}' did not answer in time" : $"'{request.Url}': {exception.Message}");
        }
    }
#elif MACOS
    private static WebLingoHttpIncoming SendNativeHttp(WebLingoHttpOutgoing request, Uri address)
    {
        bool isHttps = string.Equals(address.Scheme, "https", StringComparison.OrdinalIgnoreCase);
        using var client = new TcpClient();
        try
        {
            client.ReceiveTimeout = 100_000;
            client.SendTimeout = 100_000;
            client.Connect(address.IdnHost, address.Port);
            Stream transport = client.GetStream();
            SslStream? ssl = null;
            if (isHttps)
            {
                ssl = new SslStream(transport, leaveInnerStreamOpen: false);
                ssl.AuthenticateAsClient(address.IdnHost);
                transport = ssl;
            }
            try
            {
                var sb = new StringBuilder();
                sb.Append(request.Method).Append(' ').Append(address.PathAndQuery).Append(" HTTP/1.1\r\n");
                bool hasHost = false, hasUserAgent = false, hasConnection = false, hasContentLength = false;
                foreach (var (name, value) in request.Headers)
                {
                    if (name.IndexOfAny(['\r', '\n']) >= 0 || value.IndexOfAny(['\r', '\n']) >= 0)
                        throw new WebLingoNetworkException(WebLingoNetworkErrorKind.InvalidAddress, $"'{name}' is not a header a request may have");
                    if (string.Equals(name, "Host", StringComparison.OrdinalIgnoreCase)) hasHost = true;
                    else if (string.Equals(name, "User-Agent", StringComparison.OrdinalIgnoreCase)) hasUserAgent = true;
                    else if (string.Equals(name, "Connection", StringComparison.OrdinalIgnoreCase)) hasConnection = true;
                    else if (string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase)) hasContentLength = true;
                    sb.Append(name).Append(": ").Append(value).Append("\r\n");
                }
                if (!hasHost)
                {
                    bool defaultPort = (isHttps && address.Port == 443) || (!isHttps && address.Port == 80);
                    sb.Append("Host: ").Append(address.IdnHost);
                    if (!defaultPort) sb.Append(':').Append(address.Port.ToString(CultureInfo.InvariantCulture));
                    sb.Append("\r\n");
                }
                if (!hasUserAgent) sb.Append("User-Agent: WebLingo\r\n");
                if (!hasConnection) sb.Append("Connection: close\r\n");
                byte[]? body = request.Body;
                if (!hasContentLength && body is { Length: > 0 })
                    sb.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                sb.Append("\r\n");

                byte[] headBytes = Encoding.ASCII.GetBytes(sb.ToString());
                transport.Write(headBytes, 0, headBytes.Length);
                if (body is { Length: > 0 }) transport.Write(body, 0, body.Length);
                transport.Flush();

                var reader = new HttpResponseReader(transport);
                string? statusLine = reader.ReadLine();
                if (statusLine is null)
                    throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{request.Url}': empty HTTP response");
                int sp1 = statusLine.IndexOf(' ');
                if (sp1 <= 0)
                    throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{request.Url}': malformed HTTP status line");
                int sp2 = statusLine.IndexOf(' ', sp1 + 1);
                string codeText = sp2 > sp1 ? statusLine[(sp1 + 1)..sp2] : statusLine[(sp1 + 1)..];
                if (!int.TryParse(codeText, NumberStyles.None, CultureInfo.InvariantCulture, out int statusCode))
                    throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{request.Url}': invalid HTTP status code '{codeText}'");

                var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                var order = new List<string>();
                long contentLength = -1;
                bool chunked = false;
                while (true)
                {
                    string? line = reader.ReadLine();
                    if (line is null || line.Length == 0) break;
                    int colon = line.IndexOf(':');
                    if (colon <= 0) continue;
                    string name = line[..colon].Trim().ToLowerInvariant();
                    string value = line[(colon + 1)..].Trim();
                    if (!grouped.TryGetValue(name, out var values))
                    {
                        values = [];
                        grouped[name] = values;
                        order.Add(name);
                    }
                    values.Add(value);
                    if (name == "content-length" && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedLen))
                        contentLength = parsedLen;
                    else if (name == "transfer-encoding" && value.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
                        chunked = true;
                }
                var headers = new List<KeyValuePair<string, string>>();
                foreach (var name in order) headers.Add(new(name, string.Join(", ", grouped[name])));

                bool noBody = string.Equals(request.Method, "HEAD", StringComparison.OrdinalIgnoreCase)
                    || statusCode is 204 or 304 || (statusCode >= 100 && statusCode < 200);
                byte[] responseBody;
                if (noBody) responseBody = [];
                else if (chunked) responseBody = reader.ReadChunked(request.Url);
                else if (contentLength >= 0) responseBody = reader.ReadFixed(contentLength, request.Url);
                else responseBody = reader.ReadToEnd(request.Url);

                return new WebLingoHttpIncoming(statusCode, headers, responseBody);
            }
            finally
            {
                ssl?.Dispose();
            }
        }
        catch (WebLingoNetworkException) { throw; }
        catch (Exception exception) when (exception is SocketException or IOException or InvalidOperationException)
        {
            throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{request.Url}': {exception.Message}");
        }
    }

    private sealed class HttpResponseReader(Stream stream)
    {
        private readonly byte[] _buf = new byte[16384];
        private int _pos;
        private int _len;

        private int ReadByteBuffered()
        {
            if (_pos >= _len)
            {
                _pos = 0;
                _len = stream.Read(_buf, 0, _buf.Length);
                if (_len <= 0) return -1;
            }
            return _buf[_pos++];
        }

        private int ReadBuffered(byte[] dest, int offset, int count)
        {
            if (_pos < _len)
            {
                int avail = _len - _pos;
                int take = avail < count ? avail : count;
                Buffer.BlockCopy(_buf, _pos, dest, offset, take);
                _pos += take;
                return take;
            }
            return stream.Read(dest, offset, count);
        }

        public string? ReadLine()
        {
            using var line = new MemoryStream();
            while (true)
            {
                int b = ReadByteBuffered();
                if (b < 0) return line.Length == 0 ? null : Encoding.Latin1.GetString(line.ToArray());
                if (b == '\n') break;
                if (b != '\r') line.WriteByte((byte)b);
            }
            return Encoding.Latin1.GetString(line.ToArray());
        }

        public byte[] ReadFixed(long length, string url)
        {
            if (length > MaxBody)
                throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{url}' gave a body larger than {MaxBody / (1024 * 1024)} MB");
            var result = new byte[(int)length];
            int filled = 0;
            while (filled < result.Length)
            {
                int got = ReadBuffered(result, filled, result.Length - filled);
                if (got <= 0) break;
                filled += got;
            }
            if (filled == result.Length) return result;
            var trimmed = new byte[filled];
            Buffer.BlockCopy(result, 0, trimmed, 0, filled);
            return trimmed;
        }

        public byte[] ReadChunked(string url)
        {
            using var ms = new MemoryStream();
            var tmp = new byte[16384];
            while (true)
            {
                string? sizeLine = ReadLine();
                if (sizeLine is null) break;
                int semi = sizeLine.IndexOf(';');
                string hex = (semi >= 0 ? sizeLine[..semi] : sizeLine).Trim();
                if (hex.Length == 0) continue;
                if (!long.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long chunkSize) || chunkSize < 0)
                    throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{url}': malformed chunk size '{hex}'");
                if (chunkSize == 0)
                {
                    while (ReadLine() is { Length: > 0 }) { }
                    break;
                }
                if (ms.Length + chunkSize > MaxBody)
                    throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{url}' gave a body larger than {MaxBody / (1024 * 1024)} MB");
                long remaining = chunkSize;
                while (remaining > 0)
                {
                    int want = remaining < tmp.Length ? (int)remaining : tmp.Length;
                    int got = ReadBuffered(tmp, 0, want);
                    if (got <= 0) throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{url}': truncated chunked body");
                    ms.Write(tmp, 0, got);
                    remaining -= got;
                }
                _ = ReadLine();
            }
            return ms.ToArray();
        }

        public byte[] ReadToEnd(string url)
        {
            using var ms = new MemoryStream();
            var tmp = new byte[16384];
            while (true)
            {
                int got = ReadBuffered(tmp, 0, tmp.Length);
                if (got <= 0) break;
                if (ms.Length + got > MaxBody)
                    throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{url}' gave a body larger than {MaxBody / (1024 * 1024)} MB");
                ms.Write(tmp, 0, got);
            }
            return ms.ToArray();
        }
    }
#else
    private static unsafe WebLingoHttpIncoming SendWinHttp(WebLingoHttpOutgoing request, Uri address)
    {
        const uint WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY = 4;
        const uint WINHTTP_ACCESS_TYPE_DEFAULT_PROXY = 0;
        const uint WINHTTP_FLAG_SECURE = 0x00800000;
        const uint WINHTTP_OPTION_DISABLE_FEATURE = 63;
        const uint WINHTTP_DISABLE_REDIRECTS = 0x00000002;
        const uint WINHTTP_ADDREQ_FLAG_ADD = 0x20000000;
        const uint WINHTTP_QUERY_STATUS_CODE = 19;
        const uint WINHTTP_QUERY_FLAG_NUMBER = 0x20000000;
        const int ERROR_WINHTTP_TIMEOUT = 12002;

        nint session = 0, connect = 0, hRequest = 0;
        try
        {
            string agent = "WebLingo";
            fixed (char* pAgent = agent)
            {
                session = WinHttpOpen(pAgent, WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY, null, null, 0);
                if (session == 0) session = WinHttpOpen(pAgent, WINHTTP_ACCESS_TYPE_DEFAULT_PROXY, null, null, 0);
            }
            if (session == 0) throw WinHttpError(request.Url, GetLastError());
            WinHttpSetTimeouts(session, 30_000, 30_000, 100_000, 100_000);

            string host = address.IdnHost;
            ushort port = (ushort)address.Port;
            fixed (char* pHost = host) connect = WinHttpConnect(session, pHost, port, 0);
            if (connect == 0) throw WinHttpError(request.Url, GetLastError());

            string verb = request.Method;
            string pathAndQuery = address.PathAndQuery;
            uint reqFlags = string.Equals(address.Scheme, "https", StringComparison.OrdinalIgnoreCase) ? WINHTTP_FLAG_SECURE : 0u;
            fixed (char* pVerb = verb)
            fixed (char* pPath = pathAndQuery)
            {
                hRequest = WinHttpOpenRequest(connect, pVerb, pPath, null, null, 0, reqFlags);
            }
            if (hRequest == 0) throw WinHttpError(request.Url, GetLastError());

            uint disableRedirects = WINHTTP_DISABLE_REDIRECTS;
            WinHttpSetOption(hRequest, WINHTTP_OPTION_DISABLE_FEATURE, &disableRedirects, 4);

            foreach (var (name, value) in request.Headers)
            {
                string line = $"{name}: {value}\r\n";
                fixed (char* pLine = line)
                {
                    if (WinHttpAddRequestHeaders(hRequest, pLine, uint.MaxValue, WINHTTP_ADDREQ_FLAG_ADD) == 0)
                        throw new WebLingoNetworkException(WebLingoNetworkErrorKind.InvalidAddress, $"'{name}' is not a header a request may have");
                }
            }

            byte[]? body = request.Body;
            int sendOk;
            if (body is { Length: > 0 })
            {
                fixed (byte* pBody = body)
                    sendOk = WinHttpSendRequest(hRequest, null, 0, pBody, (uint)body.Length, (uint)body.Length, 0);
            }
            else
            {
                sendOk = WinHttpSendRequest(hRequest, null, 0, null, 0, 0, 0);
            }
            if (sendOk == 0)
            {
                int err = GetLastError();
                if (err == ERROR_WINHTTP_TIMEOUT) throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{request.Url}' did not answer in time");
                throw WinHttpError(request.Url, err);
            }

            if (WinHttpReceiveResponse(hRequest, 0) == 0)
            {
                int err = GetLastError();
                if (err == ERROR_WINHTTP_TIMEOUT) throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{request.Url}' did not answer in time");
                throw WinHttpError(request.Url, err);
            }

            uint statusCode = 0;
            uint statusLen = 4;
            if (WinHttpQueryHeaders(hRequest, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, null, &statusCode, &statusLen, null) == 0)
                throw WinHttpError(request.Url, GetLastError());

            var headers = ReadWinHttpHeaders(hRequest);

            using var read = new MemoryStream();
            var buffer = new byte[81920];
            while (true)
            {
                uint avail = 0;
                if (WinHttpQueryDataAvailable(hRequest, &avail) == 0)
                    throw WinHttpError(request.Url, GetLastError());
                if (avail == 0) break;
                uint remaining = avail;
                while (remaining > 0)
                {
                    uint toRead = remaining < (uint)buffer.Length ? remaining : (uint)buffer.Length;
                    uint got = 0;
                    fixed (byte* pBuf = buffer)
                    {
                        if (WinHttpReadData(hRequest, pBuf, toRead, &got) == 0)
                            throw WinHttpError(request.Url, GetLastError());
                    }
                    if (got == 0) { remaining = 0; break; }
                    if (read.Length + got > MaxBody)
                        throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"'{request.Url}' gave a body larger than {MaxBody / (1024 * 1024)} MB");
                    read.Write(buffer, 0, (int)got);
                    remaining -= got;
                }
            }
            return new WebLingoHttpIncoming((int)statusCode, headers, read.ToArray());
        }
        finally
        {
            if (hRequest != 0) WinHttpCloseHandle(hRequest);
            if (connect != 0) WinHttpCloseHandle(connect);
            if (session != 0) WinHttpCloseHandle(session);
        }
    }

    private static unsafe List<KeyValuePair<string, string>> ReadWinHttpHeaders(nint hRequest)
    {
        const uint WINHTTP_QUERY_RAW_HEADERS_CRLF = 22;
        uint byteCount = 0;
        WinHttpQueryHeaders(hRequest, WINHTTP_QUERY_RAW_HEADERS_CRLF, null, null, &byteCount, null);
        var result = new List<KeyValuePair<string, string>>();
        if (byteCount == 0) return result;

        var chars = new char[byteCount / 2 + 1];
        fixed (char* pChars = chars)
        {
            if (WinHttpQueryHeaders(hRequest, WINHTTP_QUERY_RAW_HEADERS_CRLF, null, pChars, &byteCount, null) == 0)
                return result;
        }
        int charLen = (int)(byteCount / 2);
        while (charLen > 0 && chars[charLen - 1] == '\0') charLen--;
        string raw = new string(chars, 0, charLen);
        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var order = new List<string>();
        bool firstLine = true;
        foreach (var line in raw.Split("\r\n"))
        {
            if (firstLine) { firstLine = false; continue; }
            if (line.Length == 0) continue;
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string name = line[..colon].Trim().ToLowerInvariant();
            string value = line[(colon + 1)..].Trim();
            if (!grouped.TryGetValue(name, out var values))
            {
                values = [];
                grouped[name] = values;
                order.Add(name);
            }
            values.Add(value);
        }
        foreach (var name in order)
        {
            result.Add(new(name, string.Join(", ", grouped[name])));
        }
        return result;
    }

    private static WebLingoNetworkException WinHttpError(string url, int errorCode) =>
        new(WebLingoNetworkErrorKind.Failed, $"'{url}': WinHTTP error {errorCode}");

    [DllImport("kernel32.dll")]
    private static extern int GetLastError();

    [DllImport("winhttp.dll")]
    private static extern unsafe nint WinHttpOpen(char* userAgent, uint accessType, char* proxyName, char* proxyBypass, uint flags);

    [DllImport("winhttp.dll")]
    private static extern int WinHttpSetTimeouts(nint handle, int resolveTimeout, int connectTimeout, int sendTimeout, int receiveTimeout);

    [DllImport("winhttp.dll")]
    private static extern unsafe nint WinHttpConnect(nint session, char* serverName, ushort serverPort, uint reserved);

    [DllImport("winhttp.dll")]
    private static extern unsafe nint WinHttpOpenRequest(nint connect, char* verb, char* objectName, char* version, char* referrer, nint acceptTypes, uint flags);

    [DllImport("winhttp.dll")]
    private static extern unsafe int WinHttpSetOption(nint handle, uint option, void* buffer, uint bufferLength);

    [DllImport("winhttp.dll")]
    private static extern unsafe int WinHttpAddRequestHeaders(nint request, char* headers, uint headersLength, uint modifiers);

    [DllImport("winhttp.dll")]
    private static extern unsafe int WinHttpSendRequest(nint request, char* headers, uint headersLength, void* optional, uint optionalLength, uint totalLength, nuint context);

    [DllImport("winhttp.dll")]
    private static extern int WinHttpReceiveResponse(nint request, nint reserved);

    [DllImport("winhttp.dll")]
    private static extern unsafe int WinHttpQueryHeaders(nint request, uint infoLevel, char* name, void* buffer, uint* bufferLength, uint* index);

    [DllImport("winhttp.dll")]
    private static extern unsafe int WinHttpQueryDataAvailable(nint request, uint* bytesAvailable);

    [DllImport("winhttp.dll")]
    private static extern unsafe int WinHttpReadData(nint request, void* buffer, uint bytesToRead, uint* bytesRead);

    [DllImport("winhttp.dll")]
    private static extern int WinHttpCloseHandle(nint handle);
#endif

    public IWebLingoConnection Connect(string host, int port)
    {
        Check(host);
        var client = new TcpClient();
        try
        {
            client.Connect(host, port);
            return new Connection(client);
        }
        catch (Exception exception) when (exception is SocketException or IOException or ArgumentException)
        {
            client.Dispose();
            throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"{host}:{port}: {exception.Message}");
        }
    }

    private void Check(string host)
    {
        if (!Allows(host)) throw new WebLingoNetworkException(WebLingoNetworkErrorKind.NotAllowed, $"'{host}' is not a host this application may reach");
    }

    private sealed class Connection(TcpClient client) : IWebLingoConnection
    {
        private readonly NetworkStream _stream = client.GetStream();

        public byte[]? Read(int most)
        {
            var buffer = new byte[most];
            try
            {
                var count = _stream.Read(buffer, 0, most);
                return count == 0 ? null : buffer[..count];
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"the connection failed: {exception.Message}");
            }
        }

        public void Write(byte[] data)
        {
            try
            {
                _stream.Write(data, 0, data.Length);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                throw new WebLingoNetworkException(WebLingoNetworkErrorKind.Failed, $"the connection failed: {exception.Message}");
            }
        }

        public void Dispose()
        {
            _stream.Dispose();
            client.Dispose();
        }
    }
}
