using System.Runtime.InteropServices;

namespace LazyCat.Services;

// AppKit's modal loop can suspend the managed dispatcher. Poll cancellation in that loop itself.
internal sealed class MacModalRunLoopTimer : IDisposable
{
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Tick(nint timer, nint info);
    private readonly Tick tick;
    private readonly nint timer;
    private readonly nint mode;
    private MacModalRunLoopTimer(Action action)
    {
        tick = (_, _) => { try { action(); } catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); } };
        mode = CFStringCreateWithCString(0, "NSModalPanelRunLoopMode", 0x08000100);
        var context = new Context();
        timer = CFRunLoopTimerCreate(0, CFAbsoluteTimeGetCurrent() + 0.05, 0.05, 0, 0, tick, ref context);
        if (mode == 0 || timer == 0)
        {
            if (timer != 0) CFRelease(timer);
            if (mode != 0) CFRelease(mode);
            throw new OutOfMemoryException();
        }
        CFRunLoopAddTimer(CFRunLoopGetMain(), timer, mode);
    }
    internal static IDisposable Start(Action action) => new MacModalRunLoopTimer(action);
    public void Dispose() { CFRunLoopTimerInvalidate(timer); CFRelease(timer); CFRelease(mode); GC.KeepAlive(tick); }
    [StructLayout(LayoutKind.Sequential)] private struct Context { public nint Version, Info, Retain, Release, Description; }
    [DllImport(CoreFoundation)] private static extern double CFAbsoluteTimeGetCurrent();
    [DllImport(CoreFoundation)] private static extern nint CFRunLoopGetMain();
    [DllImport(CoreFoundation)] private static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);
    [DllImport(CoreFoundation)] private static extern nint CFRunLoopTimerCreate(nint allocator, double fireDate, double interval, nuint flags, nint order, Tick callback, ref Context context);
    [DllImport(CoreFoundation)] private static extern void CFRunLoopAddTimer(nint loop, nint timer, nint mode);
    [DllImport(CoreFoundation)] private static extern void CFRunLoopTimerInvalidate(nint timer);
    [DllImport(CoreFoundation)] private static extern void CFRelease(nint value);
}
