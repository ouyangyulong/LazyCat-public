using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task TurnFrameResourceChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        async Task Wait(Func<bool> done){for(var i=0;i<3000;i++){if(done())return;await Task.Delay(5);}throw new TimeoutException("Frame resource check");}
        long Bytes(string category)=>ResourceBudget.Shared.Snapshot().GetValueOrDefault(category);
        async Task<(IDisposable Owner,IImage Image,long Peak)> Capture(string name,CancellationToken token=default)
        {
            var task=(Task)typeof(EpubReaderView).GetMethod(name,flags)!.Invoke(view,[token])!;
            long peak=Bytes("webview2-capture-input");
            while(!task.IsCompleted){await Task.Delay(2);peak=Math.Max(peak,Bytes("webview2-capture-input"));}
            await task;
            var lease=task.GetType().GetProperty("Result")!.GetValue(task)!;
            var frame=lease.GetType().GetProperty("Value")!.GetValue(lease)!;
            return((IDisposable)lease,(IImage)frame.GetType().GetProperty("Image")!.GetValue(frame)!,peak);
        }
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[Program.Fixture("frame-resources")])!;
        await view.SetWideAsync(true);await view.JumpPageAsync(2);
        await Wait(()=>view.TotalPages is not null&&!view.IsCountingBookPages);
        var before=Bytes("turn-snapshot");
        var current=await Capture("CaptureTurnFrameAsync");
        using(current.Owner)
        {
            Program.Check(current.Image is DrawingImage{Drawing:DrawingGroup group}&&group.Children.OfType<ImageDrawing>().Count()==2,
                "Windows spread borrows exactly two leaf images without allocating a composite bitmap");
            Program.Check(Bytes("webview2-capture-input")==0&&Bytes("turn-frame-layout")==65536,
                "Completed native input buffers release while a bounded layout owns its leaf leases");
            var legacy=await Capture("CaptureLeavesAsync");
            using(legacy.Owner)
            {
                var pixels=((Bitmap)legacy.Image).PixelSize;
                using var drawn=new RenderTargetBitmap(pixels,new Vector(96,96));
                using(var context=drawn.CreateDrawingContext())context.DrawImage(current.Image,new Rect(current.Image.Size),new Rect(drawn.Size));
                using var a=new MemoryStream();using var b=new MemoryStream();drawn.Save(a);((Bitmap)legacy.Image).Save(b);
                using var first=SkiaSharp.SKBitmap.Decode(a.ToArray());using var second=SkiaSharp.SKBitmap.Decode(b.ToArray());
                long difference=0;for(var y=0;y<first.Height;y++)for(var x=0;x<first.Width;x++)
                {var p=first.GetPixel(x,y);var q=second.GetPixel(x,y);difference+=Math.Abs(p.Red-q.Red)+Math.Abs(p.Green-q.Green)+Math.Abs(p.Blue-q.Blue)+Math.Abs(p.Alpha-q.Alpha);}
                var mean=difference/(double)(first.Width*first.Height*4);
                Console.WriteLine($"FRAME_COMPARE channelMeanError={mean:F4} parallelInputPeak={current.Peak} serialInputPeak={legacy.Peak}");
                Program.Check(mean<1,"Borrowed leaves preserve the legacy composite's paper, gutter and text pixels");
            }
        }
        Program.Check(Bytes("turn-snapshot")==before&&Bytes("turn-frame-layout")==0,"Releasing a spread returns every leaf and layout reservation");
        ResourceBudget.Shared.UpdatePressure(100,100,0);
        try
        {
            var serial=await Capture("CaptureTurnFrameAsync");
            using(serial.Owner)Program.Check(serial.Peak<current.Peak,"Memory pressure prepares leaves serially instead of doubling native input buffers");
        }
        finally{ResourceBudget.Shared.UpdatePressure(0,100,0);}
        using(var cancellation=new CancellationTokenSource())
        {
            using var occupied=await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Pixels,default);
            var task=Capture("CaptureTurnFrameAsync",cancellation.Token);
            await Wait(()=>ContentWorkScheduler.Shared.Snapshot().Any(lane=>lane.Lane=="pixels"&&lane.Waiting>0)||task.IsCompleted);cancellation.Cancel();
            try{var frame=await task;frame.Owner.Dispose();throw new Exception("Capture ignored cancellation");}
            catch(OperationCanceledException){Program.Check(true,"Cancellation drains native capture while its pixel decode waits behind another format's work");}
        }
        await Wait(()=>Bytes("webview2-capture-input")==0&&Bytes("turn-snapshot")==before&&Bytes("turn-frame-layout")==0);
        Program.Check(Bytes("webview2-capture-input")==0&&Bytes("turn-snapshot")==before&&Bytes("turn-frame-layout")==0,
            "Canceled parallel captures leave no native buffers or decoded pixels");
        using(var denied=ResourceBudget.Shared.Reserve("frame-check-budget",ResourceBudget.Shared.Limit-ResourceBudget.Shared.Used-1))
        {
            try{var frame=await Capture("CaptureTurnFrameAsync");frame.Owner.Dispose();throw new Exception("Capture ignored exhausted budget");}
            catch(ResourceLimitException){Program.Check(Bytes("webview2-capture-input")==0&&Bytes("turn-snapshot")==before,
                "Budget refusal happens before native allocation and leaves no pending frame buffers");}
        }
        var resizing=view.TurnFromPointerAsync(1);
        await Wait(()=>Bytes("webview2-capture-input")>0||resizing.IsCompleted);
        window.Width+=160;window.Height+=80;
        await resizing;await view.WaitForLayoutAsync();
        await Wait(()=>!view.IsTurning&&view.Interaction.CanTurn);
        Program.Check(!view.IsNativeContentHidden&&Bytes("webview2-capture-input")==0&&Bytes("turn-snapshot")==before&&Bytes("turn-frame-layout")==0,
            "A window resize during capture rejects stale geometry and drains all old frame owners");
        view.TurnAnimationEnabled=false;await view.TurnFromPointerAsync(1);
        Program.Check(Bytes("turn-snapshot")==before&&Bytes("turn-frame-layout")==0,"Disabled animation skips native frame creation and composition");
        view.TurnAnimationEnabled=true;var moving=view.TurnFromPointerAsync(1);
        var overlay=view.GetVisualDescendants().OfType<PageTurnOverlay>().Single();await Wait(()=>overlay.IsVisible);
        view.Clear();await moving;
        await Wait(()=>Bytes("webview2-capture-input")==0&&Bytes("turn-snapshot")==0&&Bytes("turn-frame-layout")==0);
        Program.Check(!view.IsTurning&&!view.IsNativeContentHidden&&Bytes("webview2-capture-input")==0&&Bytes("turn-snapshot")==0&&Bytes("turn-frame-layout")==0,
            "Clearing during animation releases native inputs, leaf frames and their layout after the canceled turn drains");
    }
}
