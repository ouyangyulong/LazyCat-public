using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using LazyCat.Core;

namespace LazyCat.Services;

public interface ISystemFileProperties
{
    NativeFileProperties Read(string path, CancellationToken token);
}

public sealed record NativeFileProperties(IReadOnlyDictionary<PropertyField, string> Values, IReadOnlyList<ExifEntry>? Exif = null)
{
    internal static NativeFileProperties Empty { get; } = new(new Dictionary<PropertyField, string>());
}

// Read-only native metadata. Missing properties stay absent so the shared reader can fill them.
public sealed class SystemFileProperties : ISystemFileProperties
{
    public static uint ReadSyncTransfer(string path)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var initialized = CoInitializeEx(IntPtr.Zero, 0);
        if (initialized < 0 && initialized != unchecked((int)0x80010106)) return 0;
        IPropertyStore? store = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 8, ref iid, out store) < 0 || store is null) return 0;
            if (PSGetPropertyKeyFromName("System.SyncTransferStatus", out var key) < 0) return 0;
            var value = new PropVariant();
            try { return store.GetValue(ref key, out value) >= 0 && PropVariantToDouble(ref value, out var number) >= 0 ? (uint)number : 0; }
            finally { PropVariantClear(ref value); }
        }
        catch (COMException) { return 0; }
        finally { if (store is not null) Marshal.ReleaseComObject(store); if (initialized >= 0) CoUninitialize(); }
    }
    public NativeFileProperties Read(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows() && BackgroundFileRead.Active)
        {
            // Opaque Shell handlers cannot borrow a protected cloud data handle.
            // Ordinary files stay resident while a non-writable handle is held.
            // Folder metadata comes from the shared filesystem reader instead.
            if (!WindowsVolumes.CanReadInBackground(path) || FileAvailability.Read(path).Managed || Directory.Exists(path))
                return NativeFileProperties.Empty;
            using var source = WindowsBackgroundRead.OpenForNativePreview(path);
            return ReadWindows(path, token);
        }
        if (OperatingSystem.IsWindows()) return ReadWindows(path, token);
        if (OperatingSystem.IsMacOS()) return MacFileProperties.Read(path, token);
        return NativeFileProperties.Empty;
    }

    [SupportedOSPlatform("windows")]
    private static NativeFileProperties ReadWindows(string path, CancellationToken token)
    {
        var result = new Dictionary<PropertyField, string>();
        var initialized = CoInitializeEx(IntPtr.Zero, 0);
        if (initialized < 0 && initialized != unchecked((int)0x80010106)) return NativeFileProperties.Empty;
        IPropertyStore? store = null;
        List<ExifEntry>? exif = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out store) < 0 || store is null) return NativeFileProperties.Empty;
            string? Text(string name)
            {
                token.ThrowIfCancellationRequested();
                if (PSGetPropertyKeyFromName(name, out var key) < 0) return null;
                var value = new PropVariant();
                var display = IntPtr.Zero;
                try
                {
                    if (store.GetValue(ref key, out value) < 0 || value.Type is 0 or 1
                        || PSFormatForDisplayAlloc(ref key, ref value, 0, out display) < 0) return null;
                    return Marshal.PtrToStringUni(display)?.Trim();
                }
                finally { if (display != IntPtr.Zero) Marshal.FreeCoTaskMem(display); PropVariantClear(ref value); }
            }
            double? Number(string name)
            {
                token.ThrowIfCancellationRequested();
                if (PSGetPropertyKeyFromName(name, out var key) < 0) return null;
                var value = new PropVariant();
                try
                {
                    return store.GetValue(ref key, out value) >= 0 && value.Type is not (0 or 1)
                        && PropVariantToDouble(ref value, out var number) >= 0 && double.IsFinite(number) ? number : null;
                }
                finally { PropVariantClear(ref value); }
            }
            void Add(PropertyField field, string? value) { if (!string.IsNullOrWhiteSpace(value)) result[field] = value; }
            Add(PropertyField.Type, Text("System.ItemTypeText"));
            Add(PropertyField.Album, Text("System.Music.AlbumTitle"));
            Add(PropertyField.AlbumId, Text("System.Music.AlbumID"));
            Add(PropertyField.Artist, Text("System.Music.Artist"));
            var width = Number("System.Image.HorizontalSize") ?? Number("System.Video.FrameWidth");
            var height = Number("System.Image.VerticalSize") ?? Number("System.Video.FrameHeight");
            if (width is > 0 && height is > 0) result[PropertyField.PixelDimensions] = $"{width:0} × {height:0} 像素";
            var x = Number("System.Image.HorizontalResolution");
            var y = Number("System.Image.VerticalResolution");
            if (x is > 0 && y is > 0) result[PropertyField.Resolution] = new ImageResolution(x.Value, y.Value).Display + "（系统属性）";
            var duration = Number("System.Media.Duration"); // 100-nanosecond units
            if (duration is > 0 && duration / TimeSpan.TicksPerSecond < TimeSpan.MaxValue.TotalSeconds)
                result[PropertyField.Duration] = FormatDuration(TimeSpan.FromSeconds(duration.Value / TimeSpan.TicksPerSecond));
            foreach (var (key, label) in new[] { ("CameraManufacturer", "相机厂商"), ("CameraModel", "相机型号"),
                ("DateTaken", "拍摄日期"), ("ExposureTime", "曝光时间"), ("FNumber", "光圈"), ("ISOSpeed", "ISO"), ("FocalLength", "焦距") })
            {
                var text = Text("System.Photo." + key);
                if (!string.IsNullOrWhiteSpace(text)) (exif ??= []).Add(new(label, text));
            }
        }
        catch (COMException) { /* Keep properties already read, and allow shared fallbacks. */ }
        finally
        {
            if (store is not null) Marshal.ReleaseComObject(store);
            if (initialized >= 0) CoUninitialize();
        }
        return new(result, exif);
    }

    internal static string FormatDuration(TimeSpan value) =>
        $"{(long)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}.{value.Milliseconds:000}";

    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid FormatId; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant { [FieldOffset(0)] public ushort Type; }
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
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr context, uint flags, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
    [DllImport("propsys.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int PSGetPropertyKeyFromName(string name, out PropertyKey key);
    [DllImport("propsys.dll")] private static extern int PSFormatForDisplayAlloc(ref PropertyKey key, ref PropVariant value, uint flags, out IntPtr display);
    [DllImport("propsys.dll")] private static extern int PropVariantToDouble(ref PropVariant value, out double number);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
}

internal static class MacFileProperties
{
    private const string Core = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Services = "/System/Library/Frameworks/CoreServices.framework/CoreServices";
    internal static NativeFileProperties Read(string path, CancellationToken token)
    {
        var result = new Dictionary<PropertyField, string>();
        var nativePath = CFStringCreateWithCString(IntPtr.Zero, path, 0x08000100);
        if (nativePath == IntPtr.Zero) return NativeFileProperties.Empty;
        var item = IntPtr.Zero;
        List<ExifEntry>? exif = null;
        try
        {
            item = MDItemCreate(IntPtr.Zero, nativePath);
            if (item == IntPtr.Zero) return NativeFileProperties.Empty;
            string? Get(string name)
            {
                token.ThrowIfCancellationRequested();
                var key = CFStringCreateWithCString(IntPtr.Zero, name, 0x08000100);
                if (key == IntPtr.Zero) return null;
                var value = IntPtr.Zero;
                try { value = MDItemCopyAttribute(item, key); return ReadValue(value); }
                finally { if (value != IntPtr.Zero) CFRelease(value); CFRelease(key); }
            }
            void Add(PropertyField field, string? value) { if (!string.IsNullOrWhiteSpace(value)) result[field] = value; }
            double? Number(string key) => double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;
            Add(PropertyField.Type, Get("kMDItemKind"));
            Add(PropertyField.Album, Get("kMDItemAlbum"));
            Add(PropertyField.Artist, Get("kMDItemAuthors"));
            var width = Number("kMDItemPixelWidth"); var height = Number("kMDItemPixelHeight");
            if (width is > 0 && height is > 0) result[PropertyField.PixelDimensions] = $"{width:0} × {height:0} 像素";
            var x = Number("kMDItemResolutionWidthDPI"); var y = Number("kMDItemResolutionHeightDPI");
            if (x is > 0 && y is > 0) result[PropertyField.Resolution] = new ImageResolution(x.Value, y.Value).Display + "（系统属性）";
            var seconds = Number("kMDItemDurationSeconds");
            if (seconds is > 0 && seconds < TimeSpan.MaxValue.TotalSeconds)
                result[PropertyField.Duration] = SystemFileProperties.FormatDuration(TimeSpan.FromSeconds(seconds.Value));
            foreach (var (key, label) in new[] { ("AcquisitionMake", "相机厂商"), ("AcquisitionModel", "相机型号"),
                ("ExposureTimeSeconds", "曝光秒数"), ("FNumber", "光圈"), ("ISOSpeed", "ISO"), ("FocalLength", "焦距") })
            {
                var text = Get("kMDItem" + key);
                if (!string.IsNullOrWhiteSpace(text)) (exif ??= []).Add(new(label, text));
            }
        }
        finally { if (item != IntPtr.Zero) CFRelease(item); CFRelease(nativePath); }
        return new(result, exif);
    }
    private static string? ReadValue(IntPtr value)
    {
        if (value == IntPtr.Zero) return null;
        var type = CFGetTypeID(value);
        if (type == CFStringGetTypeID())
        {
            var capacity = CFStringGetMaximumSizeForEncoding(CFStringGetLength(value), 0x08000100) + 1;
            if (capacity > int.MaxValue || capacity <= 0) return null;
            var buffer = new byte[(int)capacity];
            return CFStringGetCString(value, buffer, capacity, 0x08000100) != 0
                ? Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0)) : null;
        }
        if (type == CFArrayGetTypeID())
        {
            var items = new List<string>();
            for (nint i = 0; i < CFArrayGetCount(value); i++)
                if (ReadValue(CFArrayGetValueAtIndex(value, i)) is { Length: > 0 } text) items.Add(text);
            return string.Join("; ", items);
        }
        if (type == CFNumberGetTypeID() && CFNumberGetValue(value, 13, out var number) != 0)
            return number.ToString("R", CultureInfo.InvariantCulture);
        return null;
    }
    [DllImport(Services)] private static extern IntPtr MDItemCreate(IntPtr allocator, IntPtr path);
    [DllImport(Services)] private static extern IntPtr MDItemCopyAttribute(IntPtr item, IntPtr name);
    [DllImport(Core)] private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);
    [DllImport(Core)] private static extern void CFRelease(IntPtr value);
    [DllImport(Core)] private static extern nuint CFGetTypeID(IntPtr value);
    [DllImport(Core)] private static extern nuint CFStringGetTypeID();
    [DllImport(Core)] private static extern nint CFStringGetLength(IntPtr value);
    [DllImport(Core)] private static extern nint CFStringGetMaximumSizeForEncoding(nint length, uint encoding);
    [DllImport(Core)] private static extern byte CFStringGetCString(IntPtr value, byte[] buffer, nint capacity, uint encoding);
    [DllImport(Core)] private static extern nuint CFArrayGetTypeID();
    [DllImport(Core)] private static extern nint CFArrayGetCount(IntPtr value);
    [DllImport(Core)] private static extern IntPtr CFArrayGetValueAtIndex(IntPtr value, nint index);
    [DllImport(Core)] private static extern nuint CFNumberGetTypeID();
    [DllImport(Core)] private static extern byte CFNumberGetValue(IntPtr value, nint type, out double number);
}
