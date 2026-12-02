using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task InputSyncChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        object? Call(string name,params object?[] args)=>typeof(MainWindow).GetMethods(flags).Single(m=>m.Name==name&&m.GetParameters().Length==args.Length).Invoke(window,args);
        async Task Wait(Func<bool> done){for(var i=0;i<2000;i++){if(done())return;await Task.Delay(10);}throw new TimeoutException("Input sync: "+view.BookPageCountError);}
        async Task Settle(){await view.WaitForLayoutAsync();await Wait(()=>view.Interaction.CanNavigate&&!view.IsCountingBookPages);await Task.Delay(70);}
        async Task NativeKey(string key)=>await web().InvokeReadingScript("document.body.dispatchEvent(new KeyboardEvent('keydown',{bubbles:true,cancelable:true,key:'"+key+"'}));true");
        async Task Mouse(string phase,string target="document.body")=>await web().InvokeReadingScript(target+".dispatchEvent(new PointerEvent('"+phase+"',{bubbles:true,cancelable:true,pointerType:'mouse',pointerId:73,button:0,clientX:innerWidth/2,clientY:innerHeight/2}));true");
        var failures=new List<string>();
        void Probe(bool ok,string label){Console.WriteLine("INPUT_SYNC "+ok+" "+label);if(ok)Program.Check(true,label);else failures.Add(label);}
        var path=Program.Fixture("input-sync");
        await (Task)Call("OpenFilePath",path)!;await view.SetWideAsync(false);await view.SetVerticalAsync(false);await Settle();view.TurnAnimationEnabled=false;
        var area=window.FindControl<Grid>("ReaderArea")!;
        ContextMenu Menu()
        {
            Call("ShowFileContextMenu",area,Call("CurrentOperationTarget"));
            return (ContextMenu)typeof(MainWindow).GetField("activeContextMenu",flags)!.GetValue(window)!;
        }
        void ManagedKey(bool handled=false)=>Call("OnGlobalKeyDown",window,new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=view,Key=Key.Right,Handled=handled});

        await web().InvokeReadingScript("document.body.setAttribute('contenteditable','false');true");
        var page=view.PageIndex;await Mouse("pointerdown");await Mouse("pointerup");await Task.Delay(350);await Settle();
        Probe(view.PageIndex==page+1,"Explicitly noneditable EPUB content accepts mouse navigation");
        page=view.PageIndex;await NativeKey("ArrowRight");await Task.Delay(350);await Settle();
        Probe(view.PageIndex==page+1,"Explicitly noneditable EPUB content accepts arrow navigation");
        await web().InvokeReadingScript("document.body.setAttribute('contenteditable','true');true");
        page=view.PageIndex;await Mouse("pointerdown");await Mouse("pointerup");await NativeKey("ArrowRight");await Task.Delay(150);
        Probe(view.PageIndex==page,"Editable publisher controls keep their pointer and arrow input");
        await web().InvokeReadingScript("document.body.removeAttribute('contenteditable');window.__lazycatPointer.cancel();true");Call("CancelReadingPan");
        using(var pointer=new Avalonia.Input.Pointer(731,PointerType.Mouse,true))
        {
            var position=web().TranslatePoint(new Point(web().Bounds.Width/2,web().Bounds.Height/2),window)!.Value;
            page=view.PageIndex;
            area.RaiseEvent(new PointerPressedEventArgs(area,pointer,window,position,0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,1));
            await Mouse("pointerup","document.getElementById('next')");await Task.Delay(350);await Settle();
            Probe(view.PageIndex==page+1,"A host-owned press may finish over a link after native handoff");
            Call("CancelReadingPan");
        }
        page=view.PageIndex;await Mouse("pointerup","document.getElementById('next')");await Task.Delay(100);
        Probe(view.PageIndex==page,"An unmatched link release never creates a page turn");
        page=view.PageIndex;ManagedKey(handled:true);await Task.Delay(350);await Settle();
        Probe(view.PageIndex==page,"A handled host key never produces another page command");
        var menu=Menu();page=view.PageIndex;ManagedKey();await Task.Delay(350);await Settle();
        Probe(view.PageIndex==page,"An open reader menu keeps managed arrow keys");
        page=view.PageIndex;await NativeKey("ArrowRight");await Task.Delay(350);await Settle();
        Probe(view.PageIndex==page,"An open reader menu blocks background native arrow commands");menu.Close();

        page=view.PageIndex;ManagedKey();await Task.Delay(350);await Settle();
        Probe(view.PageIndex==page+1,"Fresh managed arrow input resumes after closing the menu");
        Probe(window.FindControl<Button>("TextDirectionButton") is null,"The navigation bar omits the writing-direction button");
        menu=Menu();
        Probe(!menu.Items.OfType<MenuItem>().Any(item => item.Header?.ToString() is "单页" or "双页"
            || item.Header?.ToString()?.StartsWith("文本方向：") == true), "The reading menu omits layout and writing direction");
        menu.Close();
        await (Task)Call("OpenFilePath",Program.Fixture("input-sync-other"))!;await Settle();
        foreach(var mode in new[]{false,true})
        {
            await view.SetVerticalAsync(mode);await view.SetWideAsync(false);await Settle();await view.JumpPageAsync(2);await Settle();
            page=view.PageIndex;await NativeKey(mode?"ArrowLeft":"ArrowRight");await Task.Delay(250);await Settle();
            Probe(view.PageIndex==page+1,"Native arrows follow effective writing direction: vertical="+mode);
            page=view.PageIndex;ManagedKey();await Task.Delay(250);await Settle();
            Probe(view.PageIndex==page+(mode?-1:1),"Managed arrows follow the same writing direction: vertical="+mode);
            page=view.PageIndex;await Mouse("pointerdown");await Mouse("pointerup");await Task.Delay(250);await Settle();
            Probe(view.PageIndex==page+(mode?-1:1),"Mouse navigation follows the same writing direction: vertical="+mode);
        }
        await view.SetVerticalAsync(false);await Settle();
        var input=window.FindControl<TextBox>("PageJumpInput")!;window.Activate();input.Focus();await Wait(()=>input.IsFocused);input.Text="4";
        window.FindControl<Button>("PageJumpButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait(()=>view.CurrentBookPage==4&&view.Interaction.CanNavigate);await Task.Delay(100);
        Probe(!input.IsFocused,"A successful numeric jump returns focus to reading for subsequent arrow keys");
        view.Clear();
        Program.Check(failures.Count==0,"EPUB input and direction synchronization: "+string.Join("; ",failures));
    }
}
