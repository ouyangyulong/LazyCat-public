using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task FixedFramePrefetchChecks(MainWindow window,EpubReaderView view)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        if(Environment.GetCommandLineArgs().Contains("--fixed-frame-fullscreen"))window.WindowState=WindowState.FullScreen;
        var single = Environment.GetCommandLineArgs().Contains("--fixed-frame-single");
        const int sourceChapter = 2;
        var targetChapter = sourceChapter + (single ? 1 : 2);
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[Program.SamplePath??RasterComicFixture()])!;
        await view.SetWideAsync(!single);
        await view.NavigateAsync(sourceChapter);
        var leaves=(IDictionary)typeof(EpubReaderView).GetField("fixedTurnLeaves",flags)!.GetValue(view)!;
        var effect=(PageTurnOverlay)typeof(EpubReaderView).GetField("pageTurn",flags)!.GetValue(view)!;
        async Task Turn(int direction,string kind)
        {
            var clock=System.Diagnostics.Stopwatch.StartNew();long first=-1;
            var move=view.TurnAsync(direction);
            while(!move.IsCompleted)
            {
                if(first<0&&effect.IsVisible&&effect.Progress>0)first=clock.ElapsedMilliseconds;
                await Task.Delay(1);
            }
            await move;
            Console.WriteLine($"FIXED_PREFETCH {kind} direction={direction} first={first}ms total={clock.ElapsedMilliseconds}ms");
        }
        long Count(string name)=>(long)typeof(EpubReaderView).GetField(name,flags)!.GetValue(view)!;
        if(Environment.GetCommandLineArgs().Contains("--fixed-frame-fullscreen"))
        {
            typeof(EpubReaderView).GetMethod("ClearFixedTurnFrames",flags)!.Invoke(view,null);
            await Turn(1,"cold");await Turn(-1,"cold");
        }
        var watch=System.Diagnostics.Stopwatch.StartNew();
        while (leaves.Count<6&&watch.ElapsedMilliseconds<18000)await Task.Delay(20);
        var chapters = leaves.Keys.Cast<int>().ToArray();
        Program.Check(chapters.Length == 6 && (single
            ? Enumerable.Range(sourceChapter - 1, 3).All(chapters.Contains)
            : chapters.Order().SequenceEqual(Enumerable.Range(0, 6))),
            "The current, previous and next groups all have prepared leaf pixels within six pages");

        async Task<(IDisposable Owner,IImage Image)> Capture(string method)
        {
            var task=(Task)typeof(EpubReaderView).GetMethod(method,flags)!.Invoke(view,[CancellationToken.None])!;
            await task;
            var lease=task.GetType().GetProperty("Result")!.GetValue(task)??throw new InvalidOperationException("Missing prepared frame");
            var frame=lease.GetType().GetProperty("Value")!.GetValue(lease)!;
            return ((IDisposable)lease,(IImage)frame.GetType().GetProperty("Image")!.GetValue(frame)!);
        }
        var prepared=await Capture("BorrowFixedTurnFrameAsync");
        using(prepared.Owner)
        {
            var live=await Capture("CaptureTurnFrameAsync");
            using(live.Owner)
            {
                static SkiaSharp.SKBitmap Pixels(IImage source)
                {
                    using var frame=new RenderTargetBitmap(new PixelSize(160,112),new Vector(96,96));
                    using(var context=frame.CreateDrawingContext())context.DrawImage(source,new Rect(source.Size),new Rect(frame.Size));
                    using var bytes=new MemoryStream();frame.Save(bytes);
                    return SkiaSharp.SKBitmap.Decode(bytes.ToArray());
                }
                using var a=Pixels(prepared.Image);using var b=Pixels(live.Image);
                var error=a.Pixels.Zip(b.Pixels).Average(pair=>(Math.Abs(pair.First.Red-pair.Second.Red)
                    +Math.Abs(pair.First.Green-pair.Second.Green)+Math.Abs(pair.First.Blue-pair.Second.Blue))/3d);
                Program.Check(error<3,$"Prepared pixels match the same live spread (mean channel error {error:F2})");
            }
        }
        var captures=Count("turnFrameCaptures");var hits=Count("fixedTurnFrameHits");
        await Turn(1,"warm");
        Program.Check(view.ChapterIndex==targetChapter&&Count("turnFrameCaptures")==captures&&Count("fixedTurnFrameHits")==hits+2,
            "Turning forward borrows both page groups without capturing on the input path");
        await Turn(-1,"warm");
        Program.Check(view.ChapterIndex==sourceChapter&&Count("turnFrameCaptures")==captures&&Count("fixedTurnFrameHits")==hits+4,
            "An immediate reversal reuses the same prepared page groups without recapturing");

        // Block only the visible reader's new navigation. The warmed target
        // must animate to completion while the browser is still at the source.
        var origin = (EpubResourceServer)typeof(EpubReaderView).GetField("server", flags)!.GetValue(view)!;
        var listener = typeof(EpubResourceServer).GetField("server", flags)!.GetValue(origin)!;
        var respondField = listener.GetType().GetField("respond", flags)!;
        var respond = (Func<Uri, Stream, string?, CancellationToken, Task>)respondField.GetValue(listener)!;
        var targetPath = origin.Url(view.Document!.Spine[targetChapter]).AbsolutePath;
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task GatedResponse(Uri root, Stream stream, string? path, CancellationToken token)
        {
            if (path?.StartsWith(targetPath + "?lazycat-nav=", StringComparison.Ordinal) == true)
            {
                requested.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            await respond(root, stream, path, token);
        }
        respondField.SetValue(listener, (Func<Uri, Stream, string?, CancellationToken, Task>)GatedResponse);
        var delayed = view.TurnFromPointerAsync(1);
        try
        {
            await requested.Task.WaitAsync(TimeSpan.FromSeconds(3));
            watch.Restart();
            while (effect.Progress < 1 && !delayed.IsCompleted && watch.ElapsedMilliseconds < 1600) await Task.Delay(5);
            Program.Check(effect.IsVisible && effect.Progress == 1 && effect.IncomingLeft is not null
                && view.IsNativeContentHidden && view.ChapterIndex == sourceChapter && !delayed.IsCompleted,
                "A warmed target completes the animation while its native navigation is blocked");
            await Task.Delay(350);
            Program.Check(effect.IsVisible && effect.Progress == 1 && view.IsNativeContentHidden,
                "The finished target frame stays visible until native navigation can finish");
        }
        finally
        {
            release.TrySetResult();
            respondField.SetValue(listener, respond);
            await delayed.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Program.Check(view.ChapterIndex == targetChapter && !view.IsNativeContentHidden && !effect.IsVisible
            && Count("turnFrameCaptures") == captures && Count("fixedTurnFrameHits") == hits + 6,
            "Native handoff reveals the target without capturing or restarting the animation");
        view.SetAppearance(view.Appearance with { PageMargin=view.Appearance.PageMargin+2 });
        Program.Check(leaves.Count==0,"Changing appearance invalidates cached fixed-page pixels immediately");
        view.Clear();
        watch.Restart();
        while(ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-prefetch-native-estimate")>0&&watch.ElapsedMilliseconds<6000)await Task.Delay(10);
        Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-prefetch-native-estimate")==0
            &&ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Closing frees the warm-up host and cached bitmap owners");
    }
}
