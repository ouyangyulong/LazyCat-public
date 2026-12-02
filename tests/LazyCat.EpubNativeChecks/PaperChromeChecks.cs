using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task PaperChromeChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        async Task Wait(Func<bool> done){for(var i=0;i<3000;i++){if(done())return;await Task.Delay(10);}throw new Exception("Paper chrome timeout: "+view.BookPageCountError);}
        async Task Flush()
        {
            await (Task)typeof(EpubReaderView).GetField("layoutTransition",flags)!.GetValue(view)!;
            await Wait(()=>view.TotalPages is not null&&!view.IsCountingBookPages);
            await (Task)typeof(EpubReaderView).GetMethod("RefreshPaperNumbersAsync",flags)!.Invoke(view,null)!;
        }
        async Task Open(string file)
        {
            await Wait(()=>view.Interaction.CanLeave);
            await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[file])!;
            await view.WaitForLayoutAsync();await view.SetWideAsync(false);await Flush();
            if(view.Document?.Path!=file)throw new Exception("Paper fixture source switch was not accepted");
        }
        async Task Check(string script,string name)=>Program.Check(await Web().InvokeReadingScript("Boolean("+script+")")=="true",name);
        async Task Save(string name)
        {
            if(Environment.GetEnvironmentVariable("LAZYCAT_CHECK_OUTPUT") is not { } output)return;
            Directory.CreateDirectory(output);
            using var frame=await (Task<ResourceLease<WebPageSnapshot>>)typeof(EpubReaderView).GetMethod("CaptureLeavesAsync",flags)!.Invoke(view,[default(CancellationToken)])!;
            frame.Value.Image.Save(Path.Combine(output,name+".png"));
        }
        string Fixture(string name,bool fixedLayout=false,bool cover=false,bool rtl=false)
        {
            var file=Program.Fixture(name);using var zip=ZipFile.Open(file,ZipArchiveMode.Update);
            void Put(string path,string content){zip.GetEntry(path)?.Delete();using var writer=new StreamWriter(zip.CreateEntry(path).Open());writer.Write(content);}
            string opf;using(var read=new StreamReader(zip.GetEntry("EPUB/book.opf")!.Open()))opf=read.ReadToEnd();
            if(fixedLayout)opf=opf.Replace("</metadata>","<meta property='rendition:layout'>pre-paginated</meta></metadata>");
            if(cover)opf=opf.Replace("</package>","<guide><reference type='cover' href='Text/second.xhtml'/></guide></package>");
            if(rtl)opf=opf.Replace("<spine toc=", "<spine page-progression-direction='rtl' toc=")
                .Replace("<itemref idref='two'/>", "<itemref idref='two' properties='page-spread-right'/>");
            Put("EPUB/book.opf",opf);
            foreach(var chapter in new[]{"second.xhtml","第一章.xhtml"})Put("EPUB/Text/"+chapter,
                "<html xmlns='http://www.w3.org/1999/xhtml'><head><meta name='viewport' content='width=800,height=1200'/><style>body{margin:0}img{width:800px;height:1200px}</style></head><body><div><img id='art' src='../art.svg'/></div></body></html>");
            Put("EPUB/art.svg","<svg xmlns='http://www.w3.org/2000/svg' width='800' height='1200' viewBox='0 0 800 1200'><rect width='800' height='1200' fill='#6ca3d9'/><circle cx='400' cy='600' r='170' fill='#e58045'/></svg>");
            return file;
        }
        await Open(Program.Fixture("paper-prose"));
        await Check("document.querySelector('[data-lazycat-page-number]').textContent==='— 01 —'","Flow EPUB uses the shared two-digit decorated paper label");
        await Check("!document.body.contains(document.querySelector('[data-lazycat-page-number]'))&&!document.body.innerText.includes('— 01 —')","Reader chrome is outside source text and DOM bookmark paths");
        await Check("(()=>{const n=document.querySelector('[data-lazycat-page-number]'),s=getComputedStyle(n);return s.pointerEvents==='none'&&(s.userSelect==='none'||s.webkitUserSelect==='none')&&s.fontSize==='"+ReadingPageChrome.FontSize+"px'})()","Paper labels use the platform size without intercepting gestures or becoming selectable text");
        view.SetAppearance(view.Appearance with{PageMargin=0});await Flush();
        await Check("window.__lazycatPages.margin()===24","Flow text retains the shared minimum footer margin even with an old zero preference");
        var total=view.TotalPages;await view.JumpBookPageAsync(4);await Flush();
        await Check("document.querySelector('[data-lazycat-page-number]').textContent==='— 05 —'","Global jump and paper chrome agree on page 05");
        Program.Check(view.TotalPages==total,"Adding or updating fixed-position chrome never changes paragraph pagination");
        await Save("flow-prose-number");
        await view.SetWideAsync(true);await Flush();
        var peer=view.GetVisualDescendants().OfType<NativeWebView>().Single(v=>v.Name!="EpubPrimary");
        Program.Check(await peer.InvokeReadingScript("document.querySelector('[data-lazycat-page-number]').textContent")=="— 06 —","Both flow leaves carry their own global paper numbers");
        await Check("getComputedStyle(document.querySelector('[data-lazycat-page-number]')).left==='24px'","Left flow paper places its label in the outer margin");
        Program.Check(await peer.InvokeReadingScript("getComputedStyle(document.querySelector('[data-lazycat-page-number]')).right")=="24px","Right companion places its label at the outer edge");
        await Save("flow-double-numbers");
        var footer=window.FindControl<TextBlock>("PageNumberText")!;var beforeLink=footer.Text;var transitions=new List<string?>();
        var linkedPage=int.Parse((await Web().InvokeReadingScript("window.__lazycatPages.pageForTarget('#p40')"))!,System.Globalization.CultureInfo.InvariantCulture);
        Action observe=()=>transitions.Add(footer.Text);view.ViewChanged+=observe;
        await Web().InvokeReadingScript("document.getElementById('next').setAttribute('href','#p40');document.getElementById('next').click();true");
        await Wait(()=>view.PageIndex==linkedPage);await (Task)typeof(EpubReaderView).GetField("absoluteTransition",flags)!.GetValue(view)!;await Flush();
        view.ViewChanged-=observe;
        Program.Check(transitions.All(value=>value==beforeLink||value==footer.Text)&&footer.Text!.Contains($"{view.CurrentBookPage}–{view.LastVisibleBookPage}"),
            "Native in-book links commit the complete spread without a transient single-page footer");
        var single=Fixture("paper-illustration");var hash=SHA256.HashData(File.ReadAllBytes(single));await Open(single);
        await Check("window.__lazycatImages.standalone&&window.__lazycatPages.state().count===1","A flow illustration remains one page after reserving its footer");
        await Check("(()=>{const r=document.getElementById('art').getBoundingClientRect(),n=document.querySelector('[data-lazycat-page-number]').getBoundingClientRect();return r.top>=23.5&&r.left>=23.5&&r.right<=innerWidth-23.5&&r.bottom<=n.top-"+(ReadingPageChrome.Clearance-.5).ToString(System.Globalization.CultureInfo.InvariantCulture)+"})()","Standalone artwork stays inside the content area with a real gap before its page number");
        await Save("flow-illustration-number");
        window.RequestedThemeVariant=ThemeVariant.Dark;await Task.Delay(150);await Flush();
        await Check("getComputedStyle(document.querySelector('[data-lazycat-page-number]')).color==='rgb(175, 178, 182)'","Dark paper uses the shared readable number colour");
        await Save("flow-illustration-dark-number");
        Program.Check(SHA256.HashData(File.ReadAllBytes(single)).SequenceEqual(hash),"Reader margins and labels never rewrite the EPUB");
        window.RequestedThemeVariant=ThemeVariant.Light;await Open(Fixture("paper-cover",cover:true));
        await Check("document.body.getAttribute('data-lazycat-role')==='cover'&&!document.querySelector('[data-lazycat-page-number]')","A cover has no injected paper number while retaining its reading-order position");
        await view.NavigateAsync(1);await Flush();
        await Check("document.querySelector('[data-lazycat-page-number]').textContent==='— 02 —'","The body after a cover keeps continuous reading-order numbering");
        await Open(Fixture("paper-fixed",fixedLayout:true));
        await Check("window.__lazycatImages.fixed&&!document.querySelector('[data-lazycat-page-number]')","Fixed-layout comics never receive reader paper-number elements");
        await Check("(()=>{const r=document.getElementById('art').getBoundingClientRect();return Math.abs(r.width/r.height-2/3)<.001&&r.top<24})()","Fixed comic fitting preserves its whole canvas without adding footer margins");
        await view.SetWideAsync(true);await Flush();
        Program.Check(view.GetVisualDescendants().OfType<NativeWebView>().Count()==2,"Fixed comic double-page navigation stays available");
        foreach(var web in view.GetVisualDescendants().OfType<NativeWebView>())Program.Check(await web.InvokeReadingScript("document.querySelector('[data-lazycat-page-number]')===null")=="true","Each fixed comic leaf remains free of added paper numbers");
        await Save("fixed-comic-no-numbers");
        var mixed=Fixture("paper-mixed");
        using(var zip=ZipFile.Open(mixed,ZipArchiveMode.Update))
        {
            string opf;using(var read=new StreamReader(zip.GetEntry("EPUB/book.opf")!.Open()))opf=read.ReadToEnd();
            zip.GetEntry("EPUB/book.opf")!.Delete();using var writer=new StreamWriter(zip.CreateEntry("EPUB/book.opf").Open());
            writer.Write(opf.Replace("<itemref idref='two'/>","<itemref idref='two' properties='rendition:layout-pre-paginated'/>"));
        }
        await Open(mixed);await Check("window.__lazycatImages.fixed&&!document.querySelector('[data-lazycat-page-number]')","Mixed EPUB excludes its fixed chapter by per-leaf capability");
        await view.NavigateAsync(1);await Flush();await Check("!window.__lazycatImages.fixed&&document.querySelector('[data-lazycat-page-number]').textContent==='— 02 —'","Mixed EPUB numbers its flow chapter without changing the fixed chapter");
        var rtlBook=Fixture("paper-rtl",rtl:true);await Open(rtlBook);await view.SetWideAsync(true);await Flush();
        await Check("getComputedStyle(document.querySelector('[data-lazycat-page-number]')).right==='24px'","RTL primary paper uses its physical outer edge without reversing the digits");
        await Save("flow-rtl-numbers");
        File.SetLastWriteTimeUtc(rtlBook,File.GetLastWriteTimeUtc(rtlBook).AddSeconds(2));await view.NavigateAsync(1);
        await (Task)typeof(EpubReaderView).GetMethod("RefreshPaperNumbersAsync",flags)!.Invoke(view,null)!;
        Program.Check(view.TotalPages is null&&!view.CanBookmark&&!window.FindControl<Button>("PageJumpButton")!.IsEnabled,
            "A confirmed changed source invalidates paper navigation and bookmark admission together");
        await Check("!document.querySelector('[data-lazycat-page-number]')","Changed-source content cannot retain an old injected paper label");
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        await Wait(()=>ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-page-index")==0);
        Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Closing releases page maps and temporary footer-bearing snapshots");
    }
}
