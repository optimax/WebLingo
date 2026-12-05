#if NATIVE_CSHARP
using System.Runtime.InteropServices;

namespace WebLingo.Runtime;

/// <summary>
/// Context passed across the unmanaged <c>weblingo_native_module</c> entry point via <see cref="GCHandle"/>
/// when loading Native C# module DLLs (<c>std\*.dll</c>, <c>windows\*.dll</c>) dynamically at runtime.
/// </summary>
public sealed class WebLingoNativeLoadContext(IWebLingoNativeRegistry registry)
{
    public IWebLingoNativeRegistry Registry { get; } = registry;
    public string? Error { get; set; }
}

/// <summary>
/// Safe dispatch helper invoked by each native module DLL's <c>[UnmanagedCallersOnly(EntryPoint = "weblingo_native_module")]</c>
/// entry point so managed exceptions never unwind across the unmanaged ABI boundary.
/// </summary>
public static class WebLingoNativeModuleEntry
{
    public const string EntryPointName = "weblingo_native_module";

    public static int Dispatch(IntPtr contextHandle, IWebLingoNativeModule module)
    {
        var context = (WebLingoNativeLoadContext)GCHandle.FromIntPtr(contextHandle).Target!;
        try
        {
            module.Register(context.Registry);
            return 0;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            context.Error = exception.InnerException?.Message ?? exception.Message;
            return 1;
        }
    }
}
#endif
