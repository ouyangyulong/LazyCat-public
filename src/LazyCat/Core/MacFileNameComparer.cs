using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LazyCat.Core;

// Foundation's localized standard comparison is the filename order used by Finder.
// NSString is immutable and safe to use from the directory/cover worker threads.
[SupportedOSPlatform("macos")]
internal static class MacFileNameComparer
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static readonly IntPtr Foundation = NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
    private static readonly IntPtr StringClass = objc_getClass("NSString");
    private static readonly IntPtr MakeString = sel_registerName("stringWithUTF8String:");
    private static readonly IntPtr CompareSelector = sel_registerName("localizedStandardCompare:");

    public static int Compare(string left, string right)
    {
        _ = Foundation;
        var pool = objc_autoreleasePoolPush();
        try
        {
            var first = SendString(StringClass, MakeString, left);
            var second = SendString(StringClass, MakeString, right);
            if (first == IntPtr.Zero || second == IntPtr.Zero)
                return StringComparer.OrdinalIgnoreCase.Compare(FileOrdering.SortKey(left), FileOrdering.SortKey(right));
            return Math.Sign((long)SendComparison(first, CompareSelector, second));
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendString(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint SendComparison(IntPtr receiver, IntPtr selector, IntPtr other);
}
