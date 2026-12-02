using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

public partial class DesktopChecks
{
    private static async Task TurnBoundaryChecks(MainWindow window,EpubReaderView view)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[Program.Fixture("boundaries")])!;
        var overlay=view.GetVisualDescendants().OfType<PageTurnOverlay>().Single();
        async Task Wait(Func<bool> done)
        {for(var i=0;i<1000;i++){if(done())return;await Task.Delay(10);}throw new Exception("Boundary animation timeout");}
        foreach(var wide in new[]{false,true})
        {
            await view.SetWideAsync(wide);await view.FirstPageAsync();view.TurnAnimationEnabled=OperatingSystem.IsMacOS()||OperatingSystem.IsWindows();
            async Task Blocked(int direction,string label)
            {
                var start=(view.ChapterIndex,view.PageIndex);var animated=false;
                var tasks=Enumerable.Range(0,6).Select(_=>view.TurnAsync(direction)).ToArray();
                var all=Task.WhenAll(tasks);
                do
                {
                    animated|=overlay.IsVisible||view.IsNativeContentHidden||ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")>0;
                    if(!all.IsCompleted)await Task.Delay(5);
                }while(!all.IsCompleted);
                await all;
                Program.Check(!animated&&!view.IsTurning&&start==(view.ChapterIndex,view.PageIndex),label+", wide="+wide);
            }
            await Blocked(-1,"EPUB first page rejects repeated previous without animation, native hiding or snapshots");
            await view.LastPageAsync();await Blocked(1,"EPUB last page rejects repeated next without animation, native hiding or snapshots");
            if(wide)continue;
            await view.FirstPageAsync();await view.TurnAsync(1);
            var animationStarts=0;
            void CountStarts(object? sender,Avalonia.AvaloniaPropertyChangedEventArgs e)
            {if(e.Property==Avalonia.Visual.IsVisibleProperty&&overlay.IsVisible)animationStarts++;}
            overlay.PropertyChanged+=CountStarts;
            var arrival=view.TurnAsync(-1);await Wait(()=>overlay.IsVisible||arrival.IsCompleted);
            var extra=view.TurnAsync(-1);await Task.WhenAll(arrival,extra);
            overlay.PropertyChanged-=CountStarts;
            Program.Check(animationStarts==1&&!view.CanTurnPrevious&&!overlay.IsVisible&&!view.IsNativeContentHidden,"EPUB queued outward input settles at first page using its platform presentation, wide="+wide);
            // Boundary filtering must retain an opposite command in the same burst.
            await Task.WhenAll(view.TurnAsync(-1),view.TurnAsync(-1),view.TurnAsync(1));
            Program.Check(view.CanTurnPrevious,"EPUB valid reverse command remains accepted, wide="+wide);
        }
        view.Clear();
        Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"EPUB boundary checks release all animation frames");
    }
}
