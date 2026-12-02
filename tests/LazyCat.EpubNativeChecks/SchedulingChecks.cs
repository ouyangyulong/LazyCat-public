using LazyCat.Services;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

public partial class DesktopChecks
{
    private static async Task SchedulingChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var source=Program.SamplePath??Program.Fixture("scheduling");
        var hash=SHA256.HashData(File.ReadAllBytes(source));
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[source])!;
        async Task Wait(Func<bool> done,string name)
        {for(var i=0;i<1000;i++){if(done())return;await Task.Delay(10);}throw new Exception("Scheduling timeout: "+name);}
        Task LayoutDone()=>(Task)typeof(EpubReaderView).GetField("layoutTransition",flags)!.GetValue(view)!;
        var notices=new List<string>();view.Notice+=notices.Add;
        await view.SetWideAsync(false);await view.JumpPageAsync(0);
        view.TurnAnimationEnabled=false;
        var start=view.PageIndex;
        await Task.WhenAll(Enumerable.Range(0,7).Select(_=>view.TurnAsync(1)));
        Program.Check(view.PageIndex==start+7,"EPUB batches seven accepted moves without dropping input");
        await view.JumpPageAsync(0);view.TurnAnimationEnabled=OperatingSystem.IsMacOS()||OperatingSystem.IsWindows();
        await Wait(()=>view.TotalPages is not null,"book page numbers");
        var footer=window.FindControl<TextBlock>("PageNumberText")!;
        foreach (var input in new Func<int,Task>[] { view.TurnAsync, view.TurnFromPointerAsync })
        {
            await view.JumpPageAsync(0);
            var startingPage=view.CurrentBookPage!.Value;
            var updates=new List<string?>();
            void FooterChanged(object? sender,Avalonia.AvaloniaPropertyChangedEventArgs e)
            { if(e.Property==TextBlock.TextProperty)updates.Add(footer.Text); }
            footer.PropertyChanged+=FooterChanged;
            try { await Task.WhenAll(Enumerable.Range(0,4).Select(_=>input(1))); }
            finally { footer.PropertyChanged-=FooterChanged; }
            var expected=Enumerable.Range(startingPage+1,4)
                .Select(page=>view.FormatPageFooter(new(page,page,view.TotalPages))).ToArray();
            Program.Check(view.PageIndex==4&&updates.SequenceEqual(expected),
                $"Four consecutive {input.Method.Name} commands publish each intermediate page number and settle on page four ({string.Join(',',updates)})");
        }
        await view.JumpPageAsync(0);
        var shown=new List<int>();void Record(){if(shown.Count==0||shown[^1]!=view.PageIndex)shown.Add(view.PageIndex);}
        var effect=(PageTurnOverlay)typeof(EpubReaderView).GetField("pageTurn",flags)!.GetValue(view)!;
        var underlay=(Image)typeof(EpubReaderView).GetField("pageUnderlay",flags)!.GetValue(view)!;
        var captureCount=typeof(EpubReaderView).GetField("turnFrameCaptures",flags)!;
        long Captures()=>(long)captureCount.GetValue(view)!;
        long? previewCaptures=null;
        var previewTimer=new Avalonia.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(5)};
        previewTimer.Tick+=(_,_)=>
        {
            if(effect.IsVisible&&effect.Progress>0&&!effect.ContentReady&&!effect.UseCurrentImageForPreview
                &&view.IsNativeContentHidden&&!underlay.IsVisible&&effect.CurrentLeft.Image is null)
                previewCaptures??=Captures();
        };
        view.ViewChanged+=Record;
        var burst=new List<Task>();
        previewTimer.Start();
        try
        {
            for(var i=0;i<12;i++){burst.Add(view.TurnAsync(1));await Task.Delay(50);}
            await Task.WhenAll(burst);
        }
        finally { previewTimer.Stop(); view.ViewChanged-=Record; }
        Program.Check(view.PageIndex==12&&shown.Distinct().Count()<=3,
            $"Held EPUB input skips intermediate DOM targets until quiet (positions={string.Join(',',shown)})");
        Program.Check(!view.TurnAnimationEnabled||previewCaptures==Captures(),
            "Held EPUB input covers the old text with the common blank preview and lands without additional snapshots");
        view.TurnAnimationEnabled=false;
        await view.NavigateAsync(view.Document!.Spine.Count-1);await view.JumpPageAsync(view.PageCount-1);
        var last=view.PageIndex;
        await Task.WhenAll(view.TurnAsync(1),view.TurnAsync(1),view.TurnAsync(-1));
        Program.Check(view.PageIndex==last-1,"EPUB boundary handling preserves a later opposite-direction command");
        await view.NavigateAsync(0);await view.JumpPageAsync(0);
        view.TurnAnimationEnabled=OperatingSystem.IsMacOS()||OperatingSystem.IsWindows();
        var originalAppearance=view.Appearance;
        var first=view.TurnAsync(1);await Wait(()=>view.TurnAnimationEnabled?effect.IsVisible:view.Interaction.Turning,"first foreground turn");
        view.SetAppearance(view.Appearance with{Size=22,LineSpacing=1.7m});
        window.Width=1100;window.Height=820;
        var second=view.TurnAsync(1);var third=view.TurnAsync(1);
        view.SetAppearance(view.Appearance with{Size=25,LineSpacing=1.9m,PageMargin=30});
        window.Width=1350;window.Height=950;
        await Task.WhenAll(first,second,third).WaitAsync(TimeSpan.FromSeconds(30));
        await LayoutDone();
        using(var state=JsonDocument.Parse((await Web().InvokeReadingScript("JSON.stringify(window.__lazycatPages.state())"))!))
            Program.Check(state.RootElement.GetProperty("index").GetInt32()==view.PageIndex,
                "EPUB host state and live DOM agree after forced viewport changes during turns");
        Program.Check(view.Appearance==originalAppearance,"EPUB rejects typography changes while the turn queue is active");
        view.SetAppearance(view.Appearance with{Size=25,LineSpacing=1.9m,PageMargin=30});await LayoutDone();
        Program.Check(view.Appearance.Size==25&&view.Appearance.LineSpacing==1.9m&&view.Appearance.PageMargin==30,
            "EPUB accepts typography after foreground turns and forced reflow complete");
        Program.Check(await Web().InvokeReadingScript("Math.abs(parseFloat(getComputedStyle(document.querySelector('p')).fontSize)-25)<.1")=="true",
            "EPUB live paragraph font matches the final requested size");
        await view.JumpPageAsync(0);var baseIndex=view.PageIndex;
        await view.TurnAsync(1);var once=view.PageIndex;
        await view.JumpPageAsync(0);view.TurnAnimationEnabled=false;
        var jump=view.JumpPageAsync(once);var afterJump=view.TurnAsync(1);
        await Task.WhenAll(jump,afterJump);
        Program.Check(view.PageIndex==once,"A turn received during an explicit jump is rejected until navigation settles");
        // Source changes cancel pending work in every lane; late native responses
        // must not bring the old book back.
        view.SetAppearance(view.Appearance with{Size=26});_=view.TurnAsync(1);
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        Program.Check(view.Document is not null,"EPUB rejects leaving while typography is preparing");
        await LayoutDone();
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        await Task.Delay(300);
        Program.Check(view.Document is null&&!view.IsTurning&&view.Interaction.CanLeave,"EPUB leaves normally after typography finishes");
        Program.Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))),"Scheduling never rewrites the EPUB source");
        Program.Check(notices.Count==0,"Concurrent EPUB work completes without reader error notices: "+string.Join(";",notices));
        Console.WriteLine("SCHEDULER "+JsonSerializer.Serialize(ContentWorkScheduler.Shared.Snapshot()));
    }
}
