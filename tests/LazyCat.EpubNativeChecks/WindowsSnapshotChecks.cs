using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task WindowsSnapshotChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        var file=Program.SamplePath??Program.Fixture("windows-snapshot");
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,[file])!;
        await view.SetWideAsync(false);await view.JumpPageAsync(0);
        var output=Path.Combine(Directory.GetCurrentDirectory(),"work/windows-web-snapshot");Directory.CreateDirectory(output);
        async Task Capture(string name)
        {
            using var frame=await WindowsWebPageSnapshot.CaptureAsync(web(),default);
            frame.Value.Image.Save(Path.Combine(output,name+".png"));
            using var data=new MemoryStream();frame.Value.Image.Save(data);
            using var pixels=SkiaSharp.SKBitmap.Decode(data.ToArray());
            Program.Check(pixels.Width>100&&Math.Max(pixels.Width,pixels.Height)<=2048&&pixels.Pixels.Distinct().Count()>8,"Windows "+name+" native capture contains bounded rendered content");
        }
        await Capture("visible");
        var bounds=web().Bounds;
        WindowsWebPageSnapshot.SetContentHidden(web(),true);
        Program.Check(web().IsVisible&&web().Bounds==bounds&&WindowsWebPageSnapshot.IsContentHidden(web()),"Hiding the native HWND keeps the live DOM and Avalonia geometry mounted");
        await web().InvokeReadingScript("window.__lazycatPages.show(1);true");
        await Capture("hidden-target");WindowsWebPageSnapshot.SetContentHidden(web(),false);
        var overlay=(PageTurnOverlay)typeof(EpubReaderView).GetField("pageTurn",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(view)!;
        var underlay=(Image)typeof(EpubReaderView).GetField("pageUnderlay",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(view)!;
        var hwnd=web().TryGetPlatformHandle()!.Handle;
        await view.JumpPageAsync(0);
        var source=(view.ChapterIndex,view.PageIndex);
        var moving=view.TurnFromPointerAsync(1);var animated=false;
        var warmedBehindSnapshot=false;
        while(!moving.IsCompleted)
        {
            animated|=overlay.IsVisible&&overlay.IncomingLeft is not null;
            warmedBehindSnapshot|=underlay.IsVisible&&underlay.Source is not null&&IsWindowVisible(hwnd)&&GetWindowRgnBox(hwnd,out _)==1;
            await Task.Delay(2);
        }
        await moving;
        Program.Check(animated&&(view.ChapterIndex,view.PageIndex)!=source&&!overlay.IsVisible&&!view.IsNativeContentHidden,
            "Windows uses actual source and target frames in the shared page-turn animation");
        Program.Check(warmedBehindSnapshot&&await web().InvokeReadingScript("window.__lazycatRevealReady")=="true",
            "The HWND is shown with an empty region over the snapshot and WebView2 runs its paint callbacks");
        Program.Check(GetWindowRgnBox(hwnd,out _)!=1&&!underlay.IsVisible,
            "The native clip and target snapshot are both cleared after the handoff");
        view.Clear();await Task.Delay(50);
        Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("webview2-capture-input")==0,"Closing releases native capture buffers and all animation snapshots");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SnapshotWindowRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern int GetWindowRgnBox(IntPtr window, out SnapshotWindowRect bounds);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr window);
}
