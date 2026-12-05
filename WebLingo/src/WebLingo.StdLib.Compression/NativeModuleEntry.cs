#if NATIVE_CSHARP
using System.Runtime.InteropServices;
using WebLingo.Runtime;

namespace WebLingo.StdLib.Compression;

public static class NativeModuleEntry
{
    [UnmanagedCallersOnly(EntryPoint = WebLingoNativeModuleEntry.EntryPointName)]
    public static int Register(IntPtr contextHandle) =>
        WebLingoNativeModuleEntry.Dispatch(contextHandle, new WebLingoCompressionModule());
}
#endif
