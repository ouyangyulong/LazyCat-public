using LazyCat.Services;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

public partial class DesktopChecks
{
    private static async Task HandoffGateChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var fullscreen=OperatingSystem.IsWindows()&&Environment.GetCommandLineArgs().Contains("--gate-fullscreen");
        if (fullscreen) window.WindowState=WindowState.FullScreen;
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[Program.Fixture("handoff-gate")])!;
        await view.SetWideAsync(Environment.GetCommandLineArgs().Contains("--gate-wide"));
        var effect=(PageTurnOverlay)typeof(EpubReaderView).GetField("pageTurn",flags)!.GetValue(view)!;
        async Task Wait(Func<bool> done){for(var i=0;i<1500;i++){if(done())return;await Task.Delay(5);}throw new Exception("Target gate timeout");}
        await view.JumpPageAsync(0);
        await web().InvokeReadingScript("window.__savedReady=window.__lazycatPages.ready;window.__gateUntil=performance.now()+1000;window.__lazycatPages.ready=()=>performance.now()>window.__gateUntil&&window.__savedReady();true");
        var turn=fullscreen ? view.TurnFromPointerAsync(1) : view.TurnAsync(1);
        if((bool)typeof(EpubReaderView).GetField("usePreparedTurnFrames",flags)!.GetValue(view)!)
        {
            await Task.Delay(430);
            Program.Check(!turn.IsCompleted&&!effect.IsVisible&&view.IsNativeContentHidden,
                "Prepared turns keep the old paper steady while a slow target is still preparing");
        }
        else
        {
            await Wait(()=>effect.IsVisible);await Task.Delay(430);
            Program.Check(!turn.IsCompleted&&effect.Progress>0&&effect.Progress<1,"A slow target keeps the source leaf turning without finishing onto its old snapshot");
        }
        await turn;Program.Check(view.PageIndex==view.DisplayPages&&!view.IsNativeContentHidden,"A prepared target completes its animation and reveals the live page");
        await web().InvokeReadingScript("window.__lazycatPages.ready=window.__savedReady;true");
        var premature=0;var polls=0;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(2)};
        timer.Tick+=(_,_)=>{if(effect.IsVisible){polls++;if(effect.Progress>=1&&ReferenceEquals(effect.CurrentLeft.Image,effect.IncomingLeft))premature++;}};
        timer.Start();
        try
        {
            for(var i=0;i<3;i++)
            {
                await view.NavigateAsync(0);await view.JumpPageAsync(view.PageCount-1);
                await view.TurnFromPointerAsync(1);Program.Check(view.ChapterIndex==1,"Forward cross-chapter click reaches the next chapter");
                await view.TurnFromPointerAsync(-1);Program.Check(view.ChapterIndex==0,"Backward cross-chapter click reaches the previous chapter");
            }
        }
        finally{timer.Stop();}
        Program.Check(polls>0&&premature==0,"Cross-chapter animations never finish with the previous page as their incoming frame");
        Program.Check(!view.IsTurning&&!view.IsNativeContentHidden&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Target-gated handoffs release frames and leave native content visible");
    }
}
