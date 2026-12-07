#if !MACOS
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WebLingo.Platform.DotNet;

internal sealed class WindowsProcessCapture(nint job, nint process, Stream output, Stream error)
    : IDisposable
{
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateNoWindow = 0x08000000;
    private const uint UseStandardHandles = 0x00000100;
    private const uint InheritHandle = 1;
    private const uint WaitTimeout = 258;
    private const nuint HandleList = 0x00020002;
    private const nuint JobList = 0x0002000D;
    private const int BasicProcessIdList = 3;
    private const int MoreData = 234;
    private const uint Synchronize = 0x00100000;
    private const uint QueryLimitedInformation = 0x1000;
    private const int StopWaitMilliseconds = 5000;

    private nint _job = job;
    private nint _process = process;

    public Stream Output { get; } = output;
    public Stream Error { get; } = error;

    public static unsafe WindowsProcessCapture Start(string program, IReadOnlyList<string> arguments)
    {
        var pipeSecurity = new SecurityAttributes { Size = sizeof(SecurityAttributes), Inherit = 1 };
        Check(CreatePipe(out var childInput, out var unusedInput, ref pipeSecurity, 0) != 0);
        CloseHandle(unusedInput); // EOF from the first read.
        nint stdout = 0, childStdout = 0, stderr = 0, childStderr = 0, job = 0, process = 0;
        FileStream? output = null;
        FileStream? error = null;
        try
        {
            Check(CreatePipe(out stdout, out childStdout, ref pipeSecurity, 0) != 0);
            Check(CreatePipe(out stderr, out childStderr, ref pipeSecurity, 0) != 0);
            Check(SetHandleInformation(stdout, InheritHandle, 0) != 0);
            Check(SetHandleInformation(stderr, InheritHandle, 0) != 0);
            output = new FileStream(new SafeFileHandle(stdout, ownsHandle: true), FileAccess.Read);
            stdout = 0; // owned by FileStream now
            error = new FileStream(new SafeFileHandle(stderr, ownsHandle: true), FileAccess.Read);
            stderr = 0; // owned by FileStream now

            job = CreateJobObject(0, 0);
            Check(job != 0 && job != -1);
            var size = (nuint)0;
            _ = InitializeProcThreadAttributeList(0, 2, 0, ref size);
            var attributes = Marshal.AllocHGlobal(checked((nint)size));
            var inherited = Marshal.AllocHGlobal(3 * IntPtr.Size);
            var jobs = Marshal.AllocHGlobal(IntPtr.Size);
            try
            {
                Check(InitializeProcThreadAttributeList(attributes, 2, 0, ref size) != 0);
                try
                {
                    ((nint*)inherited)[0] = childInput;
                    ((nint*)inherited)[1] = childStdout;
                    ((nint*)inherited)[2] = childStderr;
                    *(nint*)jobs = job;
                    Check(UpdateProcThreadAttribute(attributes, 0, HandleList, inherited, (nuint)(3 * IntPtr.Size), 0, 0) != 0);
                    Check(UpdateProcThreadAttribute(attributes, 0, JobList, jobs, (nuint)IntPtr.Size, 0, 0) != 0);
                    var start = new StartupInfoEx
                    {
                        Size = sizeof(StartupInfoEx),
                        Flags = UseStandardHandles,
                        Input = childInput,
                        Output = childStdout,
                        Error = childStderr,
                        Attributes = attributes
                    };
                    var file = program.Trim();
                    var command = new StringBuilder();
                    if (file.StartsWith('"') && file.EndsWith('"')) command.Append(file);
                    else command.Append('"').Append(file).Append('"');
                    foreach (var argument in arguments) AppendArgument(command, argument);
                    var cmdChars = new char[command.Length + 1];
                    command.CopyTo(0, cmdChars, 0, command.Length);
                    command.Free();
                    fixed (char* cmdPtr = cmdChars)
                    {
                        Check(CreateProcess(0, cmdPtr, 0, 0, 1, ExtendedStartupInfoPresent | CreateNoWindow, 0, 0,
                            ref start, out var started) != 0);
                        process = started.Process;
                        if (started.Thread != 0) CloseHandle(started.Thread);
                    }
                }
                finally { DeleteProcThreadAttributeList(attributes); }
            }
            finally
            {
                Marshal.FreeHGlobal(jobs);
                Marshal.FreeHGlobal(inherited);
                Marshal.FreeHGlobal(attributes);
            }
            CloseHandle(childInput); childInput = 0;
            CloseHandle(childStdout); childStdout = 0;
            CloseHandle(childStderr); childStderr = 0;
            return new WindowsProcessCapture(job, process, output, error);
        }
        catch
        {
            if (childInput != 0) CloseHandle(childInput);
            if (childStdout != 0) CloseHandle(childStdout);
            if (childStderr != 0) CloseHandle(childStderr);
            if (process != 0 && job != 0) TerminateJobObject(job, 1);
            if (process != 0) CloseHandle(process);
            if (job != 0 && job != -1) CloseHandle(job);
            output?.Dispose();
            error?.Dispose();
            if (stdout != 0) CloseHandle(stdout);
            if (stderr != 0) CloseHandle(stderr);
            throw;
        }
    }

    public async Task<int> WaitForExitAsync(CancellationToken cancellation)
    {
        uint wait;
        while ((wait = WaitForSingleObject(_process, 0)) == WaitTimeout)
            await Task.Delay(10, cancellation).ConfigureAwait(false);
        Check(wait == 0);
        Check(GetExitCodeProcess(_process, out var code) != 0);
        return code;
    }

    public void Stop()
    {
        var members = OpenMembers();
        try
        {
            if (TerminateJobObject(_job, 1) == 0) return;
            var deadline = Environment.TickCount64 + StopWaitMilliseconds;
            _ = WaitForSingleObject(_process, Remaining(deadline));
            foreach (var member in members) _ = WaitForSingleObject(member, Remaining(deadline));
        }
        finally
        {
            foreach (var member in members) CloseHandle(member);
            members.Free();
        }
    }

    private static uint Remaining(long deadline) => (uint)Math.Max(0, deadline - Environment.TickCount64);

    private unsafe List<nint> OpenMembers()
    {
        var members = new List<nint>();
        for (var capacity = 64; capacity <= 4096; capacity *= 4)
        {
            var size = 2 * sizeof(uint) + capacity * IntPtr.Size;
            var list = Marshal.AllocHGlobal(size);
            try
            {
                if (QueryInformationJobObject(_job, BasicProcessIdList, list, (uint)size, 0) == 0)
                {
                    if (GetLastError() == MoreData) continue;
                    return members;
                }
                var assigned = *(int*)list;
                var listed = *(int*)((byte*)list + sizeof(uint));
                if (listed < assigned && capacity < 4096) continue;
                for (var index = 0; index < listed; index++)
                {
                    var id = (uint)*(nint*)((byte*)list + 2 * sizeof(uint) + index * IntPtr.Size);
                    var member = OpenProcess(Synchronize | QueryLimitedInformation, 0, id);
                    if (member != 0 && member != -1 && IsProcessInJob(member, _job, out var inJob) != 0 && inJob != 0)
                        members.Add(member);
                    else if (member != 0 && member != -1)
                        CloseHandle(member);
                }
                return members;
            }
            finally { Marshal.FreeHGlobal(list); }
        }
        return members;
    }

    public void Dispose()
    {
        Output.Dispose();
        Error.Dispose();
        if (_process != 0) { CloseHandle(_process); _process = 0; }
        if (_job != 0) { CloseHandle(_job); _job = 0; }
    }

    private static void AppendArgument(StringBuilder command, string value)
    {
        command.Append(' ');
        if (value.Length > 0 && !value.Any(static character => char.IsWhiteSpace(character) || character == '"'))
        {
            command.Append(value);
            return;
        }
        command.Append('"');
        var backslashes = 0;
        foreach (var character in value)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }
            command.Append('\\', character == '"' ? 2 * backslashes + 1 : backslashes).Append(character);
            backslashes = 0;
        }
        command.Append('\\', 2 * backslashes).Append('"');
    }

    private static void Check(bool succeeded)
    {
        if (!succeeded) throw new Win32Exception((int)GetLastError());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Size;
        public nint Descriptor;
        public int Inherit;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public ushort ShowWindow, ReservedSize;
        public nint ReservedPointer, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetLastError();

    [DllImport("kernel32.dll")]
    private static extern int CloseHandle(nint handle);

    [DllImport("kernel32.dll")]
    private static extern int CreatePipe(out nint read, out nint write, ref SecurityAttributes security, uint size);

    [DllImport("kernel32.dll")]
    private static extern int SetHandleInformation(nint handle, uint mask, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW")]
    private static extern nint CreateJobObject(nint security, nint name);

    [DllImport("kernel32.dll")]
    private static extern int InitializeProcThreadAttributeList(nint attributes, int count, uint flags, ref nuint size);

    [DllImport("kernel32.dll")]
    private static extern int UpdateProcThreadAttribute(nint attributes, uint flags, nuint attribute, nint value,
        nuint size, nint previous, nint returned);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(nint attributes);

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW")]
    private static extern unsafe int CreateProcess(nint application, char* command, nint processSecurity,
        nint threadSecurity, int inheritHandles, uint flags, nint environment, nint directory, ref StartupInfoEx start,
        out ProcessInformation process);

    [DllImport("kernel32.dll")]
    private static extern int TerminateJobObject(nint job, uint code);

    [DllImport("kernel32.dll")]
    private static extern int QueryInformationJobObject(nint job, int informationClass, nint information,
        uint length, nint returned);

    [DllImport("kernel32.dll")]
    private static extern nint OpenProcess(uint access, int inherit, uint processId);

    [DllImport("kernel32.dll")]
    private static extern int IsProcessInJob(nint process, nint job, out int result);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(nint handle, uint timeout);

    [DllImport("kernel32.dll")]
    private static extern int GetExitCodeProcess(nint process, out int code);
}
#endif
