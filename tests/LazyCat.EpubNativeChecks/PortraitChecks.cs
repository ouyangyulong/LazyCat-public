using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task PortraitChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Primary)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        NativeWebView Peer()=>view.GetVisualDescendants().OfType<NativeWebView>().Single(x=>x.Name=="EpubSecondary");
        async Task Open(string path)=>await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[path])!;
        async Task Wait(Func<Task<bool>> check,string name){for(var i=0;i<600;i++){if(await check())return;await Task.Delay(30);}throw new Exception("Portrait timeout: "+name);}
        view.Notice+=message=>Console.WriteLine("NOTICE "+message);
        var source=Program.SamplePath??Program.Fixture("portrait-title");
        if(Program.SamplePath is null)
        {
            using var zip=ZipFile.Open(source,ZipArchiveMode.Update);var old=zip.GetEntry("EPUB/Text/second.xhtml")!;old.Delete();
            using var writer=new StreamWriter(zip.CreateEntry("EPUB/Text/second.xhtml").Open());
            writer.Write("<html xmlns='http://www.w3.org/1999/xhtml'><head><title>Title only</title><style>h1{font-size:7vw;column-span:all;margin:0}</style></head><body><h1>章节标题</h1></body></html>");
        }
        var hash=SHA256.HashData(File.ReadAllBytes(source));await Open(source);await view.SetWideAsync(true);
        var chapter=Program.SamplePath is null?0:view.Document!.IndexOf("index_split_005.html");
        await view.NavigateAsync(chapter);await view.JumpPageAsync(0);
        await Wait(()=>Task.FromResult(view.GetVisualDescendants().OfType<NativeWebView>().Count()==2),"two native leaves");
        Program.Check(view.PageCount==1&&view.DisplayPages==2,"A title-only DOM occupies one portrait page");
        Program.Check(await Primary().InvokeReadingScript("innerWidth<innerHeight")=="true"&&await Peer().InvokeReadingScript("innerWidth<innerHeight")=="true","Both live DOM viewports are portrait");
        Program.Check(Peer().Source.AbsolutePath!=Primary().Source.AbsolutePath&&await Peer().InvokeReadingScript("!!document.querySelector('p')")=="true","The second leaf uses the following chapter instead of a blank landscape half");
        if(Program.SamplePath is null)
            Program.Check(await Primary().InvokeReadingScript("Math.abs(parseFloat(getComputedStyle(document.querySelector('h1')).fontSize)-innerWidth*.07*"+(view.Appearance.Size/18).ToString(System.Globalization.CultureInfo.InvariantCulture)+")<1")=="true","Viewport-relative heading font uses one portrait width with the reader's configured size ratio");
        await Wait(()=>Task.FromResult(view.TotalPages is >0),"whole-book count");
        var first=view.CurrentBookPage;
        Program.Check(view.LastVisibleBookPage==first+1,"Footer range crosses chapter boundaries without counting a blank leaf");
        await view.TurnAsync(1);Program.Check(view.ChapterIndex==chapter+1&&view.PageIndex==1,"Next spread starts after the body page already read on the right");
        await view.TurnAsync(-1);Program.Check(view.ChapterIndex==chapter&&view.PageIndex==0&&view.LastVisibleBookPage==first+1,"Previous restores the title and the first body page together");
        var next=view.TurnAsync(1);var next2=view.TurnAsync(1);await Task.WhenAll(next,next2);
        Program.Check(view.ChapterIndex==chapter+1&&view.PageIndex==3,"Rapid next commands advance logical portrait pages exactly once");
        await view.TurnAsync(-1);await view.TurnAsync(-1);
        Program.Check(view.ChapterIndex==chapter&&view.PageIndex==0,"Repeated previous commands return across the title/body boundary");
        await Peer().InvokeReadingScript("for(const type of ['pointerdown','pointerup'])document.body.dispatchEvent(new PointerEvent(type,{bubbles:true,cancelable:true,pointerType:'mouse',pointerId:8,button:0,clientX:innerWidth/2,clientY:innerHeight/2}));true");
        await Wait(()=>Task.FromResult(view.ChapterIndex==chapter+1&&view.PageIndex==1&&!view.IsTurning),"peer mouse");
        Program.Check(true,"The second portrait DOM routes mouse navigation through the shared reader gesture");
        await view.TurnAsync(-1);
        if(OperatingSystem.IsMacOS()||OperatingSystem.IsWindows())
        {
        var frame=(Task<ResourceLease<WebPageSnapshot>>)typeof(EpubReaderView).GetMethod("CaptureLeavesAsync",flags)!.Invoke(view,[default(CancellationToken)])!;
        using(var shot=await frame)
        {
            var file=Program.SamplePath is null?"title-pair.png":"sample-title-pair.png";shot.Value.Image.Save("work/epub-portrait-leaves-2026-11-03/"+file);
            Program.Check(Math.Max(shot.Value.Image.PixelSize.Width,shot.Value.Image.PixelSize.Height)<=2048,"Animation composite stays within the existing snapshot dimension cap");
        }
        }
        await view.SetWideAsync(false);
        Program.Check(view.GetVisualDescendants().OfType<NativeWebView>().Count()==1&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-peer-native-estimate")==0,"Single mode releases the second native DOM and its budget");
        if(Program.SamplePath is null)
        {
            await view.SetWideAsync(true);await Peer().InvokeReadingScript("document.getElementById('next').click();true");
            await Wait(()=>Task.FromResult(view.ChapterIndex==1&&view.PageIndex>0),"peer book link");
            await Wait(()=>Task.FromResult(view.Interaction.CanNavigate),"peer book link foreground completion");
            Program.Check(true,"LazyCat links in the second DOM navigate the canonical reading position");
            await view.SetWideAsync(false);await view.NavigateAsync(chapter);await view.JumpPageAsync(0);
            using(var occupied=ResourceBudget.Shared.Reserve("portrait-denial-check",ResourceBudget.Shared.Limit-ResourceBudget.Shared.Used-(4L<<20)))
            {
                await view.SetWideAsync(true);
                Program.Check(view.GetVisualDescendants().OfType<NativeWebView>().Count()==1&&view.ChapterIndex==chapter,"Peer budget refusal preserves the primary portrait DOM");
                view.TurnAnimationEnabled=false;await view.TurnAsync(1);view.TurnAnimationEnabled=OperatingSystem.IsMacOS()||OperatingSystem.IsWindows();
                Program.Check(view.ChapterIndex==chapter+1&&view.PageIndex==0,"Navigation after peer refusal does not skip an undisplayed page");
            }
            await view.SetWideAsync(false);await view.SetWideAsync(true);
            Program.Check(view.GetVisualDescendants().OfType<NativeWebView>().Count()==2,"A subsequent layout request retries the peer after budget is available");
        }
        await view.SetWideAsync(true);view.Clear();await Task.Delay(100);
        Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-peer-native-estimate")==0&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Closing releases both portrait native content and temporary frames");
        Program.Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))),"Portrait composition never rewrites the source EPUB");
    }
}
