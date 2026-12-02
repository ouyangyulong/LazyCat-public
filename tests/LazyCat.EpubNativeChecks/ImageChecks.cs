using LazyCat.Services;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

public partial class DesktopChecks
{
    private static async Task ImageChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        window.RequestedThemeVariant=ThemeVariant.Light;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var output=Path.Combine(Directory.GetCurrentDirectory(),"work/epub-images-2026-11-07");Directory.CreateDirectory(output);
        string Fixture(string name,string body,bool fixedPage=false)
        {
            var path=Program.Fixture(name);
            using var zip=ZipFile.Open(path,ZipArchiveMode.Update);
            void Write(string name,string text){zip.GetEntry(name)?.Delete();using var writer=new StreamWriter(zip.CreateEntry(name).Open());writer.Write(text);}
            if(fixedPage)
            {
                var opf=zip.GetEntry("EPUB/book.opf")!;string text;using(var reader=new StreamReader(opf.Open()))text=reader.ReadToEnd();
                Write("EPUB/book.opf",text.Replace("</metadata>","<meta property='rendition:layout'>pre-paginated</meta></metadata>"));
            }
            foreach(var file in new[]{"第一章.xhtml","second.xhtml"})Write("EPUB/Text/"+file,"<html xmlns='http://www.w3.org/1999/xhtml'><head><meta name='viewport' content='width=1200,height=800'/><style>body{margin:0}p{font-size:18px;line-height:1.6}#large{width:4000px;height:6000px}#small{width:1em;height:auto}#art{width:1200px;height:800px}#overlay{position:absolute;left:100px;top:120px;color:red}</style></head><body>"+body+"</body></html>");
            Write("EPUB/large.svg","<svg xmlns='http://www.w3.org/2000/svg' width='800' height='1200' viewBox='0 0 800 1200'><rect width='800' height='1200' fill='#64A0DE'/><circle cx='400' cy='600' r='160' fill='#E87442'/></svg>");
            Write("EPUB/long.svg","<svg xmlns='http://www.w3.org/2000/svg' width='300' height='2400' viewBox='0 0 300 2400'><rect width='300' height='2400' fill='#64A0DE'/><circle cx='150' cy='2000' r='80' fill='#E87442'/></svg>");
            Write("EPUB/wide.svg","<svg xmlns='http://www.w3.org/2000/svg' width='1200' height='800' viewBox='0 0 1200 800'><rect width='1200' height='800' fill='#64A0DE'/><circle cx='600' cy='400' r='160' fill='#E87442'/></svg>");
            using(var bitmap=new SkiaSharp.SKBitmap(240,360))
            using(var canvas=new SkiaSharp.SKCanvas(bitmap))
            {canvas.Clear(SkiaSharp.SKColors.Blue);using var data=bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png,100);using var stream=zip.CreateEntry("EPUB/raster.png").Open();data.SaveTo(stream);}
            return path;
        }
        async Task Open(string path)
        {
            for(var attempt=0;attempt<160&&!view.Interaction.CanLeave;attempt++)await Task.Delay(25);
            await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[path])!;
            Program.Check(view.Document?.Path==path,"The requested EPUB is open before inspecting its HTML");
        }
        async Task SetMode(ReadingMode mode)
        {
            await (Task)typeof(MainWindow).GetMethod("ApplyReadingPreferencesAsync",flags)!.Invoke(window,[new ReadingPreferences(mode)])!;
            await view.WaitForLayoutAsync();
        }
        async Task Check(string script,string label)=>Program.Check(await Web().InvokeReadingScript("Boolean("+script+")")=="true",label);
        async Task Layout()=>await (Task)typeof(EpubReaderView).GetField("layoutTransition",flags)!.GetValue(view)!;
        async Task Save(string name)
        {
            if(!OperatingSystem.IsMacOS()&&!OperatingSystem.IsWindows())return;
            using var frame=await (Task<LazyCat.Core.ResourceLease<LazyCat.Services.WebPageSnapshot>>)typeof(EpubReaderView).GetMethod("CaptureLeavesAsync",flags)!.Invoke(view,[default(CancellationToken)])!;
            frame.Value.Image.Save(Path.Combine(output,name+".png"));
            if(name=="paragraph-indent")
            {
                using var data=new MemoryStream();frame.Value.Image.Save(data);
                using var pixels=SkiaSharp.SKBitmap.Decode(data.ToArray());
                Program.Check(pixels.Pixels.Any(p=>p.Blue>150&&p.Red<130&&p.Green>100),"Native capture includes the visible SVG illustration pixels");
            }
        }
        await Open(Program.Fixture("image-text-region"));await view.SetWideAsync(false);
        var normalRegion=Web().Bounds.Size;
        var fixedBook=Fixture("image-fixed","<img id='art' src='../wide.svg'/><span id='overlay'>叠加文字</span>",true);
        var hash=SHA256.HashData(File.ReadAllBytes(fixedBook));await Open(fixedBook);
        await Check("window.__lazycatImages.fixed&&window.__lazycatPages.state().count===1","Fixed chapter is one canvas, never text columns");
        await Check("(()=>{const a=document.getElementById('art').getBoundingClientRect(),s=document.getElementById('overlay').getBoundingClientRect();return a.width<=innerWidth+1&&a.height<=innerHeight+1&&Math.abs(a.width/a.height-1.5)<.01&&Math.abs((s.left-a.left)/a.width-100/1200)<.01})()","Fixed image and positioned text share the same proportional transform");
        var area=view.GetVisualDescendants().OfType<Grid>().Single(x=>x.Name=="EpubPaperArea");
        Program.Check(Math.Abs(Web().Bounds.Width-normalRegion.Width)<.5&&Math.Abs(Web().Bounds.Height-normalRegion.Height)<.5,"Manga and ordinary EPUB share the same bounded reading region");
        Program.Check(!window.FindControl<MenuItem>("FitMenu")!.IsEnabled&&!window.FindControl<MenuItem>("ActualSizeMenu")!.IsEnabled,"EPUB keeps the host zoom menus disabled while fitting images within its own paper layout");
        var readingActions=window.FindControl<StackPanel>("ReadingActions")!;
        Program.Check(!view.GetVisualDescendants().Any(control=>control is Button||control.Name=="EpubHeading")
            &&readingActions.Children.OfType<Button>().Where(button=>button.IsVisible).Single().Name=="TextBookmarkButton",
            "The EPUB surface has no header or buttons and its only reading action is the bookmark");
        await Save("fixed-fit");
        window.Width-=100;await Task.Delay(250);await Layout();await Check("window.__lazycatPages.state().count===1","Resize retains the fixed page count");
        Program.Check(Math.Abs(Web().Bounds.Width/Web().Bounds.Height-210d/297)<.005,"Resized comic retains the ordinary EPUB paper proportions");
        await view.NavigateAsync(1);Program.Check(view.ChapterIndex==1&&view.PageCount==1,"Fixed-page chapter navigation remains available");
        Program.Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(fixedBook))),"Image fitting never modifies the EPUB source");
        for(var i=0;i<200&&view.TotalPages is null;i++)await Task.Delay(20);
        Program.Check(view.TotalPages==2&&LazyCat.Core.ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-counter-native-estimate")==0,"Fixed-book page count uses spine metadata without a second image-loading engine");
        var prose=string.Concat(Enumerable.Range(0,25).Select(i=>$"<p id='p{i}'>正文段落 {i}，用于检查图片前后的阅读位置。</p>"));
        var mixed=Fixture("image-mixed","<p>行内图标 <img id='raster' src='../raster.png' style='width:1em;height:auto'/> <img id='small' src='../large.svg'/> 后面的正文。</p><figure><img id='large' src='../large.svg'/><figcaption>这是一段图注，应该跟图片一起显示。</figcaption></figure>"+prose+"<p><img id='missing' src='../absent.png' alt='示意图'/></p><p><img id='long' src='../long.svg'/></p>"+prose);
        await Open(mixed);
        await Check("document.getElementById('raster').getAttribute('data-lazycat-intrinsic-width')==='240'&&document.getElementById('raster').getAttribute('data-lazycat-intrinsic-height')==='360'","Raster headers reserve the true aspect ratio without allocating decoded pixels");
        await Check("document.getElementById('large').hasAttribute('data-lazycat-intrinsic-width')","Bounded header inspection provides geometry before image decoding");
        await Check("document.getElementById('small').getAttribute('data-lazycat-image-kind')==='inline'&&parseFloat(getComputedStyle(document.getElementById('small')).width)===18","Em-sized inline images stay with text despite large source dimensions");
        await Check("(()=>{const i=document.getElementById('large'),c=document.querySelector('figcaption');return window.__lazycatPages.pageFor(i)===window.__lazycatPages.pageFor(c)&&i.getBoundingClientRect().width<=innerWidth-48})()","Oversized figure and caption fit together without horizontal overflow");
        await Check("document.getElementById('missing').getAttribute('alt').includes('图片无法加载：示意图')","Missing image retains its alternative text and an inline failure notice");
        await Check("document.getElementById('long').closest('[data-lazycat-image-scroll]')!==null","Long art gets an independent vertical scrolling region");
        var longPage=int.Parse((await Web().InvokeReadingScript("window.__lazycatPages.pageFor(document.querySelector('[data-lazycat-image-scroll]'))"))!);
        await view.JumpPageAsync(longPage);
        await Web().InvokeReadingScript("document.querySelector('[data-lazycat-image-scroll]').scrollTop=300;true");
        await Check("(()=>{const s=document.querySelector('[data-lazycat-image-scroll]');return s.scrollTop>0&&s.scrollHeight>s.clientHeight})()","Long image remains readable at width-fit scale");
        await Check("getComputedStyle(document.getElementById('large')).backgroundColor!=='rgb(255, 255, 255)'",
            "Light reading mode keeps the original image backing");
        window.RequestedThemeVariant=ThemeVariant.Dark;
        for(var attempt=0;attempt<160&&(view.ActualThemeVariant!=ThemeVariant.Dark||view.Interaction.Formatting);attempt++)await Task.Delay(25);
        await Layout();
        await Check("getComputedStyle(document.getElementById('large')).backgroundColor==='rgb(255, 255, 255)'&&getComputedStyle(document.getElementById('small')).backgroundColor!=='rgb(255, 255, 255)'","Dark reading defaults to white backing for block images and preserves inline icons");
        await Check("getComputedStyle(document.getElementById('large')).filter==='none'","Dark appearance preserves image colors");await Web().InvokeReadingScript("window.__lazycatPages.show(window.__lazycatPages.pageFor(document.querySelector('figure')));true");
        await view.JumpPageAsync(int.Parse((await Web().InvokeReadingScript("window.__lazycatPages.pageFor(document.querySelector('figure'))"))!));
        await Task.Delay(100);await Save("mixed-dark");
        await view.JumpPageAsync(2);var position=view.CapturePosition();view.SetAppearance(view.Appearance with{Size=22});await Layout();
        Program.Check(view.CapturePosition()?.DomPath==position?.DomPath&&view.CapturePosition()?.CharacterOffset==position?.CharacterOffset,"Typography changes preserve the source position in an illustrated chapter");
        await SetMode(ReadingMode.Unpaginated);
        await Check("Array.from(document.querySelectorAll('iframe')).some(frame=>{const image=frame.contentDocument?.getElementById('large');return image&&frame.contentWindow.getComputedStyle(image).backgroundColor==='rgb(255, 255, 255)'})",
            "Unpaginated dark reading applies the same default white backing to block images");
        await SetMode(ReadingMode.Paginated);
        window.RequestedThemeVariant=ThemeVariant.Light;
        for(var attempt=0;attempt<160&&(view.ActualThemeVariant!=ThemeVariant.Light||!view.Interaction.CanLeave);attempt++)await Task.Delay(25);
        await Layout();
        await Open(Fixture("image-paragraph-indent","<style>p{text-indent:2em}</style><p id='prose'>正文保留首行缩进。</p><p id='picture'><img id='indented' src='../wide.svg' style='width:100%;height:auto'/></p>"));
        await Check("document.getElementById('picture').hasAttribute('data-lazycat-image-only')&&getComputedStyle(document.getElementById('picture')).textIndent==='0px'&&parseFloat(getComputedStyle(document.getElementById('prose')).textIndent)>0","Image-only paragraph clears inherited indentation while prose retains it");
        await view.JumpPageAsync(int.Parse((await Web().InvokeReadingScript("window.__lazycatPages.pageFor(document.getElementById('indented'))"))!));
        await Check("(()=>{const r=document.getElementById('indented').getBoundingClientRect();return r.width>100&&r.height>100&&r.left>=-1&&r.right<=innerWidth+1&&r.top>=-1&&r.bottom<=innerHeight+1})()","Full-width paragraph image stays within the page instead of spilling into the next column");
        await Task.Delay(100);await Save("paragraph-indent");
        await Open(Fixture("image-standalone","<div><p><img id='single' src='../large.svg'/></p></div>"));
        Program.Check(Math.Abs(Web().Bounds.Width/Web().Bounds.Height-210d/297)<.005,"Standalone illustration also uses the common EPUB reading boundary");
        await Check("window.__lazycatImages.standalone&&window.__lazycatPages.state().count===1","Standalone illustration fits as one complete page");
        await Check("(()=>{const r=document.getElementById('single').getBoundingClientRect();return r.left>=-.5&&r.top>=-.5&&r.right<=innerWidth+.5&&r.bottom<=innerHeight+.5})()","Standalone image stays wholly inside the viewport");await Save("standalone");
        if(Program.SamplePath is { } sample)
        {
            var sourceHash=SHA256.HashData(File.ReadAllBytes(sample));await Open(sample);
            Program.Check(view.Document!.PresentationAt(0).Layout==LazyCat.Services.EpubLayout.PrePaginated&&view.PageCount==1,"Real fixed-layout sample opens as one complete source page");
            Program.Check(Math.Abs(Web().Bounds.Width/Web().Bounds.Height-210d/297)<.005,"User-provided fixed manga shares the ordinary EPUB paper boundary");
            await Check("(()=>{const r=document.querySelector('svg').getBoundingClientRect();return r.left>=-1&&r.top>=-1&&r.right<=innerWidth+1&&r.bottom<=innerHeight+1})()","Real SVG-wrapped manga page fits wholly within the reading area");
            await view.NavigateAsync(1);Program.Check(view.PageCount==1&&view.ChapterIndex==1,"Real manga advances by source page without text fragmentation");
            for(var i=0;i<200&&view.TotalPages is null;i++)await Task.Delay(20);
            Program.Check(view.TotalPages==view.Document.Spine.Count,"Real manga total equals the authored fixed-page spine count");
            Program.Check(sourceHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(sample))),"Real sample remains byte-for-byte unchanged");
        }
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
    }
}
