#if !NATIVE_CSHARP
using System.Collections;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WebLingo.Platform.DotNet;

/// <summary>
/// A program run on Linux or macOS as a process group's leader, its output and errors read from pipes, so that
/// stopping it stops its descendants too; the two systems differing in how a pipe is made and in one constant.
/// </summary>
internal sealed class UnixProcessCapture(int pid, Stream output, Stream error) : IDisposable
{
    private const short SetProcessGroup = 2;
    private const int CloseOnExec = 0x80000;
    private const int SetDescriptorFlags = 2;
    private const int CloseOnExecFlag = 1;
    private static readonly int DuplicateCloseOnExec = OperatingSystem.IsMacOS() ? 67 : 1030;
    private const int ExecuteAccess = 1;
    private const int NoHang = 1;
    private const int Interrupted = 4;
    private const int NoChild = 10;
    private const int NoSuchFile = 2;
    private const int KillSignal = 9;
    private bool _reaped;

    public Stream Output { get; } = output;
    public Stream Error { get; } = error;

    public static UnixProcessCapture Start(string program, IReadOnlyList<string> arguments)
    {
        var executable = ResolveExecutable(program);
        using var argv = new Utf8Vector(arguments.Prepend(program));
        using var environment = new Utf8Vector(Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .Select(static entry => $"{entry.Key}={entry.Value}"));
        var (outputReader, outputWriter) = OpenPipe();
        using var childOutput = outputWriter;
        SafeFileHandle? errorReader = null;
        FileStream? output = null;
        FileStream? error = null;
        try
        {
            var (reader, writer) = OpenPipe();
            errorReader = reader;
            using var childError = writer;
            output = new FileStream(outputReader, FileAccess.Read);
            error = new FileStream(errorReader, FileAccess.Read);
            var pid = Spawn(executable, argv.Entries, environment.Entries, childOutput, childError);
            return new UnixProcessCapture(pid, output, error);
        }
        catch
        {
            output?.Dispose();
            error?.Dispose();
            outputReader.Dispose();
            errorReader?.Dispose();
            throw;
        }
    }

    private static unsafe int Spawn(string executable, nint[] args, nint[] environment, SafeFileHandle output, SafeFileHandle error)
    {
        // libc owns the layout. These aligned buffers cover the glibc and musl spawn types on supported Linux ABIs, and
        // macOS's, each a pointer its init allocates.
        var attributes = Marshal.AllocHGlobal(512);
        var actions = Marshal.AllocHGlobal(512);
        try
        {
            Check(posix_spawnattr_init(attributes));
            try
            {
                Check(posix_spawnattr_setflags(attributes, SetProcessGroup));
                Check(posix_spawnattr_setpgroup(attributes, 0));
                Check(posix_spawn_file_actions_init(actions));
                try
                {
                    Check(posix_spawn_file_actions_addopen(actions, 0, "/dev/null", 0, 0));
                    Check(posix_spawn_file_actions_adddup2(actions, (int)output.DangerousGetHandle(), 1));
                    Check(posix_spawn_file_actions_adddup2(actions, (int)error.DangerousGetHandle(), 2));
                    Check(posix_spawn(out var pid, executable, actions, attributes, args, environment));
                    return pid;
                }
                finally { _ = posix_spawn_file_actions_destroy(actions); }
            }
            finally { _ = posix_spawnattr_destroy(attributes); }
        }
        finally
        {
            Marshal.FreeHGlobal(actions);
            Marshal.FreeHGlobal(attributes);
        }
    }

    public async Task<int> WaitForExitAsync(CancellationToken cancellation)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (TryReap(NoHang, out var code)) return code;
            await Task.Delay(10, cancellation).ConfigureAwait(false);
        }
    }

    public void Stop()
    {
        if (_reaped) return;
        _ = kill(-pid, KillSignal);
        // Reap our direct child after signaling the entire group. A descendant may already have been reparented.
        try { _ = TryReap(0, out _); }
        catch (Win32Exception) { }
    }

    public void Dispose()
    {
        Output.Dispose();
        Error.Dispose();
    }

    private unsafe bool TryReap(int options, out int code)
    {
        code = 0;
        int result, status;
        do
        {
            result = waitpid(pid, out status, options);
        } while (result < 0 && Marshal.GetLastPInvokeError() == Interrupted);
        if (result == 0) return false;
        if (result == pid)
        {
            _reaped = true;
            var signal = status & 0x7f;
            code = signal == 0 ? (status >> 8) & 0xff : 128 + signal;
            return true;
        }
        var error = Marshal.GetLastPInvokeError();
        if (error == NoChild) _reaped = true; // Our PID can already have been recycled.
        throw new Win32Exception(error);
    }

    private static unsafe string ResolveExecutable(string program)
    {
        if (Path.IsPathRooted(program)) return program;
        if (Environment.ProcessPath is { } host && Path.GetDirectoryName(host) is { } directory)
        {
            var besideHost = Path.Combine(directory, program);
            if (File.Exists(besideHost)) return besideHost;
        }
        var local = Path.GetFullPath(program);
        if (File.Exists(local)) return local;
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(folder, program);
            if (access(candidate, ExecuteAccess) == 0 && !Directory.Exists(candidate)) return candidate;
        }
        throw new Win32Exception(NoSuchFile);
    }

    private static unsafe (SafeFileHandle Read, SafeFileHandle Write) OpenPipe()
    {
        var descriptors = new int[2];
        // macOS has no pipe2: its pipe's ends are made close-on-exec just after, as .NET's own pipes are there, so that a
        // program another thread starts between the two may inherit them, and keep this capture reading until it ends.
        var made = OperatingSystem.IsMacOS() ? pipe(descriptors) : pipe2(descriptors, CloseOnExec);
        if (made != 0) throw new Win32Exception();
        var read = new SafeFileHandle(descriptors[0], ownsHandle: true);
        var write = new SafeFileHandle(descriptors[1], ownsHandle: true);
        if (OperatingSystem.IsMacOS() && (fcntl(descriptors[0], SetDescriptorFlags, CloseOnExecFlag) != 0
                                          || fcntl(descriptors[1], SetDescriptorFlags, CloseOnExecFlag) != 0))
        {
            read.Dispose();
            write.Dispose();
            throw new Win32Exception();
        }
        try { return (AboveStandardStreams(ref read), AboveStandardStreams(ref write)); }
        catch
        {
            read.Dispose();
            write.Dispose();
            throw;
        }
    }

    private static SafeFileHandle AboveStandardStreams(ref SafeFileHandle handle)
    {
        var descriptor = (int)handle.DangerousGetHandle();
        if (descriptor >= 3) return handle;
        var duplicate = fcntl(descriptor, DuplicateCloseOnExec, 3);
        if (duplicate < 0) throw new Win32Exception();
        handle.Dispose();
        return handle = new SafeFileHandle(duplicate, ownsHandle: true);
    }

    private static void Check(int result)
    {
        if (result != 0) throw new Win32Exception(result);
    }

    private sealed class Utf8Vector : IDisposable
    {
        public nint[] Entries { get; }

        public Utf8Vector(IEnumerable<string> values)
        {
            var strings = values.ToArray();
            Entries = new nint[strings.Length + 1];
            try
            {
                for (var index = 0; index < strings.Length; index++)
                    Entries[index] = Marshal.StringToCoTaskMemUTF8(strings[index]);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            foreach (var pointer in Entries) Marshal.FreeCoTaskMem(pointer);
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int pipe2([Out] int[] descriptors, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int pipe([Out] int[] descriptors);

    [DllImport("libc", SetLastError = true)]
    private static extern int fcntl(int descriptor, int command, int argument);

    [DllImport("libc")]
    private static extern int access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    [DllImport("libc")]
    private static extern int posix_spawnattr_init(nint attributes);

    [DllImport("libc")]
    private static extern int posix_spawnattr_destroy(nint attributes);

    [DllImport("libc")]
    private static extern int posix_spawnattr_setflags(nint attributes, short flags);

    [DllImport("libc")]
    private static extern int posix_spawnattr_setpgroup(nint attributes, int group);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_init(nint actions);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_destroy(nint actions);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_addopen(nint actions, int descriptor,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mode);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_adddup2(nint actions, int source, int destination);

    [DllImport("libc")]
    private static extern int posix_spawn(out int pid, [MarshalAs(UnmanagedType.LPUTF8Str)] string executable,
        nint actions, nint attributes, nint[] arguments, nint[] environment);

    [DllImport("libc", SetLastError = true)]
    private static extern int waitpid(int pid, out int status, int options);

    [DllImport("libc")]
    private static extern int kill(int pid, int signal);
}
#elif UNIX
using System.Collections;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WebLingo.Platform.DotNet;

/// <summary>
/// Native C# POSIX process capture (macOS and Linux) using blittable C library P/Invokes: runs the child as a
/// process group leader with piped stdout/stderr so stopping it stops descendants as well.
/// </summary>
internal sealed class UnixProcessCapture(int pid, Stream output, Stream error) : IDisposable
{
    private const short SetProcessGroup = 2;
    private const int SetDescriptorFlags = 2;
    private const int CloseOnExecFlag = 1;
#if MACOS
    private const int DuplicateCloseOnExec = 67;
    private const string LibC = "libSystem.B.dylib";
#else
    private const int DuplicateCloseOnExec = 1030;
    private const string LibC = "libc";
#endif
    private const int ExecuteAccess = 1;
    private const int NoHang = 1;
    private const int Interrupted = 4;
    private const int NoChild = 10;
    private const int NoSuchFile = 2;
    private const int KillSignal = 9;
    private bool _reaped;

    public Stream Output { get; } = output;
    public Stream Error { get; } = error;

    public static UnixProcessCapture Start(string program, IReadOnlyList<string> arguments)
    {
        var executable = ResolveExecutable(program);
        var argStrings = new string[arguments.Count + 1];
        argStrings[0] = program;
        for (int i = 0; i < arguments.Count; i++) argStrings[i + 1] = arguments[i];

        var envList = new List<string>();
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
            envList.Add($"{entry.Key}={entry.Value}");

        using var argv = new Utf8Vector(argStrings);
        using var environment = new Utf8Vector(envList);
        var (outputReader, outputWriter) = OpenPipe();
        using var childOutput = outputWriter;
        SafeFileHandle? errorReader = null;
        FileStream? output = null;
        FileStream? error = null;
        try
        {
            var (reader, writer) = OpenPipe();
            errorReader = reader;
            using var childError = writer;
            output = new FileStream(outputReader, FileAccess.Read);
            error = new FileStream(errorReader, FileAccess.Read);
            var pid = Spawn(executable, argv.Entries, environment.Entries, childOutput, childError);
            return new UnixProcessCapture(pid, output, error);
        }
        catch
        {
            output?.Dispose();
            error?.Dispose();
            outputReader.Dispose();
            errorReader?.Dispose();
            throw;
        }
    }

    private static unsafe int Spawn(string executable, nint[] args, nint[] environment, SafeFileHandle output, SafeFileHandle error)
    {
        var attributes = Marshal.AllocHGlobal(512);
        var actions = Marshal.AllocHGlobal(512);
        try
        {
            Check(posix_spawnattr_init(attributes));
            try
            {
                Check(posix_spawnattr_setflags(attributes, SetProcessGroup));
                Check(posix_spawnattr_setpgroup(attributes, 0));
                Check(posix_spawn_file_actions_init(actions));
                try
                {
                    ReadOnlySpan<byte> devNull = "/dev/null\0"u8;
                    fixed (byte* pNull = devNull)
                        Check(posix_spawn_file_actions_addopen(actions, 0, pNull, 0, 0));
                    Check(posix_spawn_file_actions_adddup2(actions, (int)output.DangerousGetHandle(), 1));
                    Check(posix_spawn_file_actions_adddup2(actions, (int)error.DangerousGetHandle(), 2));
                    byte[] exeUtf8 = ToUtf8Null(executable);
                    int pid = 0;
                    fixed (byte* pExe = exeUtf8)
                    fixed (nint* pArgs = args)
                    fixed (nint* pEnv = environment)
                    {
                        Check(posix_spawn(&pid, pExe, actions, attributes, pArgs, pEnv));
                    }
                    return pid;
                }
                finally { _ = posix_spawn_file_actions_destroy(actions); }
            }
            finally { _ = posix_spawnattr_destroy(attributes); }
        }
        finally
        {
            Marshal.FreeHGlobal(actions);
            Marshal.FreeHGlobal(attributes);
        }
    }

    public async Task<int> WaitForExitAsync(CancellationToken cancellation)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (TryReap(NoHang, out var code)) return code;
            await Task.Delay(10, cancellation).ConfigureAwait(false);
        }
    }

    public void Stop()
    {
        if (_reaped) return;
        _ = kill(-pid, KillSignal);
        try { _ = TryReap(0, out _); }
        catch (Win32Exception) { }
    }

    public void Dispose()
    {
        Output.Dispose();
        Error.Dispose();
    }

    private unsafe bool TryReap(int options, out int code)
    {
        code = 0;
        int result, status = 0;
        do
        {
            result = waitpid(pid, &status, options);
        } while (result < 0 && Errno() == Interrupted);
        if (result == 0) return false;
        if (result == pid)
        {
            _reaped = true;
            var signal = status & 0x7f;
            code = signal == 0 ? (status >> 8) & 0xff : 128 + signal;
            return true;
        }
        var error = Errno();
        if (error == NoChild) _reaped = true;
        throw new Win32Exception(error);
    }

    private static unsafe string ResolveExecutable(string program)
    {
        if (Path.IsPathRooted(program)) return program;
        if (Environment.ProcessPath is { } host && Path.GetDirectoryName(host) is { } directory)
        {
            var besideHost = Path.Combine(directory, program);
            if (File.Exists(besideHost)) return besideHost;
        }
        var local = Path.GetFullPath(program);
        if (File.Exists(local)) return local;
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(folder, program);
            byte[] utf8 = ToUtf8Null(candidate);
            fixed (byte* p = utf8)
            {
                if (access(p, ExecuteAccess) == 0 && !Directory.Exists(candidate)) return candidate;
            }
        }
        throw new Win32Exception(NoSuchFile);
    }

    private static unsafe (SafeFileHandle Read, SafeFileHandle Write) OpenPipe()
    {
        int* descriptors = stackalloc int[2];
        if (pipe(descriptors) != 0) throw new Win32Exception(Errno());
        var read = new SafeFileHandle(descriptors[0], ownsHandle: true);
        var write = new SafeFileHandle(descriptors[1], ownsHandle: true);
        if (fcntl(descriptors[0], SetDescriptorFlags, CloseOnExecFlag) != 0
            || fcntl(descriptors[1], SetDescriptorFlags, CloseOnExecFlag) != 0)
        {
            int err = Errno();
            read.Dispose();
            write.Dispose();
            throw new Win32Exception(err);
        }
        try { return (AboveStandardStreams(ref read), AboveStandardStreams(ref write)); }
        catch
        {
            read.Dispose();
            write.Dispose();
            throw;
        }
    }

    private static SafeFileHandle AboveStandardStreams(ref SafeFileHandle handle)
    {
        var descriptor = (int)handle.DangerousGetHandle();
        if (descriptor >= 3) return handle;
        var duplicate = fcntl(descriptor, DuplicateCloseOnExec, 3);
        if (duplicate < 0) throw new Win32Exception(Errno());
        handle.Dispose();
        return handle = new SafeFileHandle(duplicate, ownsHandle: true);
    }

    private static void Check(int result)
    {
        if (result != 0) throw new Win32Exception(result);
    }

#if MACOS
    private static unsafe int Errno() => *__error();
#else
    private static unsafe int Errno() => *__errno_location();
#endif

    private static byte[] ToUtf8Null(string text)
    {
        int len = Encoding.UTF8.GetByteCount(text);
        var buf = new byte[len + 1];
        Encoding.UTF8.GetBytes(text, 0, text.Length, buf, 0);
        buf[len] = 0;
        return buf;
    }

    private sealed class Utf8Vector : IDisposable
    {
        public nint[] Entries { get; }

        public unsafe Utf8Vector(IReadOnlyList<string> values)
        {
            Entries = new nint[values.Count + 1];
            try
            {
                for (var index = 0; index < values.Count; index++)
                {
                    byte[] utf8 = ToUtf8Null(values[index]);
                    nint mem = Marshal.AllocHGlobal(utf8.Length);
                    byte* dst = (byte*)mem;
                    for (int k = 0; k < utf8.Length; k++) dst[k] = utf8[k];
                    Entries[index] = mem;
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            foreach (var pointer in Entries)
            {
                if (pointer != 0) Marshal.FreeHGlobal(pointer);
            }
        }
    }

#if MACOS
    [DllImport(LibC)]
    private static extern unsafe int* __error();
#else
    [DllImport(LibC)]
    private static extern unsafe int* __errno_location();
#endif

    [DllImport(LibC)]
    private static extern unsafe int pipe(int* descriptors);

    [DllImport(LibC)]
    private static extern int fcntl(int descriptor, int command, int argument);

    [DllImport(LibC)]
    private static extern unsafe int access(byte* path, int mode);

    [DllImport(LibC)]
    private static extern int posix_spawnattr_init(nint attributes);

    [DllImport(LibC)]
    private static extern int posix_spawnattr_destroy(nint attributes);

    [DllImport(LibC)]
    private static extern int posix_spawnattr_setflags(nint attributes, short flags);

    [DllImport(LibC)]
    private static extern int posix_spawnattr_setpgroup(nint attributes, int group);

    [DllImport(LibC)]
    private static extern int posix_spawn_file_actions_init(nint actions);

    [DllImport(LibC)]
    private static extern int posix_spawn_file_actions_destroy(nint actions);

    [DllImport(LibC)]
    private static extern unsafe int posix_spawn_file_actions_addopen(nint actions, int descriptor, byte* path, int flags, int mode);

    [DllImport(LibC)]
    private static extern int posix_spawn_file_actions_adddup2(nint actions, int source, int destination);

    [DllImport(LibC)]
    private static extern unsafe int posix_spawn(int* pid, byte* executable, nint actions, nint attributes, nint* arguments, nint* environment);

    [DllImport(LibC)]
    private static extern unsafe int waitpid(int pid, int* status, int options);

    [DllImport(LibC)]
    private static extern int kill(int pid, int signal);
}
#endif
