using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task MacPlatformChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        if(!OperatingSystem.IsMacOS())throw new PlatformNotSupportedException("Mac platform checks require WKWebView.");
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[Program.Fixture("mac-platform")])!;
        await view.SetWideAsync(true);await view.WaitForLayoutAsync();
        var leaves=view.GetVisualDescendants().OfType<NativeWebView>().ToArray();
        Program.Check(leaves.Length==2,"Mac keeps independent primary and companion WKWebViews");
        foreach(var leaf in leaves)
        {
            var native=((IAppleWKWebViewPlatformHandle)leaf.TryGetPlatformHandle()!).WKWebView;
            Program.Check(MacZoomCheck.Flag(native,MacZoomCheck.Sel("allowsMagnification"))==0
                &&Math.Abs(MacZoomCheck.Scale(native,MacZoomCheck.Sel("magnification"))-1)<.001,
                "Mac reading leaf starts with native zoom disabled at unit scale: "+leaf.Name);
            // Simulate a reused native view with changed magnification. Disabling
            // gestures alone does not reset its independent native scale.
            MacZoomCheck.SetFlag(native,MacZoomCheck.Sel("setAllowsMagnification:"),1);
            MacZoomCheck.SetScale(native,MacZoomCheck.Sel("setMagnification:"),1.5);
            ReadingWebViewEnvironment.DisableNativeZoom(leaf);
            Program.Check(MacZoomCheck.Flag(native,MacZoomCheck.Sel("allowsMagnification"))==0
                &&Math.Abs(MacZoomCheck.Scale(native,MacZoomCheck.Sel("magnification"))-1)<.001,
                "Mac normalizes reused native zoom without WebView2 APIs: "+leaf.Name);
        }
        Program.Check(new TextAppearanceSettings().Size==18&&TextAppearanceSettings.MinimumFontSize==8
            &&ReadingPageChrome.FontSize==12,"Mac retains its own reading typography");
        Program.Check(await web().InvokeReadingScript("(()=>{const e=new KeyboardEvent('keydown',{key:'+',metaKey:true,cancelable:true,bubbles:true});document.dispatchEvent(e);return e.defaultPrevented})()")=="true",
            "Mac Command zoom shortcuts are blocked inside the native book");
        view.TurnAnimationEnabled=true;
        await view.TurnAsync(1);
        Program.Check(view.PageIndex>0&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("webview2-capture-input")==0,
            "Mac animated spreads use WK snapshots without Windows capture buffers");
        view.Clear();
        var categories=new[]{"epub-web-native-estimate","epub-peer-native-estimate","epub-counter-native-estimate","turn-snapshot","turn-frame-layout"};
        bool Released()=>categories.All(key=>ResourceBudget.Shared.Snapshot().GetValueOrDefault(key)==0);
        for(var i=0;i<1500&&!Released();i++)await Task.Delay(10);
        Console.WriteLine("MAC RELEASE "+System.Text.Json.JsonSerializer.Serialize(ResourceBudget.Shared.Snapshot()));
        Program.Check(Released(),"Mac clears native views and all turn frame leases");
    }
    private static class MacZoomCheck
    {
        private const string ObjC="/usr/lib/libobjc.A.dylib";
        [DllImport(ObjC,EntryPoint="sel_registerName")]public static extern IntPtr Sel(string name);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern byte Flag(IntPtr target,IntPtr selector);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern double Scale(IntPtr target,IntPtr selector);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern void SetFlag(IntPtr target,IntPtr selector,byte value);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern void SetScale(IntPtr target,IntPtr selector,double value);
    }
}
