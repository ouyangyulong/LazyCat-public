using LazyCat.Services;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

public partial class DesktopChecks
{
    private static async Task NativeFocusChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var open = typeof(MainWindow).GetMethod("OpenFilePath",flags)!;
        var path = Program.Fixture("native-focus");
        await (Task)open.Invoke(window,[path])!;
        await view.SetWideAsync(false);await view.JumpPageAsync(0);
        for(var i=0;i<500&&(view.Interaction.Formatting||view.TotalPages is null||view.IsCountingBookPages);i++)await Task.Delay(20);
        window.Activate();await Task.Delay(50);
        if(OperatingSystem.IsMacOS()&&web().TryGetPlatformHandle() is IAppleWKWebViewPlatformHandle handle)
        {
            var nativeWindow=FocusNative.Send(handle.WKWebView,FocusNative.Sel("window"));
            FocusNative.Arg(nativeWindow,FocusNative.Sel("makeFirstResponder:"),handle.WKWebView);
            for(var i=0;i<100&&await web().InvokeReadingScript("document.hasFocus()")!="true";i++)await Task.Delay(20);
            Program.Check(await web().InvokeReadingScript("document.hasFocus()")=="true","Native focus fixture starts with an active focused document");
        }
        await web().InvokeReadingScript("window.__focusEvents=[];addEventListener('blur',()=>window.__focusEvents.push('blur'));document.body.dispatchEvent(new PointerEvent('pointerdown',{bubbles:true,cancelable:true,pointerType:'mouse',pointerId:13,button:0,clientX:innerWidth/2,clientY:innerHeight/2}));true");
        await Task.Delay(100);
        Console.WriteLine("FOCUS "+await web().InvokeReadingScript("JSON.stringify({focus:document.hasFocus(),events:window.__focusEvents})"));
        if(OperatingSystem.IsMacOS())Program.Check(await web().InvokeReadingScript("document.hasFocus()&&window.__focusEvents.length===0")=="true","Native press preserves focus without emitting blur");
        await web().InvokeReadingScript("document.body.dispatchEvent(new PointerEvent('pointerup',{bubbles:true,cancelable:true,pointerType:'mouse',pointerId:13,button:0,clientX:innerWidth/2,clientY:innerHeight/2}));true");
        for(var i=0;i<250&&(view.PageIndex==0||view.IsTurning);i++)await Task.Delay(20);
        Program.Check(view.PageIndex==1,"A click on the focused native document is not canceled by a host focus change");
        await web().InvokeReadingScript("document.body.dispatchEvent(new KeyboardEvent('keydown',{bubbles:true,cancelable:true,key:'PageDown'}));true");
        for(var i=0;i<250&&(view.PageIndex==1||view.IsTurning);i++)await Task.Delay(20);
        Program.Check(view.PageIndex==2,"Native keyboard navigation still works after preserving native focus");
        if(OperatingSystem.IsMacOS()&&web().TryGetPlatformHandle() is IAppleWKWebViewPlatformHandle rightHandle)
            FocusNative.Arg(FocusNative.Send(rightHandle.WKWebView,FocusNative.Sel("window")),FocusNative.Sel("makeFirstResponder:"),rightHandle.WKWebView);
        await web().InvokeReadingScript("for(const type of ['pointerdown','pointerup'])document.body.dispatchEvent(new PointerEvent(type,{bubbles:true,cancelable:true,pointerType:'mouse',pointerId:14,button:2,clientX:innerWidth/2,clientY:innerHeight/2}));true");
        for(var i=0;i<250&&(view.PageIndex==2||view.IsTurning);i++)await Task.Delay(20);
        Program.Check(view.PageIndex==1,"A short right click on the focused native page goes back exactly once");

        var grid = window.FindControl<FileGrid>("FileList")!;
        var entries = typeof(MainWindow).GetField("currentEntries", flags)!;
        async Task ClosePreview(string key, string source)
        {
            var sibling = Path.Combine(Path.GetDirectoryName(source)!, "sibling.txt");
            await File.WriteAllTextAsync(sibling, "sibling");
            await web().InvokeReadingScript($"document.body.dispatchEvent(new KeyboardEvent('keydown',{{bubbles:true,cancelable:true,key:'{key}'}}));true");
            bool Returned() => grid.IsVisible && grid.SelectedEntry?.Location.Matches(ContentLocation.Local(source)) == true
                && ((IEnumerable<FileEntry>)entries.GetValue(window)!).Any(entry => entry.Location.Matches(ContentLocation.Local(sibling)));
            for (var i=0; i<300 && !Returned(); i++) await Task.Delay(20);
            Program.Check(Returned(), $"Native EPUB {key} returns to the file's list and exposes its siblings");
        }
        await ClosePreview("Backspace", path);
        var other = Path.Combine(Directory.CreateDirectory(Path.Combine(Program.Root, "escape-parent")).FullName, "escape.epub");
        File.Copy(path, other, true);
        await (Task)open.Invoke(window,[other])!;
        await ClosePreview("Escape", other);
    }
    private static class FocusNative
    {
        [DllImport("/usr/lib/libobjc.A.dylib",EntryPoint="sel_registerName")]public static extern IntPtr Sel(string name);
        [DllImport("/usr/lib/libobjc.A.dylib",EntryPoint="objc_msgSend")]public static extern IntPtr Send(IntPtr target,IntPtr selector);
        [DllImport("/usr/lib/libobjc.A.dylib",EntryPoint="objc_msgSend")]public static extern IntPtr Arg(IntPtr target,IntPtr selector,IntPtr arg);
    }
}
