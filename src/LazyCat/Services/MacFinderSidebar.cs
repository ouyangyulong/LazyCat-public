using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace LazyCat.Services;

public sealed record FinderSidebarItem(string Name, string? Path);
public sealed record FinderSidebarSnapshot(IReadOnlyList<FinderSidebarItem> Favorites,
    IReadOnlyList<FinderSidebarItem> Locations);

// A read-only compatibility adapter. Apple deprecated this API without a sidebar replacement;
// never parse protected .sfl files or mutate Finder settings. Failure uses LazyCat's local fallback.
public static class MacFinderSidebar
{
    public static FinderSidebarSnapshot? Read()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try { return Native.Read(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
            or TypeInitializationException or ExternalException) { return null; }
    }

    [SupportedOSPlatform("macos")]
    private static class Native
    {
        private const string Shared = "/System/Library/Frameworks/CoreServices.framework/Frameworks/SharedFileList.framework/SharedFileList";
        private const string Core = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private static readonly IntPtr Library = NativeLibrary.Load(Shared);

        public static FinderSidebarSnapshot? Read()
        {
            var pool = objc_autoreleasePoolPush();
            try
            {
                var favorites = ReadList("kLSSharedFileListFavoriteItems");
                var locations = ReadList("kLSSharedFileListFavoriteVolumes");
                return favorites is null || locations is null ? null : new(favorites, locations);
            }
            finally { objc_autoreleasePoolPop(pool); }
        }

        private static IReadOnlyList<FinderSidebarItem>? ReadList(string symbol)
        {
            var key = Marshal.ReadIntPtr(NativeLibrary.GetExport(Library, symbol));
            var list = LSSharedFileListCreate(IntPtr.Zero, key, IntPtr.Zero);
            if (list == IntPtr.Zero) return null;
            IntPtr snapshot = IntPtr.Zero;
            try
            {
                snapshot = LSSharedFileListCopySnapshot(list, IntPtr.Zero);
                if (snapshot == IntPtr.Zero) return null;
                var result = new List<FinderSidebarItem>();
                for (nint i = 0; i < CFArrayGetCount(snapshot); i++)
                {
                    var item = CFArrayGetValueAtIndex(snapshot, i);
                    var nameValue = LSSharedFileListItemCopyDisplayName(item);
                    string? name;
                    try { name = Text(nameValue); }
                    finally { if (nameValue != IntPtr.Zero) CFRelease(nameValue); }
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    // Never mount disconnected disks or display authorization dialogs during startup.
                    var url = LSSharedFileListItemCopyResolvedURL(item, 3, out var error);
                    string? path = null;
                    try
                    {
                        var scheme = url != IntPtr.Zero ? CFURLCopyScheme(url) : IntPtr.Zero;
                        bool isFile;
                        try { isFile = Text(scheme) == "file"; }
                        finally { if (scheme != IntPtr.Zero) CFRelease(scheme); }
                        if (isFile)
                        {
                            var pathValue = CFURLCopyFileSystemPath(url, 0);
                            try { path = Text(pathValue); }
                            finally { if (pathValue != IntPtr.Zero) CFRelease(pathValue); }
                        }
                    }
                    finally
                    {
                        if (url != IntPtr.Zero)
                        {
                            CFURLStopAccessingSecurityScopedResource(url);
                            CFRelease(url);
                        }
                        if (error != IntPtr.Zero) CFRelease(error);
                    }
                    result.Add(new(name, path));
                }
                return result;
            }
            finally
            {
                if (snapshot != IntPtr.Zero) CFRelease(snapshot);
                CFRelease(list);
            }
        }

        private static string? Text(IntPtr value)
        {
            if (value == IntPtr.Zero) return null;
            var bytes = new byte[checked((int)CFStringGetMaximumSizeForEncoding(CFStringGetLength(value), 0x08000100) + 1)];
            if (CFStringGetCString(value, bytes, bytes.Length, 0x08000100) == 0) return null;
            var length = Array.IndexOf(bytes, (byte)0);
            return Encoding.UTF8.GetString(bytes, 0, length < 0 ? bytes.Length : length);
        }

        [DllImport(Shared)] private static extern IntPtr LSSharedFileListCreate(IntPtr allocator, IntPtr type, IntPtr options);
        [DllImport(Shared)] private static extern IntPtr LSSharedFileListCopySnapshot(IntPtr list, IntPtr seed);
        [DllImport(Shared)] private static extern IntPtr LSSharedFileListItemCopyDisplayName(IntPtr item);
        [DllImport(Shared)] private static extern IntPtr LSSharedFileListItemCopyResolvedURL(IntPtr item, uint flags, out IntPtr error);
        [DllImport(Core)] private static extern IntPtr CFURLCopyScheme(IntPtr url);
        [DllImport(Core)] private static extern IntPtr CFURLCopyFileSystemPath(IntPtr url, nint style);
        [DllImport(Core)] private static extern void CFURLStopAccessingSecurityScopedResource(IntPtr url);
        [DllImport(Core)] private static extern nint CFArrayGetCount(IntPtr array);
        [DllImport(Core)] private static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
        [DllImport(Core)] private static extern nint CFStringGetLength(IntPtr text);
        [DllImport(Core)] private static extern nint CFStringGetMaximumSizeForEncoding(nint length, uint encoding);
        [DllImport(Core)] private static extern byte CFStringGetCString(IntPtr text, byte[] buffer, nint size, uint encoding);
        [DllImport(Core)] private static extern void CFRelease(IntPtr value);
        [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);
    }
}
