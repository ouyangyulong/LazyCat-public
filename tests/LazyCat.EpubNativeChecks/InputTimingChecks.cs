using LazyCat.Services;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LazyCat;
using LazyCat.Controls;

public partial class DesktopChecks
{
    private static async Task InputTimingChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[Program.Fixture("input-timing")])!;
        var step=Environment.GetCommandLineArgs().Contains("--input-wide")?2:1;
        await view.SetWideAsync(step==2);await view.JumpPageAsync(0);
        var area=window.FindControl<Grid>("ReaderArea")!;
        var effect=(PageTurnOverlay)typeof(EpubReaderView).GetField("pageTurn",flags)!.GetValue(view)!;
        async Task Wait(Func<bool> done){for(var i=0;i<400;i++){if(done())return;await Task.Delay(5);}throw new Exception("Input phase timeout");}
        using var pointer=new Avalonia.Input.Pointer(198,PointerType.Mouse,true);
        var point=Web().TranslatePoint(new Point(Web().Bounds.Width/2,Web().Bounds.Height/2),window)!.Value;
        void Managed(bool down)
        {
            if(down)area.RaiseEvent(new PointerPressedEventArgs(area,pointer,window,point,0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,1));
            else area.RaiseEvent(new PointerReleasedEventArgs(area,pointer,window,point,1,
                new PointerPointProperties(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
        }
        async Task Native(string phase)
        {
            await Web().InvokeReadingScript("document.body.dispatchEvent(new PointerEvent('"+phase+"',{bubbles:true,cancelable:true,pointerType:'mouse',pointerId:73,button:0,clientX:innerWidth/2,clientY:innerHeight/2}));true");
            await Task.Delay(15);
        }
        var failed=new List<string>();
        async Task Finish(string name,int expected,Task turn)
        {
            await turn;await Task.Delay(50);await Wait(()=>!view.IsTurning);
            expected*=step;
            var ok=view.PageIndex==expected;Console.WriteLine($"INPUT {name} expected={expected} actual={view.PageIndex} ok={ok}");
            if(!ok)failed.Add(name);
        }
        var first=view.TurnAsync(1);await Wait(()=>effect.IsVisible);
        Managed(true);Managed(false);await Finish("managed click during animation",2,first);
        await view.JumpPageAsync(0);
        first=view.TurnAsync(1);await Wait(()=>effect.IsVisible);
        Managed(true);await first;await Native("pointerup");
        await Finish("press on animation, release on native page",2,Task.CompletedTask);
        await view.JumpPageAsync(0);
        await Native("pointerdown");Managed(false);
        await Finish("press on native page, release on host",1,Task.CompletedTask);
        await Web().InvokeReadingScript("window.__lazycatPointer.cancel();true");
        await view.JumpPageAsync(0);
        await Native("pointerdown");first=view.TurnAsync(1);await Wait(()=>view.IsNativeContentHidden);
        await Web().InvokeReadingScript("dispatchEvent(new Event('blur'));true");await Task.Delay(15);Managed(false);
        await Finish("native hiding transfers a held press instead of canceling it",2,first);
        await view.JumpPageAsync(0);
        await Web().InvokeReadingScript("window.__savedReady=window.__lazycatPages.ready;window.__inputReadyAt=performance.now()+220;window.__lazycatPages.ready=()=>performance.now()>window.__inputReadyAt&&window.__savedReady();true");
        first=view.TurnAsync(1);await Wait(()=>view.PageIndex==step);
        Managed(true);Managed(false);var second=view.TurnAsync(1);
        await Finish("click and command during target readiness",3,Task.WhenAll(first,second));
        await Web().InvokeReadingScript("window.__lazycatPages.ready=window.__savedReady;true");
        var navigation=view.NavigateAsync(1);Managed(true);Managed(false);
        await Finish("click during chapter initialization is rejected",0,navigation);
        Program.Check(failed.Count==0,"Input phases retain all complete clicks: "+string.Join(", ",failed));
    }
}
