using System.Runtime.InteropServices;

namespace LazyCat.Core;

internal static class MacMemoryPressure
{
    // XNU exports dispatch pressure flags here, not the internal 0-based VM enum.
    // Query only; never trigger pressure, purge memory, or wait for a GC snapshot.
    public static bool TryRead(out bool elevated)
    {
        elevated = false;
        if (!OperatingSystem.IsMacOS()) return false;
        nuint size = sizeof(uint);
        return sysctlbyname("kern.memorystatus_vm_pressure_level", out var flags, ref size, IntPtr.Zero, 0) == 0
            && size == sizeof(uint) && TryClassify(flags, out elevated);
    }

    internal static bool TryClassify(uint flags, out bool elevated)
    {
        elevated = flags is 2 or 4; // DISPATCH_MEMORYPRESSURE_WARN / CRITICAL
        return flags is 1 or 2 or 4;
    }

    [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)]
    private static extern int sysctlbyname([MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        out uint value, ref nuint size, IntPtr newValue, nuint newSize);
}
