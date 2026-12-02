using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace LazyCat.Core;

// Finder's package and volume rules come from Foundation, not filename extensions.
public static class MacFileSystem
{
    // SF_DATALESS is a File Provider placeholder. Reading its payload can wait for a download.
    public static bool IsDataLess(string path) => OperatingSystem.IsMacOS() && Native.IsDataLess(path);

    public static FileAvailability ReadAvailability(string path)
    {
        if (!OperatingSystem.IsMacOS()) return new(FileResidence.Local, true);
        var flags = Native.ReadFlags(path);
        return flags is null ? new(FileResidence.Unknown, false)
            : (flags.Value & 0x40000000) != 0 ? new(FileResidence.Cloud, false, Managed: true)
            : new(FileResidence.Local, true, Managed: Native.IsInSyncRoot(path));
    }

    public static bool IsPackage(string path) => OperatingSystem.IsMacOS() && Directory.Exists(path)
        && Native.ReadBoolean(path, "kCFURLIsPackageKey") == true;

    public static string? FindPackageAncestor(string path)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        var directory = Directory.Exists(path) ? Path.GetFullPath(path) : Path.GetDirectoryName(Path.GetFullPath(path));
        while (directory is not null)
        {
            if (IsPackage(directory)) return directory;
            directory = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory));
        }
        return null;
    }

    public static void RequireBrowsableDirectory(string path)
    {
        if (FindPackageAncestor(path) is { } package)
            throw new NotSupportedException($"“{Path.GetFileName(package)}”是 macOS 软件包，不能作为普通文件夹浏览。请在 Finder 中查看或使用系统应用打开。");
    }

    public static IReadOnlyList<(string Path, string Name)> GetBrowsableVolumes() =>
        OperatingSystem.IsMacOS() ? Native.Volumes() : Array.Empty<(string, string)>();

    [SupportedOSPlatform("macos")]
    private static class Native
    {
        // Public Darwin ATTR_CMNEXT_EXT_FLAGS / EF_IS_SYNC_ROOT. Query metadata only;
        // downloaded provider items retain their identity without guessing provider paths.
        public static bool IsInSyncRoot(string path)
        {
            var current = Path.GetFullPath(path);
            for (var depth = 0; depth < 128; depth++)
            {
                var attributes = new AttributeList { Count = 5, Fork = 0x200 };
                var buffer = new byte[12];
                if (getattrlist(current, ref attributes, buffer, (nuint)buffer.Length, 0x20) == 0
                    && BitConverter.ToUInt32(buffer, 0) >= 12 && (BitConverter.ToUInt64(buffer, 4) & 4) != 0) return true;
                var parent = Path.GetDirectoryName(current);
                if (parent is null || parent == current) break;
                current = parent;
            }
            return false;
        }
        public static bool IsDataLess(string path) => ReadFlags(path) is { } flags && (flags & 0x40000000) != 0;
        public static uint? ReadFlags(string path)
        {
            var attributes = new AttributeList { Count = 5, Common = 0x00040000 }; // ATTR_CMN_FLAGS
            var buffer = new byte[8];
            return getattrlist(path, ref attributes, buffer, (nuint)buffer.Length, 0) == 0
                && BitConverter.ToUInt32(buffer, 0) >= 8 ? BitConverter.ToUInt32(buffer, 4) : null;
        }
        [StructLayout(LayoutKind.Sequential)] private struct AttributeList
        { public ushort Count, Reserved; public uint Common, Volume, Directory, File, Fork; }
        [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)]
        private static extern int getattrlist([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ref AttributeList attributes,
            [Out] byte[] buffer, nuint size, nuint options);

        private const string Core = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private static readonly IntPtr Library = NativeLibrary.Load(Core);
        private static readonly IntPtr Foundation = NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
        private static readonly Dictionary<string, IntPtr> Keys = new();

        private static IntPtr Key(string name)
        {
            lock (Keys)
            {
                if (!Keys.TryGetValue(name, out var key))
                    Keys[name] = key = Marshal.ReadIntPtr(NativeLibrary.GetExport(Library, name));
                return key;
            }
        }

        private static IntPtr Property(string path, string key)
        {
            var bytes = Encoding.UTF8.GetBytes(path);
            var url = CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, bytes, bytes.Length, 1);
            if (url == IntPtr.Zero) return IntPtr.Zero;
            IntPtr value = IntPtr.Zero, error = IntPtr.Zero;
            try
            {
                if (CFURLCopyResourcePropertyForKey(url, Key(key), out value, out error) != 0) return value;
                if (value != IntPtr.Zero) CFRelease(value);
                return IntPtr.Zero;
            }
            finally { if (error != IntPtr.Zero) CFRelease(error); CFRelease(url); }
        }

        public static bool? ReadBoolean(string path, string key)
        {
            var value = Property(path, key);
            if (value == IntPtr.Zero) return null;
            try { return CFGetTypeID(value) == CFBooleanGetTypeID() ? CFBooleanGetValue(value) != 0 : null; }
            finally { CFRelease(value); }
        }

        private static string? Text(IntPtr text)
        {
            if (text == IntPtr.Zero) return null;
            var bytes = new byte[checked((int)CFStringGetMaximumSizeForEncoding(CFStringGetLength(text), 0x08000100) + 1)];
            if (CFStringGetCString(text, bytes, bytes.Length, 0x08000100) == 0) return null;
            var length = Array.IndexOf(bytes, (byte)0);
            return Encoding.UTF8.GetString(bytes, 0, length < 0 ? bytes.Length : length);
        }

        public static IReadOnlyList<(string Path, string Name)> Volumes()
        {
            _ = Foundation;
            var pool = objc_autoreleasePoolPush();
            try
            {
                var manager = Send(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
                // NSVolumeEnumerationSkipHiddenVolumes, as defined by the macOS SDK.
                var urls = SendVolumes(manager, sel_registerName("mountedVolumeURLsIncludingResourceValuesForKeys:options:"), IntPtr.Zero, 2);
                var result = new List<(string, string)>();
                if (urls == IntPtr.Zero) return result;
                for (nint i = 0; i < CFArrayGetCount(urls); i++)
                {
                    var pathValue = CFURLCopyFileSystemPath(CFArrayGetValueAtIndex(urls, i), 0);
                    string? path;
                    try { path = Text(pathValue); }
                    finally { if (pathValue != IntPtr.Zero) CFRelease(pathValue); }
                    if (path is null || (path != "/" && !path.StartsWith("/Volumes/", StringComparison.Ordinal))
                        || ReadBoolean(path, "kCFURLVolumeIsBrowsableKey") != true) continue;
                    var nameValue = Property(path, "kCFURLVolumeLocalizedNameKey");
                    string? name;
                    try { name = Text(nameValue); }
                    finally { if (nameValue != IntPtr.Zero) CFRelease(nameValue); }
                    result.Add((path, string.IsNullOrWhiteSpace(name) ? Path.GetFileName(path) : name));
                }
                return result;
            }
            finally { objc_autoreleasePoolPop(pool); }
        }

        [DllImport(Core)] private static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte[] path, nint length, byte isDirectory);
        [DllImport(Core)] private static extern byte CFURLCopyResourcePropertyForKey(IntPtr url, IntPtr key, out IntPtr value, out IntPtr error);
        [DllImport(Core)] private static extern IntPtr CFURLCopyFileSystemPath(IntPtr url, nint style);
        [DllImport(Core)] private static extern nuint CFGetTypeID(IntPtr value);
        [DllImport(Core)] private static extern nuint CFBooleanGetTypeID();
        [DllImport(Core)] private static extern byte CFBooleanGetValue(IntPtr value);
        [DllImport(Core)] private static extern nint CFStringGetLength(IntPtr text);
        [DllImport(Core)] private static extern nint CFStringGetMaximumSizeForEncoding(nint length, uint encoding);
        [DllImport(Core)] private static extern byte CFStringGetCString(IntPtr text, byte[] buffer, nint size, uint encoding);
        [DllImport(Core)] private static extern nint CFArrayGetCount(IntPtr array);
        [DllImport(Core)] private static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
        [DllImport(Core)] private static extern void CFRelease(IntPtr value);
        [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendVolumes(IntPtr receiver, IntPtr selector, IntPtr keys, nuint options);
    }
}
