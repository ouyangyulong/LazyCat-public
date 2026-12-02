using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LazyCat.Core;

namespace LazyCat.Services;

public interface IPlatformFileLauncher
{
    void Open(ContentLocation location);
    Task RevealAsync(ContentLocation location);
}

public sealed class PlatformFileLauncher : IPlatformFileLauncher
{
    public void Open(ContentLocation location)
    {
        Validate(location);
        if (OperatingSystem.IsMacOS()) MacWorkspace.Execute(location.FilePath, reveal: false);
        else using (Process.Start(new ProcessStartInfo(location.FilePath) { UseShellExecute = true })) { }
    }

    public Task RevealAsync(ContentLocation location) => Task.Run(() =>
    {
        Validate(location);
        if (OperatingSystem.IsWindows()) WindowsReveal.Execute(location.FilePath);
        else if (OperatingSystem.IsMacOS()) MacWorkspace.Execute(location.FilePath, reveal: true);
        else throw new PlatformNotSupportedException("此平台尚未实现系统文件定位。");
    });

    private static void Validate(ContentLocation location)
    {
        if (!location.IsLocal) throw new NotSupportedException("包内文件需先提供临时文件打开方案。");
        // GetAttributes preserves permission/path errors instead of treating every
        // failed File.Exists probe as a missing file. No association is registered.
        _ = File.GetAttributes(location.FilePath);
    }

    [SupportedOSPlatform("windows")]
    private static class WindowsReveal
    {
        public static void Execute(string path)
        {
            var initialized = CoInitializeEx(IntPtr.Zero, 2);
            if (initialized < 0 && initialized != unchecked((int)0x80010106))
                throw new IOException("无法初始化系统文件定位。", Marshal.GetExceptionForHR(initialized));
            IntPtr item = IntPtr.Zero;
            try
            {
                var result = SHParseDisplayName(path, IntPtr.Zero, out item, 0, out _);
                if (result >= 0 && item != IntPtr.Zero) result = SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0);
                if (result < 0 || item == IntPtr.Zero)
                    throw new IOException("系统无法定位所选项目。", Marshal.GetExceptionForHR(result));
            }
            finally
            {
                if (item != IntPtr.Zero) Marshal.FreeCoTaskMem(item);
                if (initialized >= 0) CoUninitialize();
            }
        }

        [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint flags);
        [DllImport("ole32.dll")] private static extern void CoUninitialize();
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SHParseDisplayName(string path, IntPtr context, out IntPtr item, uint requestedAttributes, out uint attributes);
        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern int SHOpenFolderAndSelectItems(IntPtr item, uint count, IntPtr children, uint flags);
    }

    [SupportedOSPlatform("macos")]
    private static class MacWorkspace
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private static readonly IntPtr AppKit = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        public static void Execute(string path, bool reveal)
        {
            _ = AppKit;
            var pool = objc_autoreleasePoolPush();
            try
            {
                var text = SendString(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), path);
                var url = SendArg(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), text);
                var workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
                if (text == IntPtr.Zero || url == IntPtr.Zero || workspace == IntPtr.Zero)
                    throw new IOException("无法创建系统文件位置。");
                if (reveal)
                {
                    var urls = SendArg(objc_getClass("NSArray"), sel_registerName("arrayWithObject:"), url);
                    SendVoidArg(workspace, sel_registerName("activateFileViewerSelectingURLs:"), urls);
                }
                else if (SendBoolArg(workspace, sel_registerName("openURL:"), url) == 0)
                    throw new IOException("系统默认应用无法打开所选文件。");
            }
            finally { objc_autoreleasePoolPop(pool); }
        }

        [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendArg(IntPtr receiver, IntPtr selector, IntPtr arg);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendVoidArg(IntPtr receiver, IntPtr selector, IntPtr arg);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte SendBoolArg(IntPtr receiver, IntPtr selector, IntPtr arg);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr SendString(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string arg);
    }
}
