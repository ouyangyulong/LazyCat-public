using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace LazyCat.Services;

// The only added interaction: an AppKit alert when an extracted item actually collides.
public static class MacExtractionConflictDialog
{
    public static async Task<ExtractionConflict?> ResolveAsync(ExtractionCollision collision, CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        return await Dispatcher.UIThread.InvokeAsync(() => Show(collision, token));
    }

    private static ExtractionConflict? Show(ExtractionCollision collision, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var framework = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        var pool = objc_autoreleasePoolPush();
        nint alert = 0;
        try
        {
            alert = Send(Send(objc_getClass("NSAlert"), Selector("alloc")), Selector("init"));
            SendArg(alert, Selector("setMessageText:"), Text("目标名称已存在"));
            SendArg(alert, Selector("setInformativeText:"), Text($"{collision.SourceName}\n\n目标：{collision.Destination}\n\n请选择如何处理。"));
            SendArg(alert, Selector("addButtonWithTitle:"), Text("保留两份"));
            var replace = SendArg(alert, Selector("addButtonWithTitle:"), Text("替换"));
            SendBool(replace, Selector("setEnabled:"), collision.CanReplace);
            SendArg(alert, Selector("addButtonWithTitle:"), Text("跳过"));
            var cancel = SendArg(alert, Selector("addButtonWithTitle:"), Text("取消"));
            SendArg(cancel, Selector("setKeyEquivalent:"), Text("\u001b"));
            var application = Send(objc_getClass("NSApplication"), Selector("sharedApplication"));
            using var cancellation = MacModalRunLoopTimer.Start(() =>
            {
                if (token.IsCancellationRequested) SendArg(application, Selector("stopModalWithCode:"), 1003);
            });
            var result = Send(alert, Selector("runModal"));
            token.ThrowIfCancellationRequested();
            return result switch { 1000 => ExtractionConflict.KeepBoth, 1001 when collision.CanReplace => ExtractionConflict.Replace,
                1002 => ExtractionConflict.Skip, _ => null };
        }
        finally
        {
            if (alert != 0)
            {
                var window = Send(alert, Selector("window"));
                if (window != 0) SendArg(window, Selector("orderOut:"), 0);
                Send(alert, Selector("release"));
            }
            objc_autoreleasePoolPop(pool); NativeLibrary.Free(framework);
        }
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static nint Selector(string name) => sel_registerName(name);
    private static nint Text(string text) => SendString(objc_getClass("NSString"), Selector("stringWithUTF8String:"), text);
    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC)] private static extern nint objc_autoreleasePoolPush();
    [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(nint pool);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint receiver, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendArg(nint receiver, nint selector, nint arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendString(nint receiver, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendBool(nint receiver, nint selector, [MarshalAs(UnmanagedType.I1)] bool value);
}
