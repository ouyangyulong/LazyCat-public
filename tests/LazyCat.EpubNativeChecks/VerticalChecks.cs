using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Services;
using LazyCat.Core;

public partial class DesktopChecks
{
    private static string VerticalFixture(string name,bool constrained=false,bool fixedOnly=false)
    {
        var path=Path.Combine(Program.Root,name+".epub");
        using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
        void Add(string entry,string value){using var writer=new StreamWriter(zip.CreateEntry(entry).Open());writer.Write(value);}
        string Html(string body,string role="")=>"<html xmlns='http://www.w3.org/1999/xhtml' xmlns:epub='http://www.idpf.org/2007/ops'><head><meta name='viewport' content='width=600,height=800'/><style>body{font-family:serif;font-size:22px}p{line-height:1.6}figcaption{font-size:16px}</style></head><body "+role+">"+body+"</body></html>";
        Add("mimetype","application/epub+zip");Add("META-INF/container.xml","<container><rootfiles><rootfile full-path='book.opf'/></rootfiles></container>");
        Add("book.opf","<package><metadata><title>纵向阅读测试</title>"+(fixedOnly?"<meta property='rendition:layout'>pre-paginated</meta>":"")+"</metadata><manifest>"+
            string.Concat(new[]{"cover","nav","preface","body","fixed"}.Select(n=>"<item id='"+n+"' href='"+n+".xhtml' media-type='application/xhtml+xml' "+(n=="nav"?"properties='nav'":"")+"/>"))+"</manifest><spine page-progression-direction='ltr'>"+
            string.Concat((fixedOnly?new[]{"fixed"}:new[]{"cover","nav","preface","body","fixed"}).Select(n=>"<itemref idref='"+n+"' "+(n=="fixed"?"properties='rendition:layout-pre-paginated'":constrained?"properties='page-spread-left'":"")+"/>"))+"</spine></package>");
        Add("cover.xhtml",Html("<svg xmlns='http://www.w3.org/2000/svg' width='300' height='400'><rect width='300' height='400' fill='#386f8c'/></svg>","epub:type='cover'"));
        Add("nav.xhtml",Html("<nav epub:type='toc'><ol><li><a href='preface.xhtml'>前言</a></li><li><a href='body.xhtml#p20'>正文</a></li></ol></nav>"));
        var prose=string.Concat(Enumerable.Range(0,65).Select(i=>"<p id='p"+i+"'>第"+i+"段。“纵排引号”与『实心引号』。天地玄黄，宇宙洪荒。中文连续阅读，标点与分页应当保持完整。</p>"));
        Add("preface.xhtml",Html("<h1>前言</h1>"+prose,"epub:type='preface'"));
        Add("body.xhtml",Html("<h1>正文</h1><figure><svg xmlns='http://www.w3.org/2000/svg' width='120' height='80'><rect width='120' height='80' fill='#b86f31'/></svg><figcaption>图一：“横向图注”保持原样。<q id='captionQuote'>图注引文</q></figcaption></figure><nav epub:type='toc'>书内目录 “保持原样”</nav><q id='inlineQuote'>正文语义引文</q>"+prose));
        Add("fixed.xhtml",Html("<h1>固定版式 “保持”</h1><p>原画布不能转换。</p>"));return path;
    }
    private static async Task VerticalChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        async Task Wait(Func<bool> done,string label){for(var i=0;i<3000;i++){if(done())return;await Task.Delay(10);}throw new Exception(label+": "+view.BookPageCountError);}
        async Task Open(string path){await Wait(()=>view.Interaction.CanLeave,"leave");await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[path])!;await view.SetWideAsync(false);await view.WaitForLayoutAsync();}
        async Task<bool> JS(string script)=>await Web().InvokeReadingScript(script)=="true";
        var output=Path.Combine(Directory.GetCurrentDirectory(),"work/epub-vertical-2026-11-11");Directory.CreateDirectory(output);
        async Task Capture(string name)
        {
            if(OperatingSystem.IsMacOS()||OperatingSystem.IsWindows())
            {using var image=await MacWebPageSnapshot.CaptureAsync(Web(),default);image.Value.Image.Save(Path.Combine(output,name+".png"));}
        }
        var path=VerticalFixture("vertical");var hash=SHA256.HashData(File.ReadAllBytes(path));await Open(path);
        var properties = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
        var notice = properties.FindControl<TextBlock>("ReadingConstraintText")!;
        const string semanticNotice = "若书籍未使用规范化语义标记，可能会影响部分内容的阅读体验";
        await view.SetVerticalAsync(false);
        await Wait(() => notice.Text == semanticNotice, "horizontal reflow notice");
        Program.Check(window.Title == "慵懒的猫" && window.Title == ProductIdentity.Name,
            "Opening a flowable book keeps the product name as the window title");
        Program.Check(window.FindControl<Button>("TextDirectionButton") is null,"EPUB omits the writing-direction navigation button");
        await view.SetVerticalAsync(true);await view.NavigateAsync(3);
        Program.Check(notice.Text == semanticNotice, "Changing to vertical text retains the shared reflow notice");
        Console.WriteLine("VERTICAL METRICS "+await Web().InvokeReadingScript("JSON.stringify({state:window.__lazycatPages.state(),w:document.body.scrollWidth,h:document.body.scrollHeight,mode:getComputedStyle(document.body).writingMode})"));
        Program.Check(await JS("getComputedStyle(document.body).writingMode==='vertical-rl'&&window.__lazycatPages.state().vertical"),"EPUB body enters vertical writing");
        Program.Check(view.RightToLeft&&view.Direction.IsLocked&&view.PageCount>2,"Vertical EPUB locks right binding and produces multiple pages");
        Program.Check(await JS("getComputedStyle(document.querySelector('figcaption')).writingMode==='horizontal-tb'&&document.querySelector('figcaption').textContent.includes('“横向图注”')"),"Image captions remain horizontal with original quotes");
        Program.Check(await JS("getComputedStyle(document.querySelector('nav')).writingMode==='horizontal-tb'&&document.querySelector('nav').textContent.includes('“保持原样”')"),"Embedded TOC stays horizontal and unchanged");
        Program.Check(await JS("document.querySelector('#p0').textContent.includes('﹁纵排引号﹂')&&document.querySelector('#p0').textContent.includes('﹁实心引号﹂')"),"EPUB reuses solid quote display substitutions");
        Program.Check(await JS("getComputedStyle(document.querySelector('#inlineQuote')).quotes.includes('﹁')"),"Semantic quote elements use the same solid vertical presentation");
        Program.Check(await JS("!getComputedStyle(document.querySelector('#captionQuote')).quotes.includes('﹁')"),"Semantic caption quotes retain their original horizontal presentation");
        await Capture("vertical-body");
        typeof(MainWindow).GetMethod("ShowFileContextMenu",flags)!.Invoke(window,[window.FindControl<Grid>("ReaderArea"),typeof(MainWindow).GetMethod("CurrentOperationTarget",flags)!.Invoke(window,null)]);
        var context=(ContextMenu)typeof(MainWindow).GetField("activeContextMenu",flags)!.GetValue(window)!;
        Program.Check(!context.Items.OfType<MenuItem>().Any(item => item.Header?.ToString() is "单页" or "双页"
            || item.Header?.ToString()?.StartsWith("文本方向：") == true), "EPUB keeps layout and writing direction out of the reader context menu");
        context.Close();
        await view.JumpPageAsync(0);
        view.TurnAnimationEnabled=true;
        var overlay=(PageTurnOverlay)typeof(EpubReaderView).GetField("pageTurn",flags)!.GetValue(view)!;
        var turning=view.TurnPhysicalAsync(-1);
        await Wait(()=>overlay.IsVisible||turning.IsCompleted,"vertical animation");
        Program.Check(overlay.IsVisible&&overlay.RightBound&&!overlay.TurnsLeft&&overlay.Spine>0,"Vertical EPUB reuses right-bound single-page animation");
        var lockedMode=view.Appearance.Vertical;await view.SetVerticalAsync(!lockedMode);
        Program.Check(view.Appearance.Vertical==lockedMode,"Accepted EPUB turns reject a conflicting writing-mode change");
        await turning;
        Program.Check(view.PageIndex==1,"Physical left advances the right-bound EPUB");
        Program.Check(await JS("Math.abs(scrollY-innerHeight)<2&&Math.abs(scrollX)<2"),"Vertical pagination scrolls exactly one measured page");
        await view.TurnPhysicalAsync(1);Program.Check(view.PageIndex==0,"Physical right returns to the earlier EPUB page");
        var session=(IReaderSession)typeof(MainWindow).GetProperty("ActiveReaderSession",flags)!.GetValue(window)!;
        session.MoveFromPointer(-1);await Wait(()=>view.PageIndex==1&&!view.Interaction.Turning,"pointer direction");
        Program.Check(view.PageIndex==1,"Shared pointer adapter maps the right mouse button to vertical next-page intent");
        view.TurnAnimationEnabled=false;
        var captures=ContentWorkScheduler.Shared.Snapshot().Single(s=>s.Lane=="native-preview").Started;
        await view.TurnAsync(1);
        Program.Check(view.PageIndex==2&&ContentWorkScheduler.Shared.Snapshot().Single(s=>s.Lane=="native-preview").Started==captures,"Disabling vertical animation turns normally without generating snapshots");
        view.TurnAnimationEnabled=true;
        await view.NavigateTargetAsync("body.xhtml#p20");var position=view.CapturePosition()!;
        Program.Check(await JS("document.querySelector('[data-lazycat-reading-boundary]')===null||document.querySelector('[data-lazycat-reading-boundary]').getBoundingClientRect().width===0"),"Vertical anchor marker does not consume a text column");
        await view.SetVerticalAsync(false);
        Program.Check(!view.RightToLeft&&await JS("getComputedStyle(document.body).writingMode==='horizontal-tb'&&document.querySelector('#p0').textContent.includes('“纵排引号”')"),"Horizontal mode restores original quotes and direction");
        Program.Check(view.CapturePosition()?.ChapterPath==position.ChapterPath&&view.CapturePosition()?.DomPath==position.DomPath&&view.CapturePosition()?.CharacterOffset==position.CharacterOffset,"Writing-mode change preserves the chapter anchor");
        for(var flip=0;flip<3;flip++){await view.SetVerticalAsync(true);await view.SetVerticalAsync(false);}
        Program.Check(await JS("document.querySelector('#p20').textContent===document.querySelector('#p19').textContent.replace('第19段','第20段')"),"Repeated mode changes preserve text through split DOM anchors without duplication");
        await view.SetVerticalAsync(true);await view.SetWideAsync(true);
        await Wait(()=>view.TotalPages is >0&&!view.IsCountingBookPages,"vertical page count");
        Program.Check(view.BookPageCountError is null,"Vertical foreground and background chapter counting complete");
        var bookmark=Guid.NewGuid();view.SetBookmarkPositions([(bookmark,view.CapturePosition()!)],bookmark);
        await Wait(()=>view.PageNumberForBookmark(bookmark) is not null,"bookmark mapping");
        Program.Check(view.PageNumberForBookmark(bookmark)==view.CurrentBookPage,"Vertical bookmarks and current book pages share the measured index");
        var primary=Web();Program.Check(Grid.GetColumn(primary)==2,"Vertical double-page EPUB places the earlier leaf on the right");
        await (Task)typeof(EpubReaderView).GetMethod("RefreshPaperNumbersAsync",flags)!.Invoke(view,null)!;
        Program.Check(await JS("!document.querySelector('[data-lazycat-page-number]')||getComputedStyle(document.querySelector('[data-lazycat-page-number]')).writingMode==='horizontal-tb'"),"Vertical paper numbers remain horizontal");
        await Capture("vertical-right-leaf");
        await view.NavigateAsync(1);Program.Check(await JS("!window.__lazycatPages.state().vertical&&getComputedStyle(document.body).writingMode==='horizontal-tb'"),"Spine TOC remains horizontal in vertical reading mode");
        await view.NavigateAsync(0);Program.Check(await JS("!window.__lazycatPages.state().vertical"),"Cover is excluded from vertical conversion");
        await view.NavigateAsync(2);Program.Check(await JS("window.__lazycatPages.state().vertical"),"Preface uses the same vertical adapter as prose");
        await view.NavigateAsync(4);Program.Check(await JS("window.__lazycatImages.fixed&&!window.__lazycatPages.state().vertical"),"Fixed canvas is not converted");
        Program.Check(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(hash),"EPUB writing changes leave the source bytes intact");
        await Open(VerticalFixture("constrained",true));await view.SetVerticalAsync(true);
        Program.Check(view.Direction is { SpineRight: true, IsLocked: true },"Vertical writing keeps leftward navigation in a book with authored page sides");
        Program.Check(view.Document!.ReadingConstraintNotice is { } constraint && notice.Text == constraint + "\n" + semanticNotice,
            "The property pane retains publication-specific constraints along with the shared reflow notice");
        await Open(VerticalFixture("fixed-only",fixedOnly:true));
        Program.Check(!view.CanChangeTextDirection&&!view.RightToLeft&&!view.Appearance.Vertical
            &&view.Document!.ReadingConstraintNotice is null&&!window.FindControl<FilePropertiesPanel>("PropertiesPanel")!.FindControl<Control>("ReadingConstraintNotice")!.IsVisible,
            "Fixed-only publication disables writing conversion without a publication warning");
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        await Wait(()=>new[]{"epub-web-native-estimate","epub-peer-native-estimate","epub-counter-native-estimate","epub-page-index","epub-reference-measure","turn-snapshot","webview2-capture-input"}.All(k=>ResourceBudget.Shared.Snapshot().GetValueOrDefault(k)==0),"vertical resource cleanup");
        Program.Check(view.Document is null,"Leaving EPUB releases vertical readers, counters, page indices and frame budgets");
        Program.Check(!window.FindControl<FilePropertiesPanel>("PropertiesPanel")!.FindControl<Control>("ReadingConstraintNotice")!.IsVisible,"Publication warning is cleared when leaving the book");
        var textPath = Path.Combine(Program.Root, "flowing-title.txt");
        await File.WriteAllTextAsync(textPath, string.Concat(Enumerable.Repeat("纯文本阅读。\n", 250)));
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [textPath])!;
        Program.Check(window.Title == ProductIdentity.Name && string.IsNullOrEmpty(notice.Text)
            && !properties.FindControl<Control>("ReadingConstraintNotice")!.IsVisible,
            "TXT keeps the stable product title and omits the markup notice");
    }
}
