using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Transport;
using Avalonia.Threading;
using LazyCat;
using LazyCat.Controls;

public partial class DesktopChecks
{
    private static async Task HandoffProbe(MainWindow window,EpubReaderView view)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var source=Program.SamplePath??Program.Fixture("handoff");
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[source])!;
        await view.SetWideAsync(!Environment.GetCommandLineArgs().Contains("--handoff-single"));
        if(Program.SamplePath is not null)await view.NavigateAsync(Math.Min(10,view.Document!.Spine.Count-1));
        await view.JumpPageAsync(2);
        for(var i=0;i<1000&&view.TotalPages is null;i++)await Task.Delay(20);
        await Task.Delay(200);
        var underlay=(Image)typeof(EpubReaderView).GetField("pageUnderlay",flags)!.GetValue(view)!;
        var compositor=ElementComposition.GetElementVisual(underlay)!.Compositor;
        var watch=Stopwatch.StartNew();CompositionBatch? pending=null;
        var hiddenBeforeRender=0;var transitions=0;var wasHidden=false;
        void Changed(object? sender,AvaloniaPropertyChangedEventArgs e)
        {
            if(e.Property==Visual.IsVisibleProperty&&underlay.IsVisible)
            {
                pending=compositor.RequestCompositionBatchCommitAsync();
                Console.WriteLine($"HANDOFF {watch.Elapsed.TotalMilliseconds:F3} underlay-visible bounds={underlay.Bounds} rendered={pending.Rendered.IsCompleted}");
                _=pending.Rendered.ContinueWith(_=>Console.WriteLine($"HANDOFF {watch.Elapsed.TotalMilliseconds:F3} underlay-batch-rendered"),TaskScheduler.Default);
            }
        }
        underlay.PropertyChanged+=Changed;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(1)};
        timer.Tick+=(_,_)=>
        {
            var hidden=view.IsNativeContentHidden;
            if(hidden&&!wasHidden)
            {
                transitions++;
                if(pending is not null&&!pending.Rendered.IsCompleted)hiddenBeforeRender++;
                Console.WriteLine($"HANDOFF {watch.Elapsed.TotalMilliseconds:F3} native-hidden underlay={underlay.IsVisible} bounds={underlay.Bounds} rendered={pending?.Rendered.IsCompleted}");
            }
            wasHidden=hidden;
        };
        timer.Start();
        try
        {
            for(var i=0;i<8;i++)
            {
                Console.WriteLine($"HANDOFF turn={i} begin {watch.Elapsed.TotalMilliseconds:F3}");
                await view.TurnAsync(i<4?1:-1);await Task.Delay(70);
            }
            Console.WriteLine($"HANDOFF RESULT transitions={transitions} hidden-before-render={hiddenBeforeRender}");
            Program.Check(transitions>0,"Probe observed native hiding during animated turns");
            Program.Check(hiddenBeforeRender==0,"Native content remains visible until its replacement snapshot has rendered");
            Program.Check(!view.IsTurning&&!view.IsNativeContentHidden&&LazyCat.Core.ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,
                "Completed handoffs reveal native content and release temporary frames");
        }
        finally{timer.Stop();underlay.PropertyChanged-=Changed;}
    }
}
