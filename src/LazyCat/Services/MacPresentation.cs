using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Platform;

namespace LazyCat.Services;

internal static class MacPresentation
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    public static void ConfigureApplication(Application application)
    {
        if (!OperatingSystem.IsMacOS() || application.Resources.ContainsKey("LazyCatMacPresentation")) return;
        application.Resources.MergedDictionaries.Add(new ResourceInclude(new Uri("avares://LazyCat/"))
            { Source = new Uri("avares://LazyCat/Styles/MacPalette.axaml") });
        application.Styles.Add(new StyleInclude(new Uri("avares://LazyCat/"))
            { Source = new Uri("avares://LazyCat/Styles/MacWindow.axaml") });
        application.Resources["LazyCatMacPresentation"] = true;
    }

    public static unsafe void SetApplicationIcon()
    {
        // Installed bundles already supply the system icon used by Finder and the Dock.
        if (Environment.ProcessPath is { } executable
            && File.Exists(Path.Combine(Path.GetDirectoryName(executable)!, "..", "Resources", "LazyCat.icns")))
            return;

        using var source = AssetLoader.Open(new Uri("avares://LazyCat/Assets/LazyCatIcon.png"));
        using var bytes = new MemoryStream();
        source.CopyTo(bytes);

        nint data;
        fixed (byte* buffer = bytes.GetBuffer())
            data = SendBytes(objc_getClass("NSData"), Selector("dataWithBytes:length:"), buffer, (nuint)bytes.Length);

        var image = SendArg(Send(objc_getClass("NSImage"), Selector("alloc")), Selector("initWithData:"), data);
        if (image == 0) return;

        // Keep the source pixels for Retina while bounding AppKit's rendered icon size.
        SetSize(image, Selector("setSize:"), new ImageSize(512, 512));
        var application = Send(objc_getClass("NSApplication"), Selector("sharedApplication"));
        SendVoidArg(application, Selector("setApplicationIconImage:"), image);
        SendVoid(image, Selector("release"));
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ImageSize(double Width, double Height);

    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern nint Selector(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint receiver, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendArg(nint receiver, nint selector, nint argument);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern unsafe nint SendBytes(nint receiver, nint selector, byte* bytes, nuint length);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SetSize(nint receiver, nint selector, ImageSize size);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendVoidArg(nint receiver, nint selector, nint argument);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendVoid(nint receiver, nint selector);
}
