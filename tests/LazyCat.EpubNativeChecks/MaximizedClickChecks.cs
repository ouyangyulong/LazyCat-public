using LazyCat.Services;
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;

public partial class DesktopChecks
{
    private static async Task MaximizedClickChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        async Task Wait(Func<bool> done){for(var i=0;i<3000;i++){if(done())return;await Task.Delay(5);}throw new Exception("Maximized click timeout");}
        async Task Layout()=>await (Task)typeof(EpubReaderView).GetField("layoutTransition",flags)!.GetValue(view)!;
        var overlay=(PageTurnOverlay)typeof(EpubReaderView).GetField("pageTurn",flags)!.GetValue(view)!;
        if(Environment.GetCommandLineArgs().Contains("--delayed-target"))
        {
            await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[Program.Fixture("delayed-target")])!;
            window.WindowState=WindowState.Maximized;await Task.Delay(200);await Layout();await view.SetWideAsync(false);await view.JumpPageAsync(0);
            await Web().InvokeReadingScript("window.__savedShow=window.__lazycatPages.show;window.__savedReady=window.__lazycatPages.ready;window.__waitUntil=0;window.__lazycatPages.show=p=>{const r=window.__savedShow(p);if(p>0)window.__waitUntil=performance.now()+450;return r};window.__lazycatPages.ready=()=>performance.now()>window.__waitUntil&&window.__savedReady();true");
            var turn=view.TurnFromPointerAsync(1);await Wait(()=>overlay.IsVisible||!view.IsTurning);
            Program.Check(overlay.IsVisible&&!turn.IsCompleted
                &&await Web().InvokeReadingScript("window.__waitUntil===0||performance.now()<window.__waitUntil")=="true",
                "Maximized pointer turn starts while the target is still preparing");
            await turn;Program.Check(view.PageIndex==1&&!view.IsNativeContentHidden,"Slow target commits exactly once and reveals native content");
            await Web().InvokeReadingScript("window.__lazycatPages.show=window.__savedShow;window.__lazycatPages.ready=window.__savedReady;true");
            await view.JumpPageAsync(0);var first=view.TurnAsync(1);await Wait(()=>view.PageIndex==1&&view.IsTurning);
            var quiet=false;var blank=false;var timer=new Avalonia.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(5)};
            timer.Tick+=(_,_)=>
            {
                quiet|=typeof(EpubReaderView).GetField("pointerPreviewCancellation",flags)!.GetValue(view) is not null;
                blank|=overlay.IsVisible&&!overlay.ContentReady&&!overlay.UseCurrentImageForPreview&&view.IsNativeContentHidden;
            };
            timer.Start();try{await Task.WhenAll(first,view.TurnFromPointerAsync(1));}finally{timer.Stop();}
            Program.Check(view.PageIndex==2&&!quiet&&blank,"A mouse click queued during animation uses the blank preview without the held-input wait");
            await view.JumpPageAsync(0);first=view.TurnAsync(1);
            // Queue during the visible motion so the held input has not already
            // passed its quiet deadline by the time the first animation ends.
            await Wait(()=>view.PageIndex==1&&view.IsTurning&&overlay.IsVisible&&overlay.Progress>=.65);
            var held=view.TurnAsync(1);await Wait(()=>typeof(EpubReaderView).GetField("pointerPreviewCancellation",flags)!.GetValue(view) is not null);
            await Task.WhenAll(first,held,view.TurnFromPointerAsync(1));
            Program.Check(view.PageIndex==3&&!view.IsNativeContentHidden,"A click interrupts an already waiting held-input preview without dropping either command");
            Program.Check(LazyCat.Core.ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Responsive turns release every temporary snapshot");return;
        }
        view.Notice+=message=>Console.WriteLine("NOTICE "+message);
        foreach(var source in new[]{Program.Fixture("maximized-text"),Program.SamplePath}.Where(s=>s is not null))
        {
            window.WindowState=WindowState.Normal;await Task.Delay(180);await view.SetWideAsync(false);
            await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[source])!;
            foreach(var maximized in new[]{false,true})
            foreach(var wide in new[]{false,true})
            {
                window.WindowState=maximized?WindowState.Maximized:WindowState.Normal;
                await Task.Delay(180);await Layout();await view.SetWideAsync(wide);
                for(var round=0;round<3;round++)
                {
                    await view.NavigateAsync(0);await view.JumpPageAsync(0);await Layout();
                    var watch=Stopwatch.StartNew();double? visual=null;
                    void Changed(object? sender,AvaloniaPropertyChangedEventArgs e){if(e.Property==Visual.IsVisibleProperty&&overlay.IsVisible)visual??=watch.Elapsed.TotalMilliseconds;}
                    overlay.PropertyChanged+=Changed;
                    try
                    {
                        await Web().InvokeReadingScript("for(const type of ['pointerdown','pointerup'])document.body.dispatchEvent(new PointerEvent(type,{bubbles:true,cancelable:true,pointerType:'mouse',pointerId:77,button:0,clientX:innerWidth/2,clientY:innerHeight/2}));true");
                        await Wait(()=>typeof(EpubReaderView).GetField("turnCompletion",flags)!.GetValue(view) is null&&(view.PageIndex>0||view.ChapterIndex>0));
                        Console.WriteLine($"CLICK source={(source==Program.SamplePath?"sample":"text")} max={maximized} wide={wide} round={round} client={window.ClientSize} viewport={Web().Bounds.Size} first={visual:0.0} total={watch.Elapsed.TotalMilliseconds:0.0}");
                        Program.Check(visual is not null&&!view.IsNativeContentHidden,"Actual mouse route starts and completes an animated turn");
                    }
                    finally{overlay.PropertyChanged-=Changed;}
                }
            }
        }
    }
}
