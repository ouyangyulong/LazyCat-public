using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task ComicDoubleChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        async Task Wait(Func<bool> done){for(var i=0;i<1000;i++){if(done())return;await Task.Delay(10);}throw new Exception("Comic double timeout");}
        async Task Open(string path)=>await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[path])!;
        string Fixture(bool finalSingle)
        {
            var fixture=Path.Combine(Program.Root,finalSingle?"comic-final-single.epub":"comic-double.epub");
            using var zip=ZipFile.Open(fixture,ZipArchiveMode.Create);
            void Add(string path,string text){using var writer=new StreamWriter(zip.CreateEntry(path).Open());writer.Write(text);}
            Add("META-INF/container.xml","<container><rootfiles><rootfile full-path='book.opf'/></rootfiles></container>");
            Add("book.opf","<package><metadata><title>Comic</title><meta property='rendition:layout'>pre-paginated</meta></metadata><manifest>"+string.Concat(Enumerable.Range(0,5).Select(i=>$"<item id='p{i}' href='p{i}.xhtml' media-type='application/xhtml+xml'/>"))+"</manifest><spine>"+string.Concat(Enumerable.Range(0,5).Select(i=>$"<itemref idref='p{i}'{(finalSingle&&i==4?" properties='rendition:spread-none'":"")}/>"))+"</spine></package>");
            for(var i=0;i<5;i++)Add($"p{i}.xhtml",$"<html xmlns='http://www.w3.org/1999/xhtml'><head><meta name='viewport' content='width=600,height=900'/></head><body style='margin:0'><svg xmlns='http://www.w3.org/2000/svg' width='600' height='900' viewBox='0 0 600 900'><rect width='600' height='900' fill='#64A0DE'/><text x='150' y='200' font-size='100'>{i+1}</text></svg></body></html>");
            return fixture;
        }
        await Open(Fixture(false));await view.SetWideAsync(false);
        Program.Check(window.FindControl<Button>("PageLayoutButton")!.IsEnabled&&view.CanUseDouble,"Fixed comics expose the same double-page control as ordinary EPUB");
        window.FindControl<Button>("PageLayoutButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait(()=>view.Wide&&view.GetVisualDescendants().OfType<NativeWebView>().Count()==2&&!view.IsTurning);
        await (Task)typeof(EpubReaderView).GetField("layoutTransition",flags)!.GetValue(view)!;
        Program.Check(view.DisplayPages==2&&view.ChapterIndex==0&&view.LastVisibleBookPage is null or 2,"Two fixed spine pages share the existing EPUB spread");
        await Wait(()=>view.TotalPages is not null);
        Program.Check(view.TotalPages==5&&view.CurrentBookPage==1&&view.LastVisibleBookPage==2,"Comic spread keeps individual source-page numbering without padding pages");
        view.TurnAnimationEnabled=false;
        await view.TurnAsync(1);Program.Check(view.ChapterIndex==2&&view.CurrentBookPage==3&&view.LastVisibleBookPage==4,"One next command advances a complete two-page comic spread");
        await view.TurnAsync(1);Program.Check(view.ChapterIndex==4&&view.LastVisibleBookPage==5&&!view.CanTurnNext,"Odd final comic page leaves the companion slot unnumbered");
        await view.TurnAsync(-1);Program.Check(view.ChapterIndex==2&&view.LastVisibleBookPage==4,"Previous restores the preceding comic spread without skips");
        await view.SetWideAsync(false);await Wait(()=>view.TotalPages is not null);Program.Check(view.ChapterIndex==2&&view.DisplayPages==1&&view.CurrentBookPage==3,"Single-page switch preserves the first visible source page");
        await view.SetWideAsync(true);await Wait(()=>view.TotalPages is not null);Program.Check(view.ChapterIndex==2&&view.LastVisibleBookPage==4,"Returning to double mode restores the same comic spread");
        await view.FirstPageAsync();view.TurnAnimationEnabled=OperatingSystem.IsMacOS()||OperatingSystem.IsWindows();await view.TurnFromPointerAsync(1);
        Program.Check(view.ChapterIndex==2&&!view.IsNativeContentHidden,"Mouse command uses the common EPUB spread turn and restores visible native content");
        if (OperatingSystem.IsWindows())
        {
            await Open(Fixture(true));await view.SetWideAsync(true);await view.NavigateAsync(2);
            await view.TurnFromPointerAsync(1);
            Program.Check(view.ChapterIndex==4&&view.DisplayPages==1&&!view.IsNativeContentHidden
                &&await Web().InvokeReadingScript("window.__lazycatRevealReady")=="true",
                "The new single-page document runs its reveal callbacks when a fixed spread changes geometry");
        }
        if(Program.SamplePath is { } source)
        {
            var hash=SHA256.HashData(File.ReadAllBytes(source));await Open(source);await view.SetWideAsync(true);
            await Wait(()=>view.TotalPages is not null);
            Program.Check(view.CanUseDouble&&view.DisplayPages==2&&view.LastVisibleBookPage==2,"User manga pairs its first two fixed pages through the ordinary EPUB rules");
            view.TurnAnimationEnabled=false;await view.TurnAsync(1);
            Program.Check(view.ChapterIndex==2&&view.LastVisibleBookPage==4&&view.TotalPages==164,"Real manga double turn preserves its 164 source pages");
            await view.TurnAsync(-1);Program.Check(view.ChapterIndex==0&&view.LastVisibleBookPage==2,"Real manga returns to its first spread");
            Program.Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))),"Comic double layout never rewrites the source EPUB");
        }
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        await Task.Delay(80);
        Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-peer-native-estimate")==0
            &&ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,
            "Closing comic releases the reused peer and temporary animation frames");
    }

    private static async Task ComicPrefetchChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        async Task Wait(Func<bool> done){for(var i=0;i<1400;i++){if(done())return;await Task.Delay(10);}throw new Exception("Comic preload timeout");}
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[RasterComicFixture()])!;
        await view.SetWideAsync(true);await view.WaitForLayoutAsync();
        await Wait(()=>view.LastVisibleBookPage==2&&view.Interaction.CanNavigate);
        var server=(EpubResourceServer)typeof(EpubReaderView).GetField("server",flags)!.GetValue(view)!;
        var cache=typeof(EpubResourceServer).GetProperty("ComicPrefetch",flags)!.GetValue(server)!;
        int Prefetched()=> (int)cache.GetType().GetProperty("Count",flags)!.GetValue(cache)!;
        bool HasRaster(int chapter)
        {
            using var resource=(IDisposable?)cache.GetType().GetMethod("Borrow",flags)!.Invoke(cache,[$"art{chapter}.png"]);
            return resource is not null;
        }
        try { await Wait(()=>Prefetched()==2&&Enumerable.Range(2,2).All(HasRaster)); }
        catch (Exception error)
        {
            var plan=(string[])typeof(EpubReaderView).GetField("comicPrefetchPlan",flags)!.GetValue(view)!;
            throw new InvalidOperationException($"Comic preload plan={string.Join(",",plan)} pages={Prefetched()} resources={string.Join(",",Enumerable.Range(0,12).Where(HasRaster))} pressure={ResourceBudget.Shared.UnderPressure} budget={ResourceBudget.Shared.Used}",error);
        }
        Program.Check(!HasRaster(4)&&!HasRaster(5)&&view.GetVisualDescendants().OfType<NativeWebView>().Count()==2,
            "The opening comic spread warms only the following pair while the previous pair is absent");
        long PrefetchHits()=> (long)typeof(EpubResourceServer).GetProperty("ComicPrefetchHits",flags)!.GetValue(server)!;
        var beforeHits=PrefetchHits();
        view.TurnAnimationEnabled=false;
        var underlay=(Image)typeof(EpubReaderView).GetField("pageUnderlay",flags)!.GetValue(view)!;
        var turnOverlay=(PageTurnOverlay)typeof(EpubReaderView).GetField("pageTurn",flags)!.GetValue(view)!;
        Task moving;
        using (await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.WebResource,default))
        using (await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.WebResource,default))
        {
            moving=view.TurnFromPointerAsync(1);
            await Wait(()=>underlay.IsVisible&&view.IsNativeContentHidden);
            Program.Check(!moving.IsCompleted&&underlay.Source is not null&&!turnOverlay.IsVisible,
                "A delayed native comic target keeps the old complete spread in view without starting an animation");
        }
        await moving;
        var companion=view.GetVisualDescendants().OfType<NativeWebView>().Single(web=>web.Name=="EpubSecondary");
        Program.Check(view.CurrentBookPage==3&&view.LastVisibleBookPage==4&&!underlay.IsVisible&&!view.IsNativeContentHidden
            &&await Web().InvokeReadingScript("!!document.querySelector('svg image')&&window.__lazycatPages.ready()")=="true"
            &&await companion.InvokeReadingScript("document.querySelector('img').naturalWidth>0&&window.__lazycatPages.ready()")=="true",
            "Direct reveal delivers both decoded raster leaves, including an image referenced by SVG");
        Program.Check(PrefetchHits()>beforeHits,"Native foreground requests reuse cached comic resources during the turn");
        await Wait(()=>Prefetched()==4&&new[]{0,1,4,5}.All(HasRaster));
        Program.Check(!HasRaster(2)&&!HasRaster(3),"Preload follows the new spread and drops pages outside its six-page window");
        ResourceBudget.Shared.UpdatePressure(100,100,0);
        try
        {
            view.TrimTurnFrames();
            Program.Check(Prefetched()==0&&view.CurrentBookPage==3,"Resource pressure releases preloads while the current comic remains readable");
        }
        finally {ResourceBudget.Shared.UpdatePressure(0,100,0);}
        view.TurnAnimationEnabled=true;
        using (await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.WebResource,default))
        using (await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.WebResource,default))
        {
            moving=view.TurnFromPointerAsync(1);
            await Wait(()=>underlay.IsVisible&&view.IsNativeContentHidden&&turnOverlay.IsVisible&&turnOverlay.Progress>0);
            await Task.Delay(280);
            Program.Check(!moving.IsCompleted&&underlay.Source is not null&&turnOverlay.Progress<1,
                "A pointer turn starts the fold from the prepared source while a slow target remains pending");
        }
        await moving;
        Program.Check(view.CurrentBookPage==5&&view.LastVisibleBookPage==6&&!underlay.IsVisible&&!view.IsNativeContentHidden,
            "The paper turn completes with the decoded pair and restores the native spread");
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        await Wait(()=>ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-input")==0);
        Program.Check(LazyCat.Core.ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-peer-native-estimate")==0&&LazyCat.Core.ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Closing comic releases the reused peer and temporary animation frames");
        Program.Check(Prefetched()==0&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-input")==0,
            "Closing the comic releases all preloaded source resources");
    }

    private static string RasterComicFixture()
    {
        const int pages=12;
        var path=Path.Combine(Program.Root,"comic-raster.epub");
        using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
        void Add(string name,string text)
        {
            using var writer=new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
        Add("META-INF/container.xml","<container><rootfiles><rootfile full-path='book.opf'/></rootfiles></container>");
        var manifest=string.Concat(Enumerable.Range(0,pages).Select(i=>
            $"<item id='p{i}' href='p{i}.xhtml' media-type='application/xhtml+xml'/><item id='a{i}' href='art{i}.png' media-type='image/png'/>"));
        var spine=string.Concat(Enumerable.Range(0,pages).Select(i=>$"<itemref idref='p{i}'/>"));
        Add("book.opf","<package><metadata><title>Raster Comic</title><meta property='rendition:layout'>pre-paginated</meta></metadata>"
            +$"<manifest>{manifest}</manifest><spine>{spine}</spine></package>");
        using var pixels=new SkiaSharp.SKBitmap(600,900);
        for(var i=0;i<pages;i++)
        {
            var art=i%2==0
                ? $"<svg xmlns='http://www.w3.org/2000/svg' width='600' height='900' viewBox='0 0 600 900'><image href='art{i}.png' width='600' height='900'/></svg>"
                : $"<img src='art{i}.png' width='600' height='900'/>";
            Add($"p{i}.xhtml","<html><head><meta name='viewport' content='width=600,height=900'/></head>"
                +$"<body style='margin:0'>{art}</body></html>");
            pixels.Erase(new SkiaSharp.SKColor((byte)(40+i*15),80,120));
            using var encoded=pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png,100);
            using var output=zip.CreateEntry($"art{i}.png").Open();
            encoded.SaveTo(output);
        }
        return path;
    }
}
