using System.Net.Sockets;
#if NATIVE_CSHARP
using System.Runtime.InteropServices;
#endif
namespace WebLingo.Hosting.DotNet;

/// <summary>
/// Cancellation-aware socket accept and stream read helpers shared by the standalone HTTP and FastCGI hosts. On .NET 10
/// these forward straight to <see cref="Socket.AcceptAsync(CancellationToken)"/> and
/// <see cref="Stream.ReadAsync(Memory{byte}, CancellationToken)"/>. Under Native C# (<c>NATIVE_CSHARP</c>), they hoist
/// the native <c>select</c>/<c>poll</c> buffers outside the wait loop so idle listeners and kept-alive connections use
/// constant stack space instead of hitting NativeCore's loop-scoped <c>stackalloc</c> overflow.
/// </summary>
public static class WebLingoNativeSocketIo
{
    public static ValueTask<Socket> AcceptAsync(Socket listener, CancellationToken cancellationToken)
    {
#if NATIVE_CSHARP
        return new ValueTask<Socket>(AcceptNativeAsync(listener, cancellationToken));
#else
        return listener.AcceptAsync(cancellationToken);
#endif
    }

    public static ValueTask<int> ReadAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
#if NATIVE_CSHARP
        if (stream is NetworkStream netStream)
            return new ValueTask<int>(ReadNetworkStreamNativeAsync(netStream, buffer, cancellationToken));
#endif
        return stream.ReadAsync(buffer, cancellationToken);
    }

#if NATIVE_CSHARP
    private static Task<Socket> AcceptNativeAsync(Socket listener, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<Socket>(cancellationToken);
        if (!cancellationToken.CanBeCanceled)
            return Task.Run(() => listener.Accept());
        return Task.Run(() =>
        {
            WaitSocketReadable(listener, cancellationToken, pollMilliseconds: 50, throwSocketException: true);
            return listener.Accept();
        }, cancellationToken);
    }

    private static Task<int> ReadNetworkStreamNativeAsync(
        NetworkStream stream,
        Memory<byte> buffer,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<int>(cancellationToken);
        if (MemoryMarshal.TryGetArray<byte>(buffer, out var segment) && segment.Array is { } array)
        {
            var offset = segment.Offset;
            var count = segment.Count;
            if (!cancellationToken.CanBeCanceled)
                return Task.Run(() => stream.Read(array, offset, count));
            return Task.Run(() =>
            {
                WaitSocketReadable(stream.Socket, cancellationToken, pollMilliseconds: 25, throwSocketException: false);
                return stream.Read(array, offset, count);
            }, cancellationToken);
        }
        return Task.Run(() =>
        {
            if (cancellationToken.CanBeCanceled)
                WaitSocketReadable(stream.Socket, cancellationToken, pollMilliseconds: 25, throwSocketException: false);
            if (buffer.IsEmpty)
                return stream.Read(Array.Empty<byte>(), 0, 0);
            var copy = new byte[buffer.Length];
            var read = stream.Read(copy, 0, copy.Length);
            if (read > 0) copy.AsSpan(0, read).CopyTo(buffer.Span);
            return read;
        }, cancellationToken);
    }

    private static unsafe void WaitSocketReadable(
        Socket socket,
        CancellationToken cancellationToken,
        int pollMilliseconds,
        bool throwSocketException)
    {
#if UNIX
        PollFd pfd;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pfd.Fd = (int)socket.Handle;
            pfd.Events = PollIn;
            pfd.Revents = 0;
            int ready = poll(&pfd, 1, pollMilliseconds);
            if (ready > 0) return;
            if (ready < 0)
            {
                int err = LastPosixError();
                if (err == Eintr) continue;
                cancellationToken.ThrowIfCancellationRequested();
                _ = socket.Handle;
                if (throwSocketException) throw new SocketException(err);
                throw new IOException("Unable to read data from the transport connection.");
            }
        }
#else
        nint* rset = stackalloc nint[65];
        int* tv = stackalloc int[2];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            nint handle = socket.Handle;
            *(uint*)rset = 1;
            rset[1] = handle;
            tv[0] = 0;
            tv[1] = pollMilliseconds * 1000;
            int ready = select(0, rset, null, null, tv);
            if (ready > 0) return;
            if (ready < 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _ = socket.Handle;
                if (throwSocketException) throw new SocketException(WSAGetLastError());
                throw new IOException("Unable to read data from the transport connection.");
            }
        }
#endif
    }

#if UNIX
    private const short PollIn = 0x0001;
    private const int Eintr = 4;

#if MACOS
    private const string LibC = "libSystem.B.dylib";

    [DllImport(LibC)]
    private static extern unsafe int* __error();

    private static unsafe int LastPosixError() => *__error();
#else
    private const string LibC = "libc";

    [DllImport(LibC)]
    private static extern unsafe int* __errno_location();

    private static unsafe int LastPosixError() => *__errno_location();
#endif

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [DllImport(LibC)]
    private static extern unsafe int poll(void* fds, uint nfds, int timeout);
#else
    [DllImport("ws2_32.dll")]
    private static extern unsafe int select(int nfds, void* readfds, void* writefds, void* exceptfds, void* timeout);

    [DllImport("ws2_32.dll")]
    private static extern int WSAGetLastError();
#endif
#endif
}
