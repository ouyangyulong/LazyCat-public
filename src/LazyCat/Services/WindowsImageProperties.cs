using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LazyCat.Services;

public readonly record struct ImageResolution(double Horizontal, double Vertical)
{
    public string Display => $"{Horizontal:0.##} × {Vertical:0.##} DPI";
}

/// <summary>Reads the same read-only image resolution properties exposed by Explorer.</summary>
public static class WindowsImageProperties
{
    public static ImageResolution? ReadResolution(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return OperatingSystem.IsWindows() ? ReadWindowsResolution(path, token) : null;
    }

    [SupportedOSPlatform("windows")]
    private static ImageResolution? ReadWindowsResolution(string path, CancellationToken token)
    {
        // The worker may already have a COM apartment. Balance only successful initialization.
        var initialized = CoInitializeEx(IntPtr.Zero, 0);
        if (initialized < 0 && initialized != unchecked((int)0x80010106)) return null;
        IPropertyStore? store = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out store) < 0 || store is null) return null;
            token.ThrowIfCancellationRequested();
            var x = ReadDouble(store, 5);
            token.ThrowIfCancellationRequested();
            var y = ReadDouble(store, 6);
            token.ThrowIfCancellationRequested();
            return x is > 0 && y is > 0 && double.IsFinite(x.Value) && double.IsFinite(y.Value)
                ? new ImageResolution(x.Value, y.Value) : null;
        }
        catch (COMException) { return null; }
        finally
        {
            if (store is not null) Marshal.ReleaseComObject(store);
            if (initialized >= 0) CoUninitialize();
        }
    }

    private static double? ReadDouble(IPropertyStore store, uint id)
    {
        var key = new PropertyKey { FormatId = new Guid("6444048F-4C8B-11D1-8B70-080036B11A03"), Id = id };
        var value = new PropVariant();
        try { return store.GetValue(ref key, out value) >= 0 && value.Type == 5 ? value.Double : null; } // VT_R8
        finally { PropVariantClear(ref value); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid FormatId; public uint Id; }

    // PROPVARIANT is 24 bytes on 64-bit Windows, 16 on 32-bit. The larger buffer is safe for both.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public double Double;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr context, uint flags,
        ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
}
