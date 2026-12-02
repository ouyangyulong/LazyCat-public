using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

public partial class DesktopChecks
{
    private static async Task SharedManagedPointerChecks(MainWindow window)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        async Task Open(string path)=>await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[path])!;
        async Task Wait(Func<bool> done){for(var i=0;i<150;i++){if(done())return;await Task.Delay(40);}throw new Exception("Managed pointer timeout");}
        var area=window.FindControl<Grid>("ReaderArea")!;
        using var pointer=new Avalonia.Input.Pointer(94,PointerType.Mouse,true);
        void Send(bool pressed,bool right=false)
        {
            var position=area.TranslatePoint(new Point(area.Bounds.Width/2,area.Bounds.Height/2),window)!.Value;
            if(pressed)area.RaiseEvent(new PointerPressedEventArgs(area,pointer,window,position,0,
                new PointerPointProperties(right?RawInputModifiers.RightMouseButton:RawInputModifiers.LeftMouseButton,
                    right?PointerUpdateKind.RightButtonPressed:PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,1));
            else area.RaiseEvent(new PointerReleasedEventArgs(area,pointer,window,position,1,
                new PointerPointProperties(RawInputModifiers.None,right?PointerUpdateKind.RightButtonReleased:PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,right?MouseButton.Right:MouseButton.Left));
        }
        ContextMenu? Menu()=>(ContextMenu?)typeof(MainWindow).GetField("activeContextMenu",flags)!.GetValue(window);
        var txt=Path.Combine(Program.Root,"mouse.txt");
        File.WriteAllText(txt,string.Concat(Enumerable.Range(0,600).Select(i=>$"第{i}段 测试公共鼠标翻页、长按菜单与原文位置。\n")));
        await Open(txt);var text=window.FindControl<TextReaderView>("TextView")!;
        await Wait(()=>!text.Surface.IsLoading);var initial=text.Surface.Position;
        Send(true);Send(false);await Wait(()=>text.IsTurning);
        Program.Check(true,"TXT left click uses the shared animated page command");
        await Wait(()=>!text.IsTurning&&!text.Surface.IsLoading);Program.Check(text.Surface.Position>initial,"TXT shared left click advances source position");
        Send(true,true);Send(false,true);await Wait(()=>text.IsTurning);
        Program.Check(true,"TXT right click uses the shared animated page command");
        await Wait(()=>!text.IsTurning&&!text.Surface.IsLoading);Program.Check(text.Surface.Position==initial,"TXT shared right click restores the preceding page");
        Send(true,true);await Wait(()=>Menu()?.IsOpen==true);Send(false,true);
        Program.Check(text.Surface.Position==initial&&Menu()!.IsOpen,"TXT shared right hold opens menu without navigating");Menu()!.Close();
        var folder=Directory.CreateDirectory(Path.Combine(Program.Root,"pointer-images")).FullName;
        using(var image=new SkiaSharp.SKBitmap(200,300))
        {
            image.Erase(SkiaSharp.SKColors.SteelBlue);using var data=image.Encode(SkiaSharp.SKEncodedImageFormat.Png,100);
            foreach(var name in new[]{"01.png","02.png"}){using var file=File.Create(Path.Combine(folder,name));data.SaveTo(file);}
        }
        await Open(Path.Combine(folder,"01.png"));
        var session=(ReadingSession)typeof(MainWindow).GetField("reading",flags)!.GetValue(window)!;
        var effect=window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
        await Wait(()=>window.FindControl<Image>("PageImage")!.Source is not null&&!effect.IsVisible);
        Send(true);Send(false);await Wait(()=>session.Index==1&&!effect.IsVisible);
        Program.Check(true,"Image left click reaches the common pointer route");
        Send(true,true);Send(false,true);await Wait(()=>session.Index==0&&!effect.IsVisible);
        Program.Check(Menu()?.IsOpen!=true,"Image short right click goes back without opening menu");
        Send(true,true);await Wait(()=>Menu()?.IsOpen==true);Send(false,true);
        Program.Check(session.Index==0,"Image shared long hold opens menu without turning");Menu()!.Close();
        session.RightToLeft=true;typeof(MainWindow).GetMethod("GoToReadingPage",flags)!.Invoke(window,[1]);
        await Wait(()=>!effect.IsVisible);Send(true);Send(false);await Wait(()=>session.Index==0&&!effect.IsVisible);
        Program.Check(true,"Image adapter preserves reversed physical mouse direction");
    }
}
