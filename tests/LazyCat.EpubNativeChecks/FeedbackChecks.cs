using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task FeedbackChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        object? Call(string name,params object?[] args)=>typeof(MainWindow).GetMethod(name,flags)!.Invoke(window,args);
        async Task Wait(Func<bool> done){for(var i=0;i<2000;i++){if(done())return;await Task.Delay(20);}throw new Exception("Feedback check timeout: "+view.BookPageCountError);}
        var file=Program.Fixture("feedback");
        using(var zip=ZipFile.Open(file,ZipArchiveMode.Update))
        {
            var opf=zip.GetEntry("EPUB/book.opf")!;string text;using(var reader=new StreamReader(opf.Open()))text=reader.ReadToEnd();opf.Delete();
            text=text.Replace("</manifest>","<item id='duplicate-css' href='book.css' media-type='text/css'/><item id='cover' href='cover.png' media-type='image/png' properties='cover-image'/></manifest>");
            using(var writer=new StreamWriter(zip.CreateEntry("EPUB/book.opf").Open()))writer.Write(text);
            using var pixels=new SkiaSharp.SKBitmap(200,300);pixels.Erase(SkiaSharp.SKColors.CornflowerBlue);
            using var png=pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png,100);using var output=zip.CreateEntry("EPUB/cover.png").Open();png.SaveTo(output);
        }
        var sanitized=Encoding.UTF8.GetString(EpubResourceServer.Sanitize(Encoding.UTF8.GetBytes("<html><body><p>A & B &amp; C</p><![CDATA[D & E]]></body></html>")));
        Program.Check(sanitized.Contains("A &amp; B &amp; C")&&sanitized.Contains("<![CDATA[D & E]]>"),"Bare ampersands are repaired for display while valid entities and CDATA remain intact");
        Program.Check(sanitized.Contains("lazycat-reader-cloak")&&!sanitized.Contains("data-lazycat-visible="),"Every served chapter starts cloaked before browser pagination runs");
        var svg=Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><rect width='100' height='100'/></svg>");
        Program.Check(!Encoding.UTF8.GetString(EpubResourceServer.Sanitize(svg)).Contains("lazycat-reader-cloak"),"Embedded SVG image resources remain visible without a reader bridge");
        Program.Check(Encoding.UTF8.GetString(EpubResourceServer.Sanitize(svg,cloakSvg:true)).Contains("lazycat-reader-cloak"),"Top-level SVG reading chapters retain the initialization cloak");
        Program.Check(!FileAvailability.Classify(0x80020,0,0).Managed&&!FileAvailability.Classify(0x100020,0,0).Managed,"Pin and unpin attributes on ordinary files do not invent cloud badges");
        Program.Check(FileAvailability.Classify(0x80020,0x9000001a,1).Managed,"Real cloud placeholders retain their badges");
        var target=Program.SamplePath??file;
        using(var image=await new ThumbnailService(new ContentSources()).ReadAsync(new(ContentLocation.Local(target),Path.GetFileName(target),false,null),default,192))
            Program.Check(image is not null&&Math.Max(image.PixelSize.Width,image.PixelSize.Height)<=192,"EPUB thumbnail pipeline extracts the declared cover within the thumbnail size budget");
        var cloaked=false;
        void Observe()
        {
            if(!OperatingSystem.IsWindows())return;
            foreach(var counter in ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Windows.Where(w=>w.Name=="EpubCounterWindow"))
            {
                var handle=counter.TryGetPlatformHandle()?.Handle??IntPtr.Zero;
                if(handle!=IntPtr.Zero&&DwmGetWindowAttribute(handle,14,out var value,4)==0&&(value&1)!=0)cloaked=true;
            }
        }
        view.ViewChanged+=Observe;
        await (Task)Call("OpenFilePath",target)!;
        await Wait(()=>view.TotalPages is >0&&!view.IsCountingBookPages&&view.Interaction.CanNavigate);
        view.ViewChanged-=Observe;
        Program.Check(view.Document?.Path==target&&view.TotalPages>0,"Repeated manifest resource references open and count successfully in the native reader");
        if(OperatingSystem.IsWindows())Program.Check(cloaked,"Windows counting window is natively DWM-cloaked while it measures chapters");
        Program.Check(await web().InvokeReadingScript("getComputedStyle(document.documentElement).opacity")=="1","Visible reader is revealed only after its chapter is initialized");
        Program.Check(!window.FindControl<TextBox>("ZoomPercentInput")!.IsEnabled&&!window.FindControl<Button>("ZoomPresetButton")!.IsEnabled&&!window.FindControl<MenuItem>("FitMenu")!.IsEnabled,"EPUB disables zoom input, presets and fit menu");
        var before=await web().InvokeReadingScript("innerWidth");Call("SetCustomZoom",200d);
        Program.Check(await web().InvokeReadingScript("innerWidth")==before,"Direct zoom commands cannot change EPUB geometry");
        Program.Check(await web().InvokeReadingScript("(()=>{const k=new KeyboardEvent('keydown',{key:'+',ctrlKey:true,cancelable:true,bubbles:true});document.dispatchEvent(k);const w=new WheelEvent('wheel',{ctrlKey:true,cancelable:true,bubbles:true});document.dispatchEvent(w);return k.defaultPrevented&&w.defaultPrevented})()")=="true","Native EPUB cancels browser zoom keyboard and wheel gestures");
        var button=window.FindControl<Button>("SidebarSettingsButton")!;var moving=view.TurnAsync(1);
        Program.Check(button.IsEnabled&&!button.IsHitTestVisible&&button.Opacity==1,"Turning keeps locked reading buttons at normal opacity while rejecting their actions");
        await moving;
        Program.Check(button.IsEnabled&&button.IsHitTestVisible,"Idle reading restores commands without retaining the temporary visual lock");
        if(Environment.GetCommandLineArgs().Contains("--hold"))
        {
            await view.NavigateAsync(Math.Min(5,view.Document!.Spine.Count-1));
            await view.SetWideAsync(true);
            Console.WriteLine("READY for desktop inspection");
            await Task.Delay(60000);
        }
        await Wait(()=>view.Interaction.CanNavigate);Call("ShowFolderView");
        var textPath=Path.Combine(Program.Root,"zoom-disabled.txt");await File.WriteAllTextAsync(textPath,new string('汉',10000));
        await (Task)Call("OpenFilePath",textPath)!;
        var txt=window.FindControl<TextReaderView>("TextView")!;await Wait(()=>!txt.Surface.IsLoading&&txt.Interaction.CanNavigate);
        Call("SetCustomZoom",200d);Call("ZoomPresetsClick",null,new Avalonia.Interactivity.RoutedEventArgs());
        Program.Check(txt.Zoom==1&&!window.FindControl<TextBox>("ZoomPercentInput")!.IsEnabled&&!window.FindControl<Button>("ZoomPresetButton")!.IsEnabled,"TXT ignores zoom commands and keeps zoom controls disabled after loading");
        Call("ShowFolderView");
        Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-cover-input")==0,"EPUB cover input reservations release after preview generation");
    }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
}
