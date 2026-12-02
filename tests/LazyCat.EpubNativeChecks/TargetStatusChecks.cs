using LazyCat.Services;
using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

public partial class DesktopChecks
{
    private static async Task TargetStatusChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var file=Program.Fixture("target-status");
        using(var zip=ZipFile.Open(file,ZipArchiveMode.Update))
        {
            zip.GetEntry("EPUB/nav.xhtml")!.Delete();using var writer=new StreamWriter(zip.CreateEntry("EPUB/nav.xhtml").Open());
            writer.Write("<html xmlns:epub='http://www.idpf.org/2007/ops'><body><nav epub:type='toc'><ol><li><a href='Text/second.xhtml#p40'>有效目标</a></li><li><a href='Text/second.xhtml#missing'>失效锚点</a></li><li><a href='Text/第一章.xhtml#missing'>跨章失效</a></li></ol></nav><nav epub:type='landmarks'><ol><li><a href='notes.xhtml#note'>辅助内容</a></li></ol></nav></body></html>");
        }
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[file])!;
        async Task Wait(Func<bool> done){for(var i=0;i<4400;i++){if(done())return;await Task.Delay(5);}throw new Exception("Target status timeout");}
        await view.WaitForLayoutAsync();await view.SetWideAsync(false);
        await Wait(()=>view.TotalPages is >1&&!view.IsCountingBookPages);
        var rows=((IEnumerable<MainWindow.DocumentContentsItem>)window.FindControl<TreeView>("DocumentContentsTree")!.ItemsSource!).ToArray();
        await Wait(()=>rows[1].Status==ReadingTargetStatus.Invalid);
        Program.Check(rows[0].Status==ReadingTargetStatus.None&&rows[1].Status==ReadingTargetStatus.Invalid&&rows[2].Status==ReadingTargetStatus.Invalid,"Successful DOM measurement distinguishes valid targets from confirmed missing fragments");
        Program.Check(rows[^1].Children[0].Status==ReadingTargetStatus.Unavailable,"Unsupported structural targets use a yellow status without blaming the publication");
        Program.Check(await view.Document!.HasFragmentAsync("EPUB/Text/second.xhtml","p40",default)&&!await view.Document.HasFragmentAsync("EPUB/Text/第一章.xhtml","missing",default),"Source XML preflight confirms real IDs before loading an unmeasured chapter");
        var notices=new List<string>();view.Notice+=notices.Add;
        await view.JumpPageAsync(3);var chapter=view.ChapterIndex;var page=view.PageIndex;
        await view.NavigateTargetAsync("EPUB/Text/second.xhtml#missing");await view.NavigateTargetAsync("EPUB/Text/第一章.xhtml#missing");
        await view.NavigateTargetAsync("EPUB/notes.xhtml#note");
        Program.Check(view.ChapterIndex==chapter&&view.PageIndex==page&&notices.Count==0,"Invalid and unavailable entries preserve the live page without a text notification");
        await web().InvokeReadingScript("window.__statusReady=window.__lazycatPages.ready;window.__statusReleaseAt=performance.now()+4400;window.__lazycatPages.ready=()=>performance.now()>window.__statusReleaseAt&&window.__statusReady();true");
        await view.TurnAsync(1);
        Program.Check(view.PageIndex==page+1&&view.PageRetryCount>0&&!view.CanRetryPage&&notices.Count==0,"A slow page silently retries and clears its transient failure on success");
        await web().InvokeReadingScript("window.__lazycatPages.ready=()=>false;true");var origin=view.PageIndex;
        var watch=System.Diagnostics.Stopwatch.StartNew();await view.TurnAsync(1);
        Program.Check(view.PageIndex==origin&&view.CanRetryPage&&view.Interaction.CanLeave&&watch.Elapsed.TotalSeconds<18&&notices.Count==0,"Exhausted retries keep the last usable page, unlock, and offer manual retry without text notices");
        Program.Check(window.FindControl<Button>("ReadingRetryButton")!.IsVisible,"The page bar offers a yellow manual retry action after the bounded attempt");
        await web().InvokeReadingScript("window.__lazycatPages.ready=window.__statusReady;true");
        await view.RetryPageAsync();Program.Check(view.PageIndex==origin+1&&!view.CanRetryPage,"Manual retry reuses the failed target and clears the retry affordance");
        var stallNavigation=true;
        web().NavigationCompleted+=async(_,e)=>
        {
            if(!e.IsSuccess||!stallNavigation)return;stallNavigation=false;
            await web().InvokeReadingScript("(()=>{let pages;Object.defineProperty(window,'__lazycatPages',{configurable:true,get:()=>pages,set:v=>{pages=v;v.ready=()=>false}})})();true");
        };
        origin=view.PageIndex;await view.NavigateTargetAsync("EPUB/Text/second.xhtml#p40");
        Program.Check(!stallNavigation&&view.PageIndex==origin&&rows[0].Status==ReadingTargetStatus.Unavailable&&view.CanRetryPage,"A navigation timeout replaces its page label with yellow and retains the previous reading page");
        await view.RetryPageAsync();
        Program.Check(rows[0].Status==ReadingTargetStatus.None&&view.PageIndex>0&&!view.CanRetryPage,"Retrying a directory failure restores its fragment destination and removes the warning");
        await view.NavigateTargetAsync("EPUB/Text/second.xhtml#p40");
        Program.Check(rows[0].Status==ReadingTargetStatus.None&&view.PageNumberForTarget("EPUB/Text/second.xhtml#p40")==view.DisplayPageNumbers.First,"Successful navigation keeps the original dynamic page mapping");
        var preview=new StackPanel{Orientation=Avalonia.Layout.Orientation.Horizontal,Spacing=12,Children={new ReadingNavigationIndicator{Label="123",Status=ReadingTargetStatus.None},new ReadingNavigationIndicator{Label="123",Status=ReadingTargetStatus.Invalid},new ReadingNavigationIndicator{Label="123",Status=ReadingTargetStatus.Unavailable}}};
        preview.Measure(new Size(300,30));preview.Arrange(new Rect(0,0,preview.DesiredSize.Width,30));
        Program.Check(preview.Children.Select(c=>c.DesiredSize.Width).Distinct().Count()==1,"Numbers and both warning colours occupy the same measured slot");
        var output=Environment.GetEnvironmentVariable("LAZYCAT_CHECK_OUTPUT")??"work/navigation-status-2026-11-08";Directory.CreateDirectory(output);
        using(var bitmap=new RenderTargetBitmap(new PixelSize((int)preview.Bounds.Width,30))){bitmap.Render(preview);bitmap.Save(Path.Combine(output,"navigation-indicators.png"));}
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-target-status")==0,"Closing releases retained target-status reservations");
    }
}
