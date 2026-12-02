using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;

internal static class NativeScrollInput
{
    private const string Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    // Send an NSEvent to the native responder in this test window only.
    public static void ScrollMac(NativeWebView web, int delta, bool precise)
    {
        var handle = (IAppleWKWebViewPlatformHandle)web.TryGetPlatformHandle()!;
        var position = Convert(handle.WKWebView, Sel("convertPoint:toView:"),
            new Point(web.Bounds.Width / 2, web.Bounds.Height / 2), IntPtr.Zero);
        var cgEvent = CGEventCreateScrollWheelEvent(IntPtr.Zero, precise ? 0u : 1u, 1, delta);
        if (cgEvent == IntPtr.Zero) throw new InvalidOperationException("Cannot create native scroll event");
        try
        {
            var screenHeight = CGDisplayBounds(CGMainDisplayID()).Height;
            CGEventSetLocation(cgEvent, new Point(position.X, screenHeight - position.Y));
            var nsEvent = Arg(Class("NSEvent"), Sel("eventWithCGEvent:"), cgEvent);
            if (nsEvent == IntPtr.Zero) throw new InvalidOperationException("Cannot convert the native scroll event");
            Arg(handle.WKWebView, Sel("scrollWheel:"), nsEvent);
        }
        finally { CFRelease(cgEvent); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Point(double X, double Y);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DisplayRect(double X, double Y, double Width, double Height);
    [DllImport(Graphics)] private static extern uint CGMainDisplayID();
    [DllImport(Graphics)] private static extern DisplayRect CGDisplayBounds(uint display);
    [DllImport(Graphics)] private static extern IntPtr CGEventCreateScrollWheelEvent(IntPtr source, uint units, uint wheelCount, int wheel);
    [DllImport(Graphics)] private static extern void CGEventSetLocation(IntPtr input, Point point);
    [DllImport(Foundation)] private static extern void CFRelease(IntPtr value);
    [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern IntPtr Class(string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern IntPtr Sel(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Arg(IntPtr target, IntPtr selector, IntPtr value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern Point Convert(IntPtr target, IntPtr selector, Point point, IntPtr toView);
}
