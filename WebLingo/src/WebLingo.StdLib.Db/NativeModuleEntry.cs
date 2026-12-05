#if NATIVE_CSHARP
using System.Runtime.InteropServices;
using WebLingo.Runtime;

namespace WebLingo.StdLib.Db;

internal static class NativeModuleEntry
{
    [UnmanagedCallersOnly(EntryPoint = "weblingo_native_module")]
    public static int Register(IntPtr context) =>
        WebLingoNativeModuleEntry.Dispatch(context, new WebLingoDbModule());
}
#endif
