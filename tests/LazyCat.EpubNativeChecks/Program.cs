using System.IO.Compression;
using System.Text;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Core;
using LazyCat.Controls;
using LazyCat.Services;

internal static class Program
{
    public static string Root=Path.Combine(Path.GetTempPath(),"LazyCat-EpubNative-"+Guid.NewGuid().ToString("N"));
    public static int Count;
    public static bool SnapshotOnly;
    public static bool PagesOnly;
    public static bool TurnFixes;
    public static bool LayoutOnly;
    public static bool FitChapters;
    public static bool GlobalPages;
    public static string? SamplePath;
    public static void Check(bool ok,string name){if(!ok)throw new Exception(name);Count++;Console.WriteLine("PASS "+name);}
    public static string Fixture(string name,string? protection=null,bool epub2=false,bool badPath=false)
    {
        var path=Path.Combine(Root,name+".epub");
        File.Delete(path);
        using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
        void Add(string name,string text){using var writer=new StreamWriter(zip.CreateEntry(name).Open(),new UTF8Encoding(false));writer.Write(text);}
        Add("mimetype","application/epub+zip");
        Add("META-INF/container.xml","<container><rootfiles><rootfile full-path='EPUB/book.opf'/></rootfiles></container>");
        Add("EPUB/book.opf",$"<package unique-identifier='id'><metadata><title>Native EPUB 测试</title><identifier id='id'>urn:uuid:1234</identifier></metadata><manifest><item id='one' href='Text/第一章.xhtml' media-type='application/xhtml+xml'/><item id='two' href='Text/second.xhtml' media-type='application/xhtml+xml'/><item id='css' href='book.css' media-type='text/css'/><item id='svg' href='image.svg' media-type='image/svg+xml'/><item id='font' href='font.ttf' media-type='font/ttf'/><item id='nav' href='{(epub2?"toc.ncx":"nav.xhtml")}' media-type='{(epub2?"application/x-dtbncx+xml":"application/xhtml+xml")}' properties='{(epub2?"":"nav")}'/></manifest><spine toc='nav'><itemref idref='two'/><itemref idref='one'/></spine></package>");
        Add("EPUB/nav.xhtml","<html xmlns:epub='http://www.idpf.org/2007/ops'><body><nav epub:type='toc'><ol><li><a href='Text/第一章.xhtml#target'>第一章</a></li><li><a href='Text/second.xhtml'>第二章</a></li></ol></nav></body></html>");
        Add("EPUB/toc.ncx","<ncx><navMap><navPoint><navLabel><text>旧目录</text></navLabel><content src='Text/second.xhtml'/></navPoint></navMap></ncx>");
        foreach(var (file,title) in new[]{("第一章.xhtml","第一章"),("second.xhtml","第二章")})
        {
            var prose=string.Concat(Enumerable.Range(0,220).Select(i=>$"<p id='p{i}'>Paragraph {i} — 中文正文与 English text. Long content for native text reflow and DOM positions.</p>"));
            Add("EPUB/Text/"+file,"<!DOCTYPE html><html xmlns='http://www.w3.org/1999/xhtml'><head><title>"+title+"</title><link rel='stylesheet' href='../book.css'/><script>window.bookScriptRan=true;</script></head><body onload='window.bookEventRan=true'><h1>"+title+"</h1><div id='grid'><span>A</span><span>B</span></div><img id='pic' src='../image.svg'/><a id='remote' href='https://example.com/'>外链</a><a id='next' href='第一章.xhtml#target'>书内链接</a>"+prose+"<p id='target'>锚点&nbsp;target</p></body></html>");
        }
        Add("EPUB/book.css","@font-face{font-family:FixtureFont;src:url('font.ttf')}body{color:rgb(12,34,56);font-family:FixtureFont,sans-serif}#grid{display:grid;grid-template-columns:1fr 1fr}p{font-size:18px;line-height:1.6}");
        Add("EPUB/image.svg","<svg xmlns='http://www.w3.org/2000/svg' width='80' height='60'><rect width='80' height='60' fill='blue'/></svg>");
        var font=OperatingSystem.IsMacOS()?"/System/Library/Fonts/Supplemental/Arial.ttf":Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts),"arial.ttf");
        if(File.Exists(font))
        {
            var bytes=File.ReadAllBytes(font);
            if(protection=="http://www.idpf.org/2008/embedding")
            {
                var key=System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes("urn:uuid:1234"));
                for(var i=0;i<Math.Min(1040,bytes.Length);i++)bytes[i]^=key[i%key.Length];
            }
            using var output=zip.CreateEntry("EPUB/font.ttf").Open();output.Write(bytes);
        }
        else Add("EPUB/font.ttf",new string('A',1100));
        if(protection is not null)Add("META-INF/encryption.xml","<encryption><EncryptedData><EncryptionMethod Algorithm='"+protection+"'/><CipherData><CipherReference URI='EPUB/font.ttf'/></CipherData></EncryptedData></encryption>");
        if(badPath)Add("../escape.xhtml","bad");
        return path;
    }
    [STAThread] public static int Main(string[] args)
    {
        SnapshotOnly=args.Contains("--snapshot");PagesOnly=args.Contains("--pages");TurnFixes=args.Contains("--turn-fixes");LayoutOnly=args.Contains("--layout");
        var sample=Array.IndexOf(args,"--sample");if(sample>=0)SamplePath=args[sample+1];
        FitChapters=args.Contains("--fit-chapters");
        GlobalPages=args.Contains("--global-pages");
        if(FitChapters||args.Contains("--latency-profile")||args.Contains("--font-turn-profile")||args.Contains("--maximized-clicks")||args.Contains("--trace")){System.Diagnostics.Trace.Listeners.Add(new System.Diagnostics.TextWriterTraceListener(Console.Out));System.Diagnostics.Trace.AutoFlush=true;}
        Directory.CreateDirectory(Root);
        try
        {
            if (args is ["--kindle-directory", _])
                return AppBuilder.Configure<DesktopChecks>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
            if(args is ["--publication-audit",var publicationDirectory])return PublicationAudit.RunAsync(publicationDirectory).GetAwaiter().GetResult();
            Fixture("plain");Fixture("drm","http://www.w3.org/2001/04/xmlenc#aes256-cbc");Fixture("font","http://www.idpf.org/2008/embedding");
            if(args.Contains("--desktop"))return AppBuilder.Configure<DesktopChecks>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
            RunAsync().GetAwaiter().GetResult();return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
        finally{Directory.Delete(Root,true);}
    }
    private static async Task RunAsync()
    {
        await CompatibilityChecks.RunAsync();
        var book=await EpubDocument.OpenAsync(Path.Combine(Root,"plain.epub"),default);
        Check(book.Title=="Native EPUB 测试","Shared metadata parser");
        Check(book.Spine[0].EndsWith("second.xhtml"),"Shared spine order");
        Check(book.Chapters[0].Target.EndsWith("第一章.xhtml#target"),"Shared contents and anchor");
        using(var server=new EpubResourceServer(book))
        using(var client=new HttpClient())
        {
            var response=await client.GetAsync(server.Url(book.Spine[0]));var body=await response.Content.ReadAsStringAsync();
            Check(response.IsSuccessStatusCode,"Native resource service");
            Check(body.Contains("display:grid")==false && body.Contains("id=\"grid\""),"Original markup retained");
            Check(!body.Contains("<script")&&!body.Contains("onload="),"LazyCat script stripped");
            Check(response.Headers.GetValues("Content-Security-Policy").Single().Contains("script-src 'none'"),"Offline CSP");
            var idle=Enumerable.Range(0,6).Select(_=>new System.Net.Sockets.TcpClient()).ToArray();
            try
            {
                await Task.WhenAll(idle.Select(c=>c.ConnectAsync(System.Net.IPAddress.Loopback,server.Origin.Port)));
                await Task.Delay(30);var watch=System.Diagnostics.Stopwatch.StartNew();
                var concurrent=await client.GetAsync(server.Url(book.Spine[0]));
                Check(concurrent.IsSuccessStatusCode&&watch.ElapsedMilliseconds<1500,"Speculative idle connections do not block chapter requests");
            }
            finally{foreach(var connection in idle)connection.Dispose();}
            for(var i=0;i<100&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("reading-web-request")!=0;i++)await Task.Delay(10);
            Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("reading-web-request")==0,"Request-header budgets release after idle clients close");
            Check((await client.GetAsync(server.Url("missing.xhtml"))).StatusCode==System.Net.HttpStatusCode.NotFound,"Missing resource");
            Check((await client.GetAsync(new Uri(server.Origin,"/other/EPUB/book.css"))).StatusCode==System.Net.HttpStatusCode.Forbidden,"Session boundary");
            Check((await client.PostAsync(server.Url(book.Spine[0]),new StringContent("x"))).StatusCode==System.Net.HttpStatusCode.Forbidden,"Writes refused");
        }
        var old=await EpubDocument.OpenAsync(Fixture("epub2",epub2:true),default);Check(old.Chapters[0].Title=="旧目录","Existing NCX parser");
        var rawPath=Fixture("font","http://www.idpf.org/2008/embedding");var font=await EpubDocument.OpenAsync(rawPath,default);
        using(var resource=await font.ReadWebResourceAsync("EPUB/font.ttf",default))
        using(var zip=ZipFile.OpenRead(rawPath))
        {
            using var entry=zip.GetEntry("EPUB/font.ttf")!.Open();var first=entry.ReadByte();var key=System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes("urn:uuid:1234"));
            Check(resource.Value[0]==(byte)(first^key[0]),"IDPF font preprocessing");
        }
        await Throws<NotSupportedException>(()=>EpubDocument.OpenAsync(Path.Combine(Root,"drm.epub"),default),"DRM refused");
        await Throws<InvalidDataException>(()=>EpubDocument.OpenAsync(Fixture("escape",badPath:true),default),"ZIP traversal refused");
        var before=ResourceBudget.Shared.Used;
        using(var resource=await book.ReadWebResourceAsync(book.Spine[0],default))Check(ResourceBudget.Shared.Used>before,"Input budget reserved before bytes");
        Check(ResourceBudget.Shared.Used==before,"Input budget released");
        using(var occupied=ResourceBudget.Shared.Reserve("test-budget",ResourceBudget.Shared.Limit-before))
            await Throws<ResourceLimitException>(async()=>{using var refused=await book.ReadWebResourceAsync(book.Spine[0],default);},"Budget refusal");
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();await Throws<OperationCanceledException>(async()=>{using var lease=await book.ReadWebResourceAsync(book.Spine[0],cancelled.Token);},"Resource cancellation");
        File.SetLastWriteTimeUtc(book.Path,DateTime.UtcNow.AddMinutes(1));
        await Throws<IOException>(async()=>{using var lease=await book.ReadWebResourceAsync(book.Spine[0],default);},"SourceVersion change refused");
        Console.WriteLine($"Native EPUB core passed: {Count}");
    }
    private static async Task Throws<T>(Func<Task> action,string label)where T:Exception{try{await action();}catch(T){Check(true,label);return;}throw new Exception(label);}
}
public partial class DesktopChecks : LazyCat.App
{
    public override void OnFrameworkInitializationCompleted()
    {
        var desktop=(IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        var window=new MainWindow(new RecentFilesStore(Path.Combine(Program.Root,"recent.json")),
            new SortSettingsStore(Path.Combine(Program.Root,"sort.json")),
            epubBookmarks: Environment.GetCommandLineArgs().Any(arg => arg is "--kindle" or "--bookmark-progress")
                ? new EpubBookmarksStore(Path.Combine(Program.Root, "epub-bookmarks.json")) : null);
        desktop.MainWindow=window;
        window.Opened+=async(_,_)=>
        {
            try{await RunAsync(window);Console.WriteLine($"Native EPUB desktop passed: {Program.Count}");window.Close();}
            catch(Exception error){Console.Error.WriteLine(error);desktop.Shutdown(1);}
        };
    }
    private static async Task RunAsync(MainWindow window)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        async Task Open(string name)=>await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[Path.Combine(Program.Root,name+".epub")])!;
        var view=window.FindControl<EpubReaderView>("EpubView")!;
        NativeWebView Web()=>view.GetVisualDescendants().OfType<NativeWebView>().Single(x=>x.Name=="EpubPrimary");
        if(Environment.GetCommandLineArgs().Contains("--prepared-turn-frames"))typeof(EpubReaderView).GetField("usePreparedTurnFrames",flags)!.SetValue(view,true);
        if(Environment.GetCommandLineArgs().Contains("--legacy-turn-frames"))typeof(EpubReaderView).GetField("usePreparedTurnFrames",flags)!.SetValue(view,false);
        if(Environment.GetCommandLineArgs().Contains("--sidebar-ui")){await SidebarDesktopChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--focus-handoff")){await FocusHandoffChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--input-sync")){await InputSyncChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--continuous-fixed")){await FixedStripChecks(window,view,Web);return;}
        var args = Environment.GetCommandLineArgs();
        if (args.Contains("--markdown")) { await MarkdownChecks(window); return; }
        if (args.Contains("--web-find")) { await WebFindChecks(window, view, Web); return; }
        var directory = Array.IndexOf(args, "--kindle-directory");
        if (directory >= 0)
        {
            await KindleChecks.RunAsync(args[directory + 1]);
            return;
        }
        if (args.Contains("--web-spread"))
        {
            await WebSpreadChecks(window, view, Program.SamplePath ?? Program.Fixture("spread-gutter"));
            return;
        }
        if (args.Contains("--bookmark-progress"))
        {
            await BookmarkProgressChecks(window, view, Program.SamplePath);
            return;
        }
        if (args.Contains("--kindle-opening"))
        {
            await KindleOpeningChecks(window, view, Program.SamplePath ?? throw new ArgumentException("--sample"),
                args.Contains("--wide"));
            return;
        }
        if (args.Contains("--kindle"))
        {
            var effect = Array.IndexOf(args, "--effect");
            var style = effect < 0 ? PageTurnStyle.Paper : Enum.Parse<PageTurnStyle>(args[effect + 1], ignoreCase: true);
            await KindleDesktopChecks(window, view, Web, Program.SamplePath ?? throw new ArgumentException("--sample"), style);
            return;
        }
        if(Environment.GetCommandLineArgs().Contains("--paginated-scroll")){await PaginatedScrollChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--continuous-reading")){await ContinuousEpubChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--frame-reuse")){await FrameReuseChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--mac-platform")){await MacPlatformChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--compatibility")){await CompatibilityDesktopChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--turn-frame-resources")){await TurnFrameResourceChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--font-turn-profile")){await FontTurnProfile(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--vertical")){await VerticalChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--windows-snapshot")){await WindowsSnapshotChecks(window,view,Web);return;}
        if(args.Contains("--keyboard-prepare")){await KeyboardPrepareProbe(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--image-boundaries")){await ImageBoundaryChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--feedback-checks")){await FeedbackChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--target-status")){await TargetStatusChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--interaction-lock")){await InteractionChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--native-focus")){await NativeFocusChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--navigation-labels")){await NavigationChecks(window,view);return;}
        if(Environment.GetCommandLineArgs().Contains("--handoff-gate")){await HandoffGateChecks(window,view,Web);return;}
        async Task Wait(Func<Task<bool>> condition,string name){for(var i=0;i<150;i++){try{if(await condition())return;}catch(InvalidOperationException){}await Task.Delay(100);}throw new Exception("Timeout: "+name);}
        if(Environment.GetCommandLineArgs().Contains("--comic-double")){await ComicDoubleChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--comic-prefetch")){await ComicPrefetchChecks(window,view,Web);return;}
        if(args.Contains("--fixed-frame-prefetch")){await FixedFramePrefetchChecks(window,view);return;}
        if(args.Contains("--flow-frame-prefetch")){await FlowFramePrefetchChecks(window,view,Web);return;}
        if(args.Contains("--turn-keys")){await TurnKeyChecks(window,view,Web);return;}
        if (args.Contains("--preview-backspace") || args.Contains("--pdf-backspace")) { await PreviewBackspaceChecks(window, Web); return; }
        if(Environment.GetCommandLineArgs().Contains("--maximized-clicks")){await MaximizedClickChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--paper-chrome")){await PaperChromeChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--image-checks")){await ImageChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--reference-pages")){await ReferencePageChecks(window,view);return;}
        if(Environment.GetCommandLineArgs().Contains("--public-modules")){await PublicModuleChecks(window,view);return;}
        if(Environment.GetCommandLineArgs().Contains("--turn-boundaries")){await TurnBoundaryChecks(window,view);return;}
        if(Environment.GetCommandLineArgs().Contains("--scheduling")){await SchedulingChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--handoff-probe")){await HandoffProbe(window,view);return;}
        if(Environment.GetCommandLineArgs().Contains("--paper-colors")){await PaperColorChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--input-timing")){await InputTimingChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--latency-profile")){await LatencyChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--pointer-checks")){await Open("plain");await PointerChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--portrait-checks")){await PortraitChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--double-sample")){await DoubleSampleChecks(window,view,Web);return;}
        if(Environment.GetCommandLineArgs().Contains("--double-checks")){await DoubleChecks(window,view,Web);return;}
        if(Program.LayoutOnly){await LayoutChecks(window,view,Web);return;}
        if(Program.GlobalPages&&Program.SamplePath is not null){await GlobalSampleChecks(window,view,Web);return;}
        if(Program.FitChapters){await FitChapterChecks(window,view,Web);return;}
        await Open("plain");
        Program.Check(view.Document is not null,"Production EPUB open");
        Program.Check(Web().GetType().Assembly.GetName().Name=="Avalonia.Controls.WebView","Official assembly actually renders");
        Program.Check(await Web().InvokeReadingScript("document.title")=="第二章","Native spine opening");
        Program.Check(await Web().InvokeReadingScript("getComputedStyle(document.getElementById('grid')).display")=="grid","Browser CSS Grid rendering");
        Program.Check(await Web().InvokeReadingScript("String(window.bookScriptRan)")=="undefined"&&await Web().InvokeReadingScript("String(window.bookEventRan)")=="undefined","Native scripts disabled");
        await Wait(async()=>await Web().InvokeReadingScript("document.getElementById('pic').naturalWidth")=="80","image");Program.Check(true,"Native SVG image");
        await Wait(async()=>await Web().InvokeReadingScript("document.fonts.size===1 && Array.from(document.fonts).every(f=>f.status==='loaded')")=="true","font");Program.Check(true,"Embedded font loaded");
        if(OperatingSystem.IsMacOS()||OperatingSystem.IsWindows())
        {
            using(var frame=await MacWebPageSnapshot.CaptureAsync(Web(),default))
            {
                using var bytes=new MemoryStream();frame.Value.Image.Save(bytes);using var pixels=SkiaSharp.SKBitmap.Decode(bytes.ToArray());
                Program.Check(pixels.Width>100&&pixels.Pixels.Distinct().Count()>8,"Native visible snapshot contains rendered pixels");
            }
            MacWebPageSnapshot.SetContentHidden(Web(),true);
            using(var frame=await MacWebPageSnapshot.CaptureAsync(Web(),default))
            {
                using var bytes=new MemoryStream();frame.Value.Image.Save(bytes);using var pixels=SkiaSharp.SKBitmap.Decode(bytes.ToArray());
                Program.Check(pixels.Pixels.Distinct().Count()>8,"Hidden native snapshot retains content");
            }
            MacWebPageSnapshot.SetContentHidden(Web(),false);
            Program.Check(Web().IsVisible&&!MacWebPageSnapshot.IsContentHidden(Web()),"Native snapshot handoff keeps the Avalonia host mounted");
            Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Native snapshot budget released");
        }
        if(Program.SnapshotOnly)return;
        if(Program.GlobalPages){await GlobalPageChecks(window,view,Web);return;}
        if(Program.TurnFixes){await TurnFixChecks(window,view,Web);return;}
        if(Program.PagesOnly){await PageChecks(view,Web);return;}
        OpenTypography(window);
        await Task.Delay(100);
        var popup=TypographyWindow(window);
        Program.Check(popup.IsVisible&&popup.Owner==window,"The shared typography settings window stays above its native reader owner");
        Program.Check(TypographyEditor(popup).FindControl<Grid>("PageMarginRow")!.IsVisible,"Flowable EPUB exposes its page margin in typography");
        TypographyEditor(popup).FindControl<NumericUpDown>("PageMarginChoice")!.Value=48;
        await Wait(async()=>await Web().InvokeReadingScript("window.__lazycatPages.margin()===48 && getComputedStyle(document.body).marginLeft==='48px'")=="true","EPUB margin");
        Program.Check(view.Appearance.PageMargin==48,"Shared margin value reaches the native pagination layout");
        view.SetAppearance(view.Appearance with{PageMargin=24});
        TypographyEditor(popup).FindControl<NumericUpDown>("SizeChoice")!.Value=24;
        await Wait(async()=>await Web().InvokeReadingScript("getComputedStyle(document.getElementById('p60')).fontSize")=="24px","Aa panel");
        Program.Check(true,"Settings typography changes official DOM");popup.Close();
        await Web().InvokeReadingScript("document.getElementById('next').click();true");
        await Wait(async()=>await Web().InvokeReadingScript("document.title")=="第一章"&&view.ChapterIndex==1,"in-book link");
        Program.Check(true,"Actual book link updates shared chapter state");
        await view.NavigateTargetAsync("EPUB/Text/第一章.xhtml#target");
        Program.Check(await Web().InvokeReadingScript("document.title")=="第一章","Existing contents target uses official view");
        Program.Check(double.Parse((await Web().InvokeReadingScript("scrollX"))!,System.Globalization.CultureInfo.InvariantCulture)>100,"Contents fragment scroll");
        await view.NavigateAsync(0);
        await Wait(async()=>await Web().InvokeReadingScript("window.__lazycat.ready()")=="true","layout settled");
        var captured=await Web().InvokeReadingScript("window.__lazycatPages.show(5);JSON.stringify(window.__lazycat.capture())");
        using var nativePoint=System.Text.Json.JsonDocument.Parse(captured!);
        var dom=nativePoint.RootElement.GetProperty("dom").GetString();
        await Wait(()=>Task.FromResult(view.CapturePosition()?.ChapterPath==view.Document!.Spine[0]&&view.CapturePosition()?.DomPath==dom),"DOM position");
        var position=view.CapturePosition()!;Program.Check(position.DomPath is not null,"DOM position captured");
        view.SetAppearance(view.Appearance with{Size=26,Font="Arial"});
        await Wait(async()=>await Web().InvokeReadingScript("getComputedStyle(document.getElementById('p60')).fontSize")=="26px","appearance");Program.Check(true,"Existing appearance changes native body font size");
        await view.NavigateAsync(1);await view.RestorePositionAsync(position);
        Console.WriteLine("RESTORED "+view.CapturePosition()+" page="+view.PageIndex);
        Program.Check(view.ChapterIndex==0&&double.Parse((await Web().InvokeReadingScript("scrollX"))!,System.Globalization.CultureInfo.InvariantCulture)>100,"DOM restore across chapters");
        await Web().InvokeReadingScript("document.getElementById('remote').click();true");await Task.Delay(200);
        Program.Check(await Web().InvokeReadingScript("document.title")=="第二章","External navigation blocked");
        await(Task)typeof(MainWindow).GetMethod("RefreshCurrentDirectory",flags)!.Invoke(window,null)!;
        Program.Check(view.Document is not null&&Web().GetType().Assembly.GetName().Name=="Avalonia.Controls.WebView","Refresh uses native renderer");
        await Web().InvokeReadingScript("invokeCSharpAction(JSON.stringify({kind:'command',command:'exit'}));true");await Task.Delay(200);
        Program.Check(view.Document is null&&view.GetVisualDescendants().OfType<NativeWebView>().Count()==0,"Exit removes native view");
        Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-native-estimate")==0,"Native estimate released");
        await Open("drm");
        var fallback = window.FindControl<Image>("PageImage")!;
        await Wait(() => Task.FromResult(FilePlaceholderPages.FileName(fallback.Source as Avalonia.Media.Imaging.Bitmap) == "drm.epub"), "DRM file type icon");
        Program.Check(view.Document is null && !window.OwnedWindows.Any()
            && ContentDisplayIssues.Get(ContentLocation.Local(Path.Combine(Program.Root, "drm.epub")), ContentDisplayScope.Reading)?.Contains("DRM") == true,
            "DRM refuses opening and shows the shared type icon with the reason available in file properties");
        await Open("font");
        await Wait(async()=>await Web().InvokeReadingScript("document.fonts.size===1 && Array.from(document.fonts).every(f=>f.status==='loaded')")=="true","obfuscated font");
        Program.Check(true,"IDPF obfuscated font actually renders in official engine");
        await Open("plain");Program.Check(view.Document is not null,"Native view recreated after exit");
    }
    private static async Task GlobalSampleChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        var source=Program.SamplePath!;var hash=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source));
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,[source])!;
        async Task Count(){for(var i=0;i<1500;i++){if(view.TotalPages is >0)return;if(view.BookPageCountError is { } error)throw new Exception(error);await Task.Delay(40);}throw new Exception("Sample count timeout");}
        await Count();var total=view.TotalPages;var sum=0;
        Console.WriteLine("SAMPLE_TOTAL "+total);
        for(var chapter=0;chapter<view.Document!.Spine.Count;chapter++)
        {
            await view.NavigateAsync(chapter);
            for(var i=0;i<500&&await Web().InvokeReadingScript("window.__lazycatPages.state().settled")!="true";i++)await Task.Delay(30);
            await Web().InvokeReadingScript("window.__lazycatPages.layout();true");await Task.Delay(20);
            Program.Check(view.CurrentBookPage==sum+1,"Sample global chapter prefix matches actual rendering "+chapter);
            sum+=view.PageCount;
            Console.WriteLine($"SAMPLE_COUNT chapter={chapter} count={view.PageCount} sum={sum} total={view.TotalPages}");
        }
        Console.WriteLine($"SAMPLE_SUM initial={total} actual={sum} final={view.TotalPages}");
        Program.Check(sum==total&&view.TotalPages==total,"Sample total stays equal to all fully rendered chapters");
        await view.JumpBookPageAsync(total!.Value-1);Program.Check(view.CurrentBookPage==total&&view.PageIndex==view.PageCount-1,"Sample global jump reaches the real final page");
        var chapterText=view.Document.Spine.Select((name,index)=>(name,index)).First(x=>x.name.EndsWith("/chapter1.xhtml"));
        await view.NavigateAsync(chapterText.index);await view.JumpPageAsync(Math.Min(3,view.PageCount-1));
        var before=await Web().InvokeReadingScript("JSON.stringify(window.__lazycat.capture())");
        using var p=System.Text.Json.JsonDocument.Parse(before!);var dom=p.RootElement.GetProperty("dom").GetString();var character=p.RootElement.GetProperty("character").GetInt32();
        foreach(var height in new[]{700d,900d,600d})
        {
            view.Height=height;await Task.Delay(250);
            Program.Check(await Web().InvokeReadingScript("(()=>{const p=window.__lazycat.capture();return p.dom==="+System.Text.Json.JsonSerializer.Serialize(dom)+"&&p.character==="+character+"})()")=="true","Sample first character stays fixed after resize "+height);
        }
        await Count();Program.Check(view.TotalPages is >0,"Sample whole-book count is rebuilt for the resized paper");
        Program.Check(hash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source))),"Sample global pagination leaves the source unchanged");
    }
    private static async Task GlobalPageChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        var reader=window.FindControl<Grid>("ReaderArea")!;
        Program.Check(reader.Bounds.Width>=1279&&reader.Bounds.Height>=719,"EPUB uses the global minimum reading area, shared with TXT and paged documents");
        async Task Wait(Func<Task<bool>> check,string name){for(var i=0;i<500;i++){if(await check())return;if(view.BookPageCountError is { } error)throw new Exception(error);await Task.Delay(40);}throw new Exception("Global timeout: "+name);}
        await Wait(()=>Task.FromResult(view.TotalPages is >0),"book count");
        var firstCount=view.PageCount;await view.NavigateAsync(1);var secondCount=view.PageCount;
        Program.Check(view.TotalPages==firstCount+secondCount,"Whole-book total equals actual chapter page counts");
        Program.Check(window.FindControl<TextBlock>("PageNumberText")!.Text!.Contains("章节")==false,"Footer displays total pages without chapters");
        window.FindControl<TextBox>("PageJumpInput")!.Text=(firstCount+3).ToString();
        window.FindControl<Button>("PageJumpButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Wait(()=>Task.FromResult(view.ChapterIndex==1&&view.PageIndex==2),"numeric whole-book jump");
        Program.Check(view.CurrentBookPage==firstCount+3,"Real footer numeric page jump crosses chapters correctly");
        await view.JumpBookPageAsync(view.TotalPages!.Value-1);Program.Check(view.PageIndex==view.PageCount-1,"Whole-book final-page jump lands on the final leaf");
        await view.JumpPageAsync(3);
        var point=await Web().InvokeReadingScript("JSON.stringify(window.__lazycat.capture())");
        using var original=System.Text.Json.JsonDocument.Parse(point!);var dom=original.RootElement.GetProperty("dom").GetString();var character=original.RootElement.GetProperty("character").GetInt32();
        string Same()=>"(()=>{const p=window.__lazycat.capture();return p.dom==="+System.Text.Json.JsonSerializer.Serialize(dom)+"&&p.character==="+character+"})()";
        var oldHeight=await Web().InvokeReadingScript("innerHeight");
        view.Width=850;view.Height=570;await Task.Delay(150);await Wait(async()=>await Web().InvokeReadingScript("innerHeight!=="+oldHeight+"&&"+Same())=="true","first character after resize");
        Program.Check(true,"Resize keeps the same first visible text character, not only its chapter");
        view.SetAppearance(view.Appearance with{Size=26,PageMargin=48,Font="Arial",Background="#E4EDDF"});
        await Task.Delay(150);await Wait(async()=>await Web().InvokeReadingScript("getComputedStyle(document.getElementById('p60')).fontSize==='26px'&&window.__lazycatPages.margin()===48&&"+Same())=="true","first character after Aa");
        Program.Check(true,"Font and margin changes keep the same first visible character");
        Program.Check(view.GetVisualDescendants().OfType<Grid>().Single(x=>x.Name=="EpubPaper").Children.Count==3&&await Web().InvokeReadingScript("document.querySelectorAll('#lazycat-reader-appearance').length===1")=="true","Changing paper color updates existing surfaces without adding a persistent color layer");
        await Wait(()=>Task.FromResult(view.TotalPages is >0),"recount");
        var sameTotal=view.TotalPages;var sameChapterCount=view.PageCount;
        view.SetAppearance(view.Appearance with{Background="#F5EBD8"});await Task.Delay(150);
        Program.Check(view.TotalPages==sameTotal&&view.PageCount==sameChapterCount&&!view.IsCountingBookPages&&await Web().InvokeReadingScript(Same())=="true","Color-only changes leave the first character, layout and completed page counts intact");
        view.SetAppearance(view.Appearance with{Background="#E4EDDF"});await Task.Delay(100);
        var effect=view.GetVisualDescendants().OfType<PageTurnOverlay>().Single();var turn=view.TurnAsync(1);
        if(OperatingSystem.IsMacOS()||OperatingSystem.IsWindows())
        {
        await Wait(()=>Task.FromResult(effect.IsVisible&&effect.Progress>.1&&effect.Progress<.9),"green turn");
        foreach(var frame in new[]{effect.CurrentLeft.Image!,effect.IncomingLeft!})
        {
            using var stream=new MemoryStream();((Avalonia.Media.Imaging.Bitmap)frame).Save(stream);using var pixels=SkiaSharp.SKBitmap.Decode(stream.ToArray());var color=pixels.GetPixel(2,2);
            Program.Check(color.Alpha==255&&color.Red==228&&color.Green==237&&color.Blue==223,"Turn snapshot is opaque paper green instead of transparent or white");
        }
        Program.Check(((Avalonia.Media.SolidColorBrush)effect.PageBackground).Color==Avalonia.Media.Color.Parse("#E4EDDF"),"Animation background follows the actual paper color");
        }
        await turn;
        if(OperatingSystem.IsWindows())Program.Check(!effect.IsVisible&&!view.IsNativeContentHidden&&await Web().InvokeReadingScript("window.__lazycat.paperColor()") == "#e4eddf",
            "Windows direct turn keeps the native page visible with its selected paper color");
        var margin=view.Appearance.PageMargin;
        using(var pressure=ResourceBudget.Shared.Reserve("global-count-test",ResourceBudget.Shared.Limit-ResourceBudget.Shared.Used))
        {
            view.SetAppearance(view.Appearance with{PageMargin=margin+1});
            for(var i=0;i<100&&view.BookPageCountError is null;i++)await Task.Delay(20);
            Program.Check(view.BookPageCountError is not null&&!view.IsCountingBookPages&&view.TotalPages is null,"Counter budget refusal reports failure instead of publishing an estimate or looping");
        }
        view.SetAppearance(view.Appearance with{PageMargin=margin});await Wait(()=>Task.FromResult(view.TotalPages is >0),"retry after budget pressure");
        Program.Check(view.BookPageCountError is null,"A new layout request recovers whole-book counting after budget pressure");
        view.Clear();await Task.Delay(100);Program.Check(view.TotalPages is null&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-counter-native-estimate")==0&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-page-index")==0,"Closing cancels the counter and releases its native estimate and page index");
    }
    private static async Task FitChapterChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        var source=Program.SamplePath!;
        var hash=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source));
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,[source])!;
        await view.NavigateAsync(5);
        for(var i=0;i<view.PageCount;i++)
        {
            await view.JumpPageAsync(i);
            Console.WriteLine("IMAGES "+await Web().InvokeReadingScript("JSON.stringify(Array.from(document.images).map(i=>({rect:i.getBoundingClientRect().toJSON(),natural:[i.naturalWidth,i.naturalHeight],width:innerWidth,height:innerHeight})))"));
        }
        Program.Check(view.PageCount==1,"Screenshot illustration fits one column without fragments");
        Program.Check(await Web().InvokeReadingScript("Array.from(document.images).every(i=>{const r=i.getBoundingClientRect();return r.left>=-.5&&r.right<=innerWidth+.5&&r.top>=-.5&&r.bottom<=innerHeight+.5&&Math.abs(r.width/r.height-i.naturalWidth/i.naturalHeight)<.002})")=="true","Large illustration fits the paper with its original aspect ratio");
        using(var frame=await MacWebPageSnapshot.CaptureAsync(Web(),default))frame.Value.Image.Save(Path.Combine(Directory.GetCurrentDirectory(),"work/epub-fit-chapters-2026-11-03/fit.png"));
        foreach(var height in new[]{1100d,850d})
        {
            window.Height=height;await Task.Delay(150);
            Program.Check(view.PageCount==1&&await Web().InvokeReadingScript("Array.from(document.images).every(i=>{const r=i.getBoundingClientRect();return r.left>=-.5&&r.right<=innerWidth+.5&&r.bottom<=innerHeight+.5&&Math.abs(r.width/r.height-i.naturalWidth/i.naturalHeight)<.002})")=="true","Illustration refits after window height changes "+height);
        }
        for(var chapter=6;chapter<10;chapter++)
        {
            await view.NavigateAsync(chapter);
            Program.Check(view.PageCount==1&&await Web().InvokeReadingScript("Array.from(document.images).every(i=>i.getBoundingClientRect().right<=innerWidth+.5 && i.getBoundingClientRect().bottom<=innerHeight+.5)")=="true","Other illustration chapter fits without overflow "+chapter);
        }
        await view.NavigateAsync(5);
        await view.JumpPageAsync(view.PageCount-1);
        var watch=System.Diagnostics.Stopwatch.StartNew();await view.TurnAsync(1);Console.WriteLine("CROSS_FORWARD "+watch.ElapsedMilliseconds);
        Program.Check(watch.ElapsedMilliseconds<3000&&view.ChapterIndex==6,"Cross-chapter next avoids the eight-second stall");
        watch.Restart();await view.TurnAsync(-1);Console.WriteLine("CROSS_BACK "+watch.ElapsedMilliseconds);
        Program.Check(watch.ElapsedMilliseconds<3000&&view.ChapterIndex==5,"Cross-chapter previous avoids the eight-second stall");
        Program.Check(hash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source))),"Fit and chapter navigation never rewrite the source EPUB");
    }
    private static async Task LayoutChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        window.Width=1585;window.Height=1525;
        var source=Program.SamplePath??Path.Combine(Program.Root,"plain.epub");
        var originalHash=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source));
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,[source])!;
        var chapter=view.Document!.Spine.Select((name,index)=>(name,index)).FirstOrDefault(x=>x.name.EndsWith("/chapter1.xhtml"));
        if(chapter.name is not null)await view.NavigateAsync(chapter.index);
        view.SetAppearance(new TextAppearanceSettings(Font:"FZYingBiKaiShu-S15",Size:18,LetterSpacing:3,LineSpacing:1.4m,Background:"#E4EDDF"));
        await Task.Delay(200);
        for(var i=0;i<view.PageCount;i++)
        {
            await view.JumpPageAsync(i);await Task.Delay(60);
            Console.WriteLine("LAYOUT "+await Web().InvokeReadingScript("JSON.stringify({page:window.__lazycatPages.state(),scroll:scrollX,width:innerWidth,client:document.documentElement.clientWidth,body:document.body.getBoundingClientRect().toJSON(),columns:getComputedStyle(document.body).columnWidth,gap:getComputedStyle(document.body).columnGap})"));
            Program.Check(await Web().InvokeReadingScript("Math.abs(scrollX-window.__lazycatPages.state().index*innerWidth)<2")=="true","Actual sample stays aligned to a whole page "+i);
        }
        await view.JumpPageAsync(3);
        await Web().InvokeReadingScript("scrollTo(scrollX+17,0);true");
        await Task.Delay(100);
        Console.WriteLine("OFFSET "+await Web().InvokeReadingScript("JSON.stringify({scroll:scrollX,width:innerWidth,index:window.__lazycatPages.state().index})"));
        using(var frame=await MacWebPageSnapshot.CaptureAsync(Web(),default))
        {
            var output=Path.Combine(Directory.GetCurrentDirectory(),"work/epub-css-layout-2026-11-03/layout.png");
            if(Directory.Exists(Path.GetDirectoryName(output)))frame.Value.Image.Save(output);
        }
        Program.Check(await Web().InvokeReadingScript("Math.abs(scrollX-window.__lazycatPages.state().index*innerWidth)<2")=="true","Browser auto-scroll cannot leave partial neighbouring columns visible");
        Program.Check(await Web().InvokeReadingScript("document.querySelectorAll('[data-lazycat-image-unit],[data-lazycat-paged-image]').length===0")=="true","Source image elements have no forced-page wrappers or sizing markers");
        if(await Web().InvokeReadingScript("!!document.querySelector('img.w10')")=="true")
        {
            Program.Check(await Web().InvokeReadingScript("(()=>{const i=document.querySelector('img.w10'),s=getComputedStyle(i);return i.parentElement.localName==='a'&&Math.abs(parseFloat(s.width)-parseFloat(s.fontSize))<.5})()")=="true","Actual book footnote image keeps its one-em width and link parent");
            await Web().InvokeReadingScript("document.querySelector('a.duokan-footnote').click();true");
            const string located="(()=>{const t=document.getElementById(decodeURIComponent(location.hash.slice(1)));return !!t && window.__lazycatPages.state().index===window.__lazycatPages.pageFor(t) && Math.abs(scrollX-window.__lazycatPages.state().index*innerWidth)<2})()";
            for(var i=0;i<100&&await Web().InvokeReadingScript(located)!="true";i++)await Task.Delay(20);
            Console.WriteLine("FOOTNOTE "+await Web().InvokeReadingScript("JSON.stringify({url:location.href,href:document.querySelector('a.duokan-footnote').href,target:!!document.getElementById('footnote1'),page:window.__lazycatPages.state(),targetPage:window.__lazycatPages.pageFor(document.getElementById('footnote1')),scroll:scrollX,width:innerWidth})"));
            Program.Check(await Web().InvokeReadingScript(located)=="true","Actual footnote link still navigates to its target page with alignment enabled");
            await view.JumpPageAsync(3);await Web().InvokeReadingScript("document.querySelector('a.duokan-footnote').click();true");await Task.Delay(100);
            Program.Check(await Web().InvokeReadingScript(located)=="true","Repeated clicks on the same fragment still navigate after paging away");
        }
        if(await Web().InvokeReadingScript("!!document.querySelector('.duokan-image-single img')")=="true")
        {
            var imagePage=int.Parse((await Web().InvokeReadingScript("window.__lazycatPages.pageFor(document.querySelector('.duokan-image-single img'))"))!);
            await view.JumpPageAsync(imagePage);await Task.Delay(100);
            Console.WriteLine("SOURCE_IMAGES "+await Web().InvokeReadingScript("JSON.stringify(Array.from(document.images).map(i=>({class:i.className,parent:i.parentElement.className,display:getComputedStyle(i).display,width:getComputedStyle(i).width,height:getComputedStyle(i).height,natural:[i.naturalWidth,i.naturalHeight],align:getComputedStyle(i.parentElement).textAlign,bleed:getComputedStyle(i.parentElement).getPropertyValue('duokan-bleed')})))"));
            using var frame=await MacWebPageSnapshot.CaptureAsync(Web(),default);
            var output=Path.Combine(Directory.GetCurrentDirectory(),"work/epub-css-layout-2026-11-03/source-image-css.png");
            if(Directory.Exists(Path.GetDirectoryName(output)))frame.Value.Image.Save(output);
            Program.Check(getDimension(frame.Value.Image)<=2048,"Large-window native snapshots remain inside the pixel limit");
        }
        await view.JumpPageAsync(3);var position=view.CapturePosition()!;
        foreach(var size in new[]{(Width:1250d,Height:1000d),(Width:1585d,Height:1525d)})
        {
            window.Width=size.Width;window.Height=size.Height;await Task.Delay(150);
            Program.Check(await Web().InvokeReadingScript("Math.abs(scrollX-window.__lazycatPages.state().index*innerWidth)<2")=="true","Actual book realignment after paper resize "+size.Height);
        }
        view.SetAppearance(new TextAppearanceSettings(),false);await Task.Delay(100);await view.RestorePositionAsync(position);await Task.Delay(100);
        Program.Check(await Web().InvokeReadingScript("Math.abs(scrollX-window.__lazycatPages.state().index*innerWidth)<2")=="true","Source style reset and DOM restoration keep full-page alignment");
        Program.Check(originalHash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source))),"Actual source EPUB remains unchanged after CSS comparison");
        static double getDimension(Avalonia.Media.Imaging.Bitmap bitmap)=>Math.Max(bitmap.PixelSize.Width,bitmap.PixelSize.Height);
    }
    private static async Task TurnFixChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        var paper=view.GetVisualDescendants().OfType<Grid>().Single(x=>x.Name=="EpubPaper");
        var area=view.GetVisualDescendants().OfType<Grid>().Single(x=>x.Name=="EpubPaperArea");
        var expected=ReadingZoom.Calculate(ReadingZoomMode.FitWindow,new ReadingImageSize(210,297),default,area.Bounds.Width-16,area.Bounds.Height-16);
        Program.Check(Math.Abs(paper.Bounds.Width-expected.FirstWidth)<1&&Math.Abs(paper.Bounds.Height-expected.FirstHeight)<1,"EPUB uses the TXT paper ratio and fit calculation");
        Program.Check(paper.Bounds.Left>8&&paper.Bounds.Top>=7&&Math.Abs(Web().Bounds.Width-paper.Bounds.Width)<1,"Native text stays inside the centered paper with outside margins");
        await view.JumpPageAsync(0);
        // A resource can finish loading between scrolling to a target and capturing it.
        await Web().InvokeReadingScript("window.__lazycatPages.show(5);document.getElementById('pic').dispatchEvent(new Event('load'));true");
        await Task.Delay(150);
        Program.Check(await Web().InvokeReadingScript("window.__lazycatPages.state().index===5 && Math.abs(scrollX-5*innerWidth)<2")=="true","Late image reflow never restores the previous page");
        var effect=view.GetVisualDescendants().OfType<PageTurnOverlay>().Single();
        async Task Wait(Func<bool> condition){for(var i=0;i<300;i++){if(condition())return;await Task.Delay(10);}throw new Exception("Turn-fix condition timeout");}
        byte[] Pixels(Avalonia.Media.IImage image){using var output=new MemoryStream();((Avalonia.Media.Imaging.Bitmap)image).Save(output);return System.Security.Cryptography.SHA256.HashData(output.ToArray());}
        var turn=view.TurnAsync(1);
        await Wait(()=>effect.IsVisible&&effect.Progress>.1&&effect.Progress<.9);
        Program.Check(!Pixels(effect.CurrentLeft.Image!).SequenceEqual(Pixels(effect.IncomingLeft!)),"Target snapshot contains a different rendered page");
        Program.Check(effect.IncomingLeftBounds.Size==Web().Bounds.Size,"Animation bounds match the native paper exactly");
        using(var preview=new Avalonia.Media.Imaging.RenderTargetBitmap(PixelSize.FromSize(view.Bounds.Size,1)))
        {
            preview.Render(view);var output=Path.Combine(Directory.GetCurrentDirectory(),"work/epub-turn-fix-2026-11-03/paper-turn.png");
            if(Directory.Exists(Path.GetDirectoryName(output)))preview.Save(output);
        }
        await turn;await Task.Delay(100);
        Program.Check(view.PageIndex==6&&await Web().InvokeReadingScript("Math.abs(scrollX-6*innerWidth)<2")=="true","Animated page stays committed after native view is revealed");
        Program.Check(await Web().InvokeReadingScript("window.__lazycatRevealReady")=="true","Native target completes its browser paint frames before becoming opaque");
        for(var i=0;i<6;i++)
        {
            var direction=i%3==1?-1:1;var target=view.PageIndex+direction;
            await Web().InvokeReadingScript("setTimeout(()=>document.getElementById('pic').dispatchEvent(new Event('load')),50);true");
            await view.TurnAsync(direction);await Task.Delay(100);
            Program.Check(view.PageIndex==target&&await Web().InvokeReadingScript($"window.__lazycatPages.state().index==={target} && Math.abs(scrollX-{target}*innerWidth)<2")=="true","Repeated animated command commits content and page number "+i);
        }
        var start=view.PageIndex;var first=view.TurnAsync(1);var second=view.TurnAsync(1);var third=view.TurnAsync(1);await Task.WhenAll(first,second,third);
        Program.Check(view.PageIndex==start+3,"Rapid commands merge without losing requested pages");
        start=view.PageIndex;first=view.TurnAsync(1);second=view.TurnAsync(-1);await Task.WhenAll(first,second);
        Program.Check(view.PageIndex==start&&!effect.IsVisible,"Opposing queued commands do not animate an unchanged page");
        start=view.PageIndex;first=view.TurnAsync(1);await Wait(()=>effect.IsVisible&&effect.Progress>.1);
        second=view.TurnAsync(1);
        Program.Check(effect.IsVisible&&Web().IsVisible&&view.IsNativeContentHidden,"Repeated arrow input keeps the current animation covered instead of revealing native content");
        await Task.WhenAll(first,second);
        Program.Check(view.PageIndex==start+2&&Web().IsVisible&&!view.IsNativeContentHidden&&!effect.IsVisible&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Queued arrow turns finish at the correct visible native page without retained frames");
        first=view.TurnAsync(1);await Wait(()=>effect.IsVisible&&effect.Progress>.1);
        view.Width=800;view.Height=500;await first;await Task.Delay(150);
        Program.Check(!effect.IsVisible&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Paper resize cancels animation and releases old-sized frames");
        expected=ReadingZoom.Calculate(ReadingZoomMode.FitWindow,new ReadingImageSize(210,297),default,area.Bounds.Width-16,area.Bounds.Height-16);
        Program.Check(Math.Abs(Web().Bounds.Width-expected.FirstWidth)<1&&Math.Abs(Web().Bounds.Height-expected.FirstHeight)<1,"Resized native viewport follows the same fitted paper boundary");
        view.ClearValue(Control.WidthProperty);view.ClearValue(Control.HeightProperty);await Task.Delay(150);
        var missing=Program.Fixture("missing-image");
        using(var zip=ZipFile.Open(missing,ZipArchiveMode.Update))
        {
            zip.GetEntry("EPUB/Text/second.xhtml")!.Delete();
            using var text=new StreamWriter(zip.CreateEntry("EPUB/Text/second.xhtml").Open());
            text.Write("<html xmlns='http://www.w3.org/1999/xhtml'><body><p>Before missing image.</p><div style='break-before:column;break-after:column'><img id='missing' src='../not-found.png'/></div><p>After missing image.</p></body></html>");
        }
        await view.OpenAsync(await EpubDocument.OpenAsync(missing,default),default);
        var watch=System.Diagnostics.Stopwatch.StartNew();await view.TurnAsync(1);watch.Stop();
        Program.Check(view.ChapterIndex==0&&view.PageIndex==1&&watch.ElapsedMilliseconds<3000,"Already failed image does not impose an eight-second page wait");
        await view.TurnAsync(1);
        Program.Check(view.ChapterIndex==0&&view.PageIndex==2&&!view.IsTurning,"Reading continues with the authored missing-image layout");
    }
    private static async Task PageChecks(EpubReaderView view,Func<NativeWebView> Web)
    {
        async Task Wait(Func<Task<bool>> check){for(var i=0;i<150;i++){if(await check())return;await Task.Delay(50);}throw new Exception("Page condition timeout");}
        await Wait(async()=>await Web().InvokeReadingScript("window.__lazycatPages.state().count>3")=="true");
        Console.WriteLine("PAGES "+await Web().InvokeReadingScript("JSON.stringify(window.__lazycatPages.state())"));
        Program.Check(view.PageCount>3,"Native chapter has real pages");
        Program.Check(await Web().InvokeReadingScript("scrollY")=="0","Single page has no vertical scroll");
        var imagePage=int.Parse((await Web().InvokeReadingScript("window.__lazycatPages.pageFor(document.getElementById('pic'))"))!);
        await view.JumpPageAsync(imagePage);
        Program.Check(await Web().InvokeReadingScript("window.__lazycatPages.currentImage()===null && !document.querySelector('[data-lazycat-image-unit]')")=="true","Image isolation is disabled in the current comparison mode");
        Console.WriteLine("IMAGE "+await Web().InvokeReadingScript("JSON.stringify({image:document.getElementById('pic').getBoundingClientRect().toJSON(),before:document.getElementById('grid').getBoundingClientRect().toJSON(),after:document.getElementById('p0').getBoundingClientRect().toJSON(),state:window.__lazycatPages.state()})"));
        Program.Check(await Web().InvokeReadingScript("window.__lazycatPages.pageFor(document.getElementById('grid'))===window.__lazycatPages.pageFor(document.getElementById('pic')) && window.__lazycatPages.pageFor(document.getElementById('p0'))===window.__lazycatPages.pageFor(document.getElementById('pic'))")=="true","Small source image remains in normal text flow");
        await view.JumpPageAsync(0);
        var turn=view.TurnAsync(1);
        var effect=view.GetVisualDescendants().OfType<PageTurnOverlay>().Single();
        if(OperatingSystem.IsMacOS()||OperatingSystem.IsWindows())
        {
        await Wait(()=>Task.FromResult(view.IsTurning));
        await Wait(()=>Task.FromResult(effect.IsVisible&&effect.Progress>.1&&effect.Progress<.9));
        Program.Check(effect.CurrentLeft.Image is not null&&effect.IncomingLeft is not null,"Shared paper overlay has both prepared frames");
        using(var preview=new Avalonia.Media.Imaging.RenderTargetBitmap(Avalonia.PixelSize.FromSize(view.Bounds.Size,1)))
        {
            preview.Render(view);
            var output=Path.Combine(Directory.GetCurrentDirectory(),"work/epub-pages-2026-11-03/turn-preview.png");
            if(Directory.Exists(Path.GetDirectoryName(output)))preview.Save(output);
        }
        }
        await turn;
        if(OperatingSystem.IsWindows())Program.Check(!effect.IsVisible&&!view.IsNativeContentHidden,"Completed Windows animation restores the native document and removes the overlay");
        Program.Check(view.PageIndex==1,"Animated next turns a page, not a chapter");
        Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Animated frames released");
        await view.TurnAsync(-1);Program.Check(view.PageIndex==0,"Animated previous returns to previous page");
        await view.JumpPageAsync(view.PageCount-1);await view.TurnAsync(1);Program.Check(view.ChapterIndex==1&&view.PageIndex==0,"Forward crosses chapter boundary");
        await view.TurnAsync(-1);Program.Check(view.ChapterIndex==0&&view.PageIndex==view.PageCount-1,"Backward crosses to preceding chapter last page");
        view.TurnAnimationEnabled=false;await view.JumpPageAsync(0);await view.TurnAsync(1);
        Program.Check(view.PageIndex==1&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Disabled animation changes page without snapshots");
        view.TurnAnimationEnabled=OperatingSystem.IsMacOS()||OperatingSystem.IsWindows();await view.JumpPageAsync(0);
        var first=view.TurnAsync(1);var second=view.TurnAsync(1);await Task.WhenAll(first,second);
        Program.Check(view.PageIndex==2,"Rapid input retains requested page count");
        await view.JumpPageAsync(0);
        using(var occupied=ResourceBudget.Shared.Reserve("page-test-pressure",ResourceBudget.Shared.Limit-ResourceBudget.Shared.Used))
        {
            await view.TurnAsync(1);
            Program.Check(view.PageIndex==1&&!view.IsTurning&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Snapshot budget refusal still commits the requested page");
        }
        var mixed=Program.Fixture("mixed");
        using(var zip=ZipFile.Open(mixed,ZipArchiveMode.Update))
        {
            zip.GetEntry("EPUB/Text/second.xhtml")!.Delete();
            using(var text=new StreamWriter(zip.CreateEntry("EPUB/Text/second.xhtml").Open()))text.Write("<html xmlns='http://www.w3.org/1999/xhtml'><head><style>p{font-size:18px}#tall{width:20px;height:100px;display:inline}#wide{width:160px;height:32px;float:right}#adjacent{width:1em;height:auto}picture{display:inline-block}#source-break{break-before:column}</style></head><body><p id='mixed'>Before image<span>nested text<img id='tall' src='../tall.svg'/>after nested</span>after image</p><p><img id='wide' src='../wide.svg'/>Float text.</p><p><picture><img id='adjacent' src='../image.svg'/></picture>Inline note.</p><p id='end'>Final text.</p><p id='source-break'>Authored page break.</p></body></html>");
            foreach(var (name,width,height) in new[]{("tall.svg",800,4000),("wide.svg",4000,800)})
            {using var text=new StreamWriter(zip.CreateEntry("EPUB/"+name).Open());text.Write($"<svg xmlns='http://www.w3.org/2000/svg' width='{width}' height='{height}'><rect width='{width}' height='{height}' fill='purple'/></svg>");}
        }
        var originalHash=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(mixed));
        await view.OpenAsync(await EpubDocument.OpenAsync(mixed,default),default);
        foreach(var id in new[]{"tall","wide","adjacent"})
        {
            var page=int.Parse((await Web().InvokeReadingScript("window.__lazycatPages.pageFor(document.getElementById('"+id+"'))"))!);
            await view.JumpPageAsync(page);
            await Wait(async()=>await Web().InvokeReadingScript("document.getElementById('"+id+"').complete && document.getElementById('"+id+"').naturalWidth>0")=="true");
        }
        await Task.Delay(100);
        Console.WriteLine("MIXED "+await Web().InvokeReadingScript("JSON.stringify(Array.from(document.images).map(i=>({id:i.id,page:window.__lazycatPages.pageFor(i),rect:i.getBoundingClientRect().toJSON()})))"));
        Program.Check(await Web().InvokeReadingScript("getComputedStyle(document.getElementById('tall')).height==='100px' && document.querySelector('#mixed>span>#tall')!==null")=="true","Authored inline image size and original mixed DOM are preserved");
        Program.Check(await Web().InvokeReadingScript("getComputedStyle(document.getElementById('wide')).width==='160px' && getComputedStyle(document.getElementById('wide')).cssFloat==='right'")=="true","Authored width and floated image layout are preserved");
        Program.Check(await Web().InvokeReadingScript("getComputedStyle(document.getElementById('adjacent')).width==='18px' && getComputedStyle(document.querySelector('picture')).display==='inline-block'")=="true","Footnote-scale image and publisher picture container style survive");
        Program.Check(await Web().InvokeReadingScript("window.__lazycatPages.pageFor(document.getElementById('source-break'))>window.__lazycatPages.pageFor(document.getElementById('end'))")=="true","Publisher CSS page break remains effective");
        var interrupted=view.TurnAsync(1);view.Clear();await interrupted;
        Program.Check(view.Document is null&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Leaving during a turn cancels frames and releases snapshots");
        Program.Check(originalHash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(mixed))),"Image page adaptation never rewrites source EPUB");
        var single=Program.Fixture("single-image");
        using(var zip=ZipFile.Open(single,ZipArchiveMode.Update))
        {
            zip.GetEntry("EPUB/Text/second.xhtml")!.Delete();
            using var text=new StreamWriter(zip.CreateEntry("EPUB/Text/second.xhtml").Open());
            text.Write("<html xmlns='http://www.w3.org/1999/xhtml'><body><p><img id='single' src='../image.svg'/></p></body></html>");
        }
        await view.OpenAsync(await EpubDocument.OpenAsync(single,default),default);
        Program.Check(view.PageCount==1,"Image-only source chapter has no added empty leaves");

    }

}
