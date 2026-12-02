using System.IO.Compression;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static string FrameFixture(int paragraphs=180)
    {
        var path=Path.Combine(Program.Root,"frame-reuse.epub");
        using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
        void Add(string name,string value){using var writer=new StreamWriter(zip.CreateEntry(name).Open());writer.Write(value);}
        Add("META-INF/container.xml","<container><rootfiles><rootfile full-path='book.opf'/></rootfiles></container>");
        Add("book.opf","<package><metadata><title>Frame reuse</title></metadata><manifest><item id='nav' href='toc.xhtml' media-type='application/xhtml+xml' properties='nav'/><item id='decor' href='decor.css' media-type='text/css'/><item id='a' href='a.xhtml' media-type='application/xhtml+xml'/><item id='b' href='b.xhtml' media-type='application/xhtml+xml'/></manifest><spine><itemref idref='a'/><itemref idref='b'/></spine></package>");
        Add("toc.xhtml", """
            <html xmlns:epub="http://www.idpf.org/2007/ops"><body><nav epub:type="toc"><ol>
            <li><a href="a.xhtml">Chapter A</a><ol><li><a href="a.xhtml#p80">Section A.1</a></li></ol></li>
            <li><a href="b.xhtml">Chapter B</a></li>
            </ol></nav></body></html>
            """);
        Add("decor.css","p{background-image:linear-gradient(white,#fefefe)}");
        foreach(var chapter in new[]{"a","b"})Add(chapter+".xhtml","<html><head><style>p{font-size:18px;line-height:1.6}</style></head><body>"+
            string.Concat(Enumerable.Range(0,paragraphs).Select(i=>$"<p id='p{i}'>{chapter} 第{i}段。静态正文与翻页画面。Dense text must retain exact source positions and paper numbers.</p>"))+"</body></html>");
        return path;
    }
    private static async Task FrameReuseChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        // Exercise the Windows ownership/cadence policy on the local native
        // producer too. WK timings are never reported as Windows performance.
        typeof(EpubReaderView).GetField("usePreparedTurnFrames",flags)!.SetValue(view,true);
        object? Field(string name)=>typeof(EpubReaderView).GetField(name,flags)!.GetValue(view);
        long Count(string name)=>(long)Field(name)!;
        bool Retained()=>Field("retainedTurnFrame") is not null;
        async Task Wait(Func<bool> done){for(var i=0;i<3000;i++){if(done())return;await Task.Delay(10);}throw new TimeoutException("Frame reuse: "+view.BookPageCountError);}
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[FrameFixture()])!;
        await view.SetWideAsync(true);await view.WaitForLayoutAsync();
        await Wait(()=>view.TotalPages>8&&!view.IsCountingBookPages&&view.Interaction.CanNavigate);
        await view.JumpPageAsync(2);
        var captures=Count("turnFrameCaptures");await view.TurnFromPointerAsync(1);
        Program.Check(Count("turnFrameCaptures")==captures+2&&Retained(),"First static turn captures source and target and retains exactly one target owner");
        var hits=Count("turnFrameCacheHits");captures=Count("turnFrameCaptures");var page=view.PageIndex;
        await view.TurnFromPointerAsync(1);
        Program.Check(view.PageIndex==page+2&&Count("turnFrameCaptures")==captures+1&&Count("turnFrameCacheHits")==hits+1&&Retained(),
            "A settled double-page turn reuses current pixels and captures only the new spread");
        await view.TurnFromPointerAsync(-1);
        Program.Check(Count("turnFrameCacheHits")==hits+2&&Retained(),"Reverse turns reuse the displayed spread without confusing reading direction");
        var companion=view.GetVisualDescendants().OfType<NativeWebView>().Single(v=>v.Name=="EpubSecondary");
        await companion.InvokeReadingScript("document.querySelector('p').style.color='rgb(13,123,41)';true");
        await Wait(()=>!Retained());
        Program.Check(!Retained(),"Changes to the companion leaf invalidate the entire retained spread");
        await view.TurnFromPointerAsync(1);
        await view.JumpPageAsync(2);
        Program.Check(!Retained(),"Absolute navigation never borrows a previous page frame");
        await view.TurnFromPointerAsync(1);
        await web().InvokeReadingScript("document.querySelector('p').style.color='rgb(173,23,41)';true");
        await Wait(()=>!Retained());
        Program.Check(!Retained(),"An idle DOM style change immediately releases retained pixels");
        captures=Count("turnFrameCaptures");await view.TurnFromPointerAsync(1);
        Program.Check(Count("turnFrameCaptures")==captures+2&&Retained(),"Changed pixels are recaptured before another animation");
        var old=view.Appearance;
        view.SetAppearance(old with{Size=old.Size+2});await view.WaitForLayoutAsync();
        Program.Check(!Retained(),"Font reflow drops the previous layout frame");
        await view.TurnFromPointerAsync(1);Program.Check(Retained(),"A new stable layout may retain its own frame");
        await view.SetWideAsync(false);Program.Check(!Retained(),"Changing leaf count releases the retained spread");
        await view.TurnFromPointerAsync(-1);
        window.RequestedThemeVariant=ThemeVariant.Dark;await view.WaitForLayoutAsync();
        Program.Check(!Retained(),"Paper theme changes invalidate cached pixels");
        await view.TurnFromPointerAsync(1);
        var previousSize=view.Bounds.Size;
        window.Width+=100;window.Height+=60;
        await Wait(()=>view.Bounds.Size!=previousSize);await view.WaitForLayoutAsync();
        Program.Check(!Retained(),"Viewport changes invalidate cached pixel geometry");
        await view.TurnFromPointerAsync(-1);
        ResourceBudget.Shared.UpdatePressure(100,100,0);
        try{view.TrimTurnFrames();Program.Check(!Retained(),"Memory pressure drops retained pixels without waiting for another turn");}
        finally{ResourceBudget.Shared.UpdatePressure(0,100,0);}
        await view.TurnFromPointerAsync(1);
        view.TurnAnimationEnabled=false;
        Program.Check(!Retained(),"Disabling animation immediately releases its last frame");
        captures=Count("turnFrameCaptures");await view.TurnFromPointerAsync(-1);
        Program.Check(Count("turnFrameCaptures")==captures,"Disabled animation creates no native frames");
        view.TurnAnimationEnabled=true;
        await web().InvokeReadingScript("window.__frameReady=window.__lazycatPages.ready;window.__lazycatPages.ready=()=>false;true");
        var overlay=(PageTurnOverlay)Field("pageTurn")!;var moving=view.TurnFromPointerAsync(1);
        await Wait(()=>overlay.IsVisible&&overlay.Progress>0);
        await Task.Delay(300);
        Program.Check(!moving.IsCompleted&&overlay.Progress<1&&view.IsNativeContentHidden
            &&ReferenceEquals(overlay.CurrentLeft.Image,overlay.IncomingLeft),
            "The pointer fold starts from the retained source and holds before finishing onto an unready target");
        await web().InvokeReadingScript("window.__lazycatPages.ready=window.__frameReady;true");await moving;
        Program.Check(!view.IsNativeContentHidden&&Retained(),"A prepared target completes its turn and retains only its final frame");
        view.TurnAnimationEnabled=false;view.TurnAnimationEnabled=true;
        using(var denied=ResourceBudget.Shared.Reserve("reuse-budget-test",ResourceBudget.Shared.Limit-ResourceBudget.Shared.Used-1))
        {
            var beforePage=view.PageIndex;
            await view.TurnFromPointerAsync(-1);
            Program.Check(view.PageIndex==beforePage-1&&!view.IsTurning&&!view.IsNativeContentHidden&&!Retained(),
                "Frame budget refusal keeps normal navigation available without retaining partial pixels");
        }
        await view.TurnFromPointerAsync(1);
        var source=view.Document!;
        File.SetLastWriteTimeUtc(source.Path,source.SourceModifiedUtc.AddSeconds(2));
        Program.Check(!view.EnsureSourceCurrent()&&!Retained(),"A changed source drops retained pixels before another command");
        await view.OpenAsync(await EpubDocument.OpenAsync(source.Path,default),default);
        await view.WaitForLayoutAsync();
        await Wait(()=>!view.IsCountingBookPages&&view.Interaction.CanNavigate);
        await view.TurnFromPointerAsync(1);
        await web().InvokeReadingScript("const s=document.createElement('style');s.id='frame-import';s.textContent='@import url(decor.css);';document.head.appendChild(s);true");
        var imported=false;
        for(var attempt=0;attempt<100&&!imported;attempt++)
        {
            imported=await web().InvokeReadingScript("(()=>{const r=document.getElementById('frame-import').sheet.cssRules[0];return !!(r&&r.styleSheet&&r.styleSheet.cssRules.length)})()")=="true";
            if(!imported)await Task.Delay(30);
        }
        await view.TurnFromPointerAsync(1);
        Program.Check(imported&&!Retained(),"Imported CSS image backgrounds use fresh captures as well");
        await web().InvokeReadingScript("document.getElementById('frame-import').remove();true");
        await web().InvokeReadingScript("const i=document.createElement('img');i.id='frame-image';i.src='data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7';document.body.appendChild(i);true");
        await view.TurnFromPointerAsync(1);
        Program.Check(!Retained(),"Image chapters use fresh captures rather than retaining potentially animated pixels");
        await web().InvokeReadingScript("document.getElementById('frame-image').remove();true");
        await view.TurnFromPointerAsync(-1);
        Program.Check(Retained(),"Returning to confirmed static text allows reuse again");
        await web().InvokeReadingScript("const editor=document.createElement('input');editor.id='frame-editor';document.body.appendChild(editor);true");
        await view.TurnFromPointerAsync(1);
        Program.Check(!Retained(),"Interactive document controls use fresh captures instead of retaining focus or caret pixels");
        await web().InvokeReadingScript("document.getElementById('frame-editor').remove();true");
        await web().InvokeReadingScript("const pulseStyle=document.createElement('style');pulseStyle.textContent='@keyframes pulse{from{opacity:.8}to{opacity:1}} p{animation:pulse 2s infinite}';document.head.appendChild(pulseStyle);true");
        await Wait(()=>!Retained());await view.TurnFromPointerAsync(1);
        Program.Check(!Retained(),"Animated document content takes the fresh-frame path");
        await web().InvokeReadingScript("window.__lazycatPages.ready=()=>false;true");
        moving=view.TurnFromPointerAsync(-1);await Task.Delay(120);
        view.Clear();await moving;
        await Wait(()=>new[]{"turn-snapshot","turn-frame-layout","webview2-capture-input","epub-web-native-estimate","epub-peer-native-estimate","epub-counter-native-estimate"}
            .All(k=>ResourceBudget.Shared.Snapshot().GetValueOrDefault(k)==0));
        Program.Check(!Retained()&&!view.IsTurning,"Clearing during target preparation drains retained and active native frame ownership");
    }
}
