#if !NATIVE_CSHARP
using System.Runtime.CompilerServices;
namespace System;

/// <summary>
/// Zero-overhead CLR counterpart to Native C#'s static explicit object disposal (<c>object.Free(o)</c>,
/// <c>object.FreeAndNil(ref o)</c>) so the same C# source compiles cleanly under both the .NET SDK and <c>ncs</c>
/// with no dependency on external compiler helper projects.
/// </summary>
public static class WebLingoNativeLifetime
{
    extension(object)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Free(object? instance) { }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void FreeAndNil<T>(ref T? instance) where T : class => instance = null;
    }
}

/// <summary>Zero-overhead CLR counterpart to Native C#'s instance <c>o.Free()</c>.</summary>
public static class WebLingoNativeLifetimeInstance
{
    extension(object? instance)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Free() { }
    }
}
#endif
