using LazyCat.Services;
using System.Reflection;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;

public partial class DesktopChecks
{
    private static async Task LatencyChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        var source=Program.SamplePath!;
        var copy=Path.Combine(Program.Root,"local-copy.epub");
        File.Copy(source,copy);
        var hash=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source));
        foreach(var (label,path) in new[]{("provider",source),("local",copy)})
        foreach(var height in new[]{850d,1150d})
        {
            window.Height=height;await Task.Delay(150);
            await (Task)typeof(MainWindow).GetMethod("OpenFilePath",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,[path])!;
            for(var round=0;round<3;round++)
            {
                await view.NavigateAsync(Math.Min(5+round*3,view.Document!.Spine.Count-2));
                await view.JumpPageAsync(view.PageCount-1);
                Console.WriteLine($"PROFILE_BEGIN {label} requestedHeight={height} actualViewport="+await Web().InvokeReadingScript("innerWidth+'x'+innerHeight")+$" counting={view.IsCountingBookPages}");
                var watch=System.Diagnostics.Stopwatch.StartNew();await view.TurnAsync(1);
                Console.WriteLine($"PROFILE {label} height={height} round={round} next={watch.ElapsedMilliseconds}");
                watch.Restart();await view.TurnAsync(-1);
                Console.WriteLine($"PROFILE {label} height={height} round={round} previous={watch.ElapsedMilliseconds}");
                Program.Check(!view.IsTurning&&!view.IsNativeContentHidden,"Timed turn finishes and reveals native content");
            }
        }
        Program.Check(hash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source))),"Profile leaves provider source unchanged");
    }
    private static async Task PointerChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        async Task Wait(Func<bool> done){for(var i=0;i<150;i++){if(done())return;await Task.Delay(40);}throw new Exception("Pointer route timeout");}
        async Task Send(string phase,int button=0,int dx=0,string target="document.body",string extra="")
        {
            await Web().InvokeReadingScript($"{target}.dispatchEvent(new PointerEvent('{phase}',{{bubbles:true,cancelable:true,pointerType:'mouse',pointerId:7,button:{button},clientX:innerWidth/2+{dx},clientY:innerHeight/2,{extra}}}));true");
            await Task.Delay(30);
        }
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        ContextMenu? Menu()=>(ContextMenu?)typeof(MainWindow).GetField("activeContextMenu",flags)!.GetValue(window);
        await view.JumpPageAsync(0);
        for(var i=0;i<200&&await Web().InvokeReadingScript("window.__lazycatPages.state().settled")!="true";i++)await Task.Delay(30);
        await Web().InvokeReadingScript("window.__lazycatPages.flush();window.__paginationWrites=0;const s=Array.from(document.querySelectorAll('style')).find(s=>s.textContent.includes('column-fill:auto'));new MutationObserver(()=>window.__paginationWrites++).observe(s,{childList:true,characterData:true,subtree:true});true");
        Program.Check(await Web().InvokeReadingScript("getComputedStyle(document.getElementById('p0')).cursor==='default' && (getComputedStyle(document.getElementById('p0')).userSelect==='none' || getComputedStyle(document.getElementById('p0')).webkitUserSelect==='none')")=="true",
            "EPUB text uses the ordinary pointer and disables selection");
        Program.Check(await Web().InvokeReadingScript("getComputedStyle(document.getElementById('next')).cursor==='pointer'")=="true",
            "EPUB links retain their clickable pointer");
        var effect=(PageTurnOverlay)typeof(EpubReaderView).GetField("pageTurn",flags)!.GetValue(view)!;
        await Send("pointerdown");await Task.Delay(320);
        Program.Check(view.PageIndex==0&&!view.IsTurning,"Holding a left click does not submit a page turn before release");
        await Send("pointerup");
        await Wait(()=>effect.IsVisible);Program.Check(true,"Native left click reaches shared animated next-page command");
        await Wait(()=>!view.IsTurning);Program.Check(view.PageIndex==1,"Left click advances exactly once");
        Program.Check(await Web().InvokeReadingScript("window.__paginationWrites")=="0","A settled within-chapter turn does not rewrite the pagination stylesheet");
        await Send("pointerdown",2);await Send("pointerup",2);
        await Wait(()=>effect.IsVisible);Program.Check(true,"Native short right click reaches shared animated previous-page command");
        await Wait(()=>!view.IsTurning);Program.Check(view.PageIndex==0&&Menu()?.IsOpen!=true,"Short right click goes back without a menu");
        await Send("pointerdown");await Send("pointerup");await Wait(()=>effect.IsVisible);
        await Send("pointerdown");await Wait(()=>!view.IsTurning);await Send("pointerup");
        await Wait(()=>!view.IsTurning&&view.PageIndex==2);
        Program.Check(true,"Completing a previous animation does not cancel the next held pointer press");
        await view.JumpPageAsync(0);
        await Send("pointerdown",2);await Task.Delay(230);
        Program.Check(await Web().InvokeReadingScript("""
            (()=>{const ring=document.querySelector('[data-lazycat-hold-feedback]'),strokes=ring?.querySelectorAll('circle');
            return !!ring&&ring.localName==='svg'&&ring.getBoundingClientRect().width===20&&strokes.length===4
              &&getComputedStyle(strokes[0]).strokeWidth==='7px'&&getComputedStyle(strokes[1]).strokeWidth==='5px'
              &&getComputedStyle(strokes[3]).stroke==='rgb(255, 255, 255)'&&parseFloat(getComputedStyle(strokes[3]).strokeDasharray)>0})()
            """)=="true","EPUB uses the shared 20-point outlined ring with a white elapsed arc");
        await Wait(()=>Menu()?.IsOpen==true);
        Program.Check(view.PageIndex==0,"Right hold opens application menu without turning");
        Program.Check(await Web().InvokeReadingScript("!document.querySelector('[data-lazycat-hold-feedback]')")=="true","Opening the menu clears the ring");
        await Send("pointerup",2);await Task.Delay(300);
        Program.Check(Menu()?.IsOpen==true&&view.PageIndex==0,"Releasing a held right button does not navigate or reopen menu");
        Menu()!.Close();await Task.Delay(80);
        await Send("pointerdown",2);await Send("pointermove",2,15);await Task.Delay(700);await Send("pointerup",2,15);
        Program.Check(Menu()?.IsOpen!=true&&!view.IsTurning&&view.PageIndex==0,"Dragging cancels both click and long-hold menu");
        await Send("pointerdown",2);await Send("pointercancel",2);await Task.Delay(700);
        Program.Check(Menu()?.IsOpen!=true&&view.PageIndex==0,"Canceled native gesture cannot open a delayed menu");
        await Send("pointerdown",0,0,"document.getElementById('remote')");await Send("pointerup",0,0,"document.getElementById('remote')");
        Program.Check(!view.IsTurning&&view.PageIndex==0,"Publisher links retain their left-pointer handling");
        await Send("pointerdown",0,0,"document.body","ctrlKey:true");await Send("pointerup");
        Program.Check(!view.IsTurning&&view.PageIndex==0,"Modified pointer input does not turn pages");
        await Send("pointerdown",2);await Web().InvokeReadingScript("dispatchEvent(new Event('blur'));true");await Task.Delay(700);
        Program.Check(Menu()?.IsOpen!=true,"Native focus loss cancels pending hold");
        await SharedManagedPointerChecks(window);
    }
}
