using System.Runtime.InteropServices;
using Avalonia.Controls;
using LazyCat.Core;

namespace LazyCat.Services;

public interface IAccessErrorPresenter
{
    Task ShowAsync(Window owner, ContentLocation location, Exception error);
    Task ShowArchiveAsync(Window owner, ContentLocation location, Exception error) => ShowAsync(owner, location, error);
}

public sealed class PlatformAccessErrorPresenter : IAccessErrorPresenter
{
    public Task ShowAsync(Window owner, ContentLocation location, Exception error)
    {
        return Show(owner, "无法访问", Describe(location, error));
    }
    public Task ShowArchiveAsync(Window owner, ContentLocation location, Exception error) =>
        Show(owner, "压缩包错误", $"{Path.GetFileName(location.FilePath)}\n\n{(error is InvalidDataException ? "当前压缩包已损坏" : ContentDisplayIssues.Reason(location, error))}");
    internal static Task Show(Window? owner, string title, string message)
    {
        if (OperatingSystem.IsWindows())
            MessageBoxW(owner?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero, message, title, 0x10);
        else if (OperatingSystem.IsMacOS()) MacAlert.Show(title, message);
        else throw new PlatformNotSupportedException("此平台尚未提供原生访问错误提示。");
        return Task.CompletedTask;
    }

    public static string Describe(ContentLocation location, Exception error)
    {
        return $"{location.DisplayPath}\n\n{ContentDisplayIssues.AccessReason(error)}";
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

    private static class MacAlert
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        public static void Show(string title, string message)
        {
            var appKit = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
            var pool = objc_autoreleasePoolPush();
            IntPtr alert = IntPtr.Zero;
            try
            {
                alert = Send(Send(objc_getClass("NSAlert"), sel_registerName("alloc")), sel_registerName("init"));
                SendArg(alert, sel_registerName("setMessageText:"), String(title));
                SendArg(alert, sel_registerName("setInformativeText:"), String(message));
                SendArg(alert, sel_registerName("addButtonWithTitle:"), String("确定"));
                Send(alert, sel_registerName("runModal"));
            }
            finally
            {
                if (alert != IntPtr.Zero) Send(alert, sel_registerName("release"));
                objc_autoreleasePoolPop(pool);
                NativeLibrary.Free(appKit);
            }
        }
        private static IntPtr String(string text) => SendString(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), text);
        [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendArg(IntPtr receiver, IntPtr selector, IntPtr arg);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendString(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string arg);
    }
}
