using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    // Diagnostic comparison, not a timing pass/fail benchmark. Uses the production
    // open, layout and discrete-click turn paths without editing the source EPUB.
    private static async Task FontTurnProfile(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        async Task Settle()
        {
            await view.WaitForLayoutAsync();
            var watch=Stopwatch.StartNew();
            while(view.IsCountingBookPages||!view.Interaction.CanChangeLayout)
            {if(watch.Elapsed.TotalSeconds>120)throw new TimeoutException("Profile settling");await Task.Delay(30);}
            await Task.Delay(200);
        }
        var path=Program.SamplePath??(Environment.GetCommandLineArgs().Contains("--static-profile")?FrameFixture():Program.Fixture("font-turn-profile"));
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[path])!;
        await Settle();
        var chapter=0;
        using(var zip=ZipFile.OpenRead(path))chapter=Enumerable.Range(0,view.Document!.Spine.Count)
            .OrderByDescending(i=>zip.GetEntry(view.Document.Spine[i])?.Length??0).First();
        await view.NavigateAsync(chapter);await view.SetWideAsync(true);await Settle();
        var overlay=(PageTurnOverlay)typeof(EpubReaderView).GetField("pageTurn",flags)!.GetValue(view)!;
        foreach(var full in new[]{false,true})
        foreach(var size in new[]{20m,36m,72m})
        {
            window.WindowState=full?WindowState.FullScreen:WindowState.Normal;
            if(!full){window.Width=1100;window.Height=800;}
            await Task.Delay(350);
            view.SetAppearance(view.Appearance with{Size=size,Vertical=false});await Settle();
            await view.JumpPageAsync(Math.Min(8,Math.Max(0,view.PageCount-8)));await Settle();
            foreach(var leaf in view.GetVisualDescendants().OfType<NativeWebView>())
                await leaf.InvokeReadingScript("window.__fontProfile={capture:[],first:[]};for(const [o,k] of [[window.__lazycat,'capture'],[window.__lazycatAnchor,'first']]){const f=o[k].__fontOriginal||o[k];o[k]=function(...a){const t=performance.now();try{return f.apply(this,a)}finally{window.__fontProfile[k].push(performance.now()-t)}};o[k].__fontOriginal=f}true");
            foreach(var animate in size==20?new[]{true,false}:new[]{true})
            for(var round=0;round<3;round++)
            {
                view.TurnAnimationEnabled=animate;
                var watch=Stopwatch.StartNew();var gaps=new List<double>();var samples=new List<(double Time,double Progress)>();
                var capturesBefore=(long)typeof(EpubReaderView).GetField("turnFrameCaptures",flags)!.GetValue(view)!;
                var reuseBefore=(long)typeof(EpubReaderView).GetField("turnFrameCacheHits",flags)!.GetValue(view)!;
                double firstFrame=-1;
                var turn=view.TurnFromPointerAsync(round%2==0?1:-1);double previous=watch.Elapsed.TotalMilliseconds;
                while(!turn.IsCompleted)
                {
                    await Task.Delay(5);var now=watch.Elapsed.TotalMilliseconds;
                    if(overlay.IsVisible){if(firstFrame<0)firstFrame=now;gaps.Add(now-previous);samples.Add((now,overlay.Progress));}
                    previous=now;
                }
                await turn;
                // The overlay receives smoothstep(.45), not the raw clock phase.
                var hold=samples.Where(s=>Math.Abs(s.Progress-.42525)<.001).ToArray();
                Console.WriteLine($"FONT_PROFILE full={full} size={size} animation={animate} round={round} chapter={view.ChapterIndex} page={view.PageIndex}/{view.PageCount} total={watch.ElapsedMilliseconds} firstFrame={firstFrame:0.0} captures={(long)typeof(EpubReaderView).GetField("turnFrameCaptures",flags)!.GetValue(view)!-capturesBefore} reused={(long)typeof(EpubReaderView).GetField("turnFrameCacheHits",flags)!.GetValue(view)!-reuseBefore} retainedPixels={ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")} uiGap={(gaps.Count>0?gaps.Max():0):0.0} hold45={(hold.Length>1?hold[^1].Time-hold[0].Time:0):0.0} viewport="+await web().InvokeReadingScript("innerWidth+'x'+innerHeight"));
                foreach(var leaf in view.GetVisualDescendants().OfType<NativeWebView>())
                    Console.WriteLine("FONT_JS "+await leaf.InvokeReadingScript("JSON.stringify(window.__fontProfile)"));
                Program.Check(!view.IsTurning&&!view.IsNativeContentHidden,"Profile turn releases its lock and reveals native content");
            }
        }
        view.Clear();
    }
}
