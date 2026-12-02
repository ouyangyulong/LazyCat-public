using System.Collections;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task FlowFramePrefetchChecks(MainWindow window, EpubReaderView view, Func<NativeWebView> web)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var real = Program.SamplePath is not null;
        var single = Environment.GetCommandLineArgs().Contains("--flow-frame-single");
        window.WindowState = WindowState.FullScreen;
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [Program.SamplePath ?? FrameFixture(420)])!;
        await view.SetWideAsync(!single);
        await view.WaitForLayoutAsync();
        object Field(string name) => typeof(EpubReaderView).GetField(name, flags)!.GetValue(view)!;
        var cache = (IDictionary)Field("flowTurnLeaves");
        long Hits() => (long)Field("flowTurnFrameHits");
        long Captures() => (long)Field("turnFrameCaptures");
        var overlay = (PageTurnOverlay)Field("pageTurn");
        var step = single ? 1 : 2;
        async Task Wait(Func<bool> ready, int timeout, string reason)
        {
            var clock = Stopwatch.StartNew();
            while (!ready() && clock.ElapsedMilliseconds < timeout) await Task.Delay(20);
            if (!ready()) throw new TimeoutException($"Flow prefetch: {reason}, chapter={view.ChapterIndex} page={view.PageIndex} cache={cache.Count}");
        }
        async Task Turn(int direction, string phase, bool pointer = false)
        {
            var clock = Stopwatch.StartNew();
            long first = -1;
            var move = pointer ? view.TurnFromPointerAsync(direction) : view.TurnAsync(direction);
            while (!move.IsCompleted)
            {
                if (first < 0 && overlay.IsVisible && overlay.Progress > 0) first = clock.ElapsedMilliseconds;
                await Task.Delay(1);
            }
            await move;
            Console.WriteLine($"FLOW_PREFETCH {phase} direction={direction} first={first}ms total={clock.ElapsedMilliseconds}ms chapter={view.ChapterIndex} page={view.PageIndex}");
        }
        if (real)
        {
            var args = Environment.GetCommandLineArgs();
            var from = Array.IndexOf(args,"--flow-frame-chapter");
            var firstChapter = from >= 0 ? int.Parse(args[from + 1], System.Globalization.CultureInfo.InvariantCulture) : 0;
            var sameChapter = false;
            var crossChapter = false;
            for (var chapter = firstChapter; chapter < Math.Min(firstChapter + 8, view.Document!.Spine.Count - 1) && !(sameChapter && crossChapter); chapter++)
            {
                await view.NavigateAsync(chapter);
                if (view.Document.PresentationAt(chapter).Layout != EpubLayout.Reflowable) continue;
                foreach (var crossing in new[] { false, true })
                {
                    if (crossing ? crossChapter : sameChapter || view.PageCount < step * 3) continue;
                    await view.JumpPageAsync(crossing ? Math.Max(0, view.PageCount - step) : step);
                    var clock = Stopwatch.StartNew();
                    while (cache.Count < step * 2 && clock.ElapsedMilliseconds < 2400) await Task.Delay(25);
                    if (cache.Count < step * 2) continue;
                    var hits = Hits(); var captures = Captures();
                    await Turn(1, crossing ? "real-cross" : "real-same");
                    if (Hits() != hits + 2 || Captures() != captures) continue;
                    if (crossing) crossChapter = view.ChapterIndex == chapter + 1;
                    else sameChapter = view.ChapterIndex == chapter;
                    await Turn(-1, "real-reverse", true);
                    typeof(EpubReaderView).GetMethod("ClearFlowTurnFrames", flags)!.Invoke(view, null);
                    typeof(EpubReaderView).GetMethod("ClearRetainedTurnFrame", flags)!.Invoke(view, null);
                    await Turn(1, crossing ? "real-cross-cold" : "real-same-cold");
                }
            }
            Program.Check(sameChapter || crossChapter, $"Live book cached turns (same chapter {sameChapter}, cross chapter {crossChapter})");
            return;
        }

        await Wait(() => view.TotalPages > step * 4 && view.Interaction.CanNavigate, 12000, "book index");
        await view.JumpPageAsync(step);
        typeof(EpubReaderView).GetMethod("ClearFlowTurnFrames", flags)!.Invoke(view, null);
        await Turn(1, "cold");
        await Turn(-1, "cold");
        await Wait(() => cache.Count == step * 3, 12000, "same-chapter window");
        var baseline = Captures(); var warmed = Hits();
        var startingPage = view.PageIndex;
        await Turn(1, "same-chapter");
        await Turn(-1, "same-chapter-reverse", true);
        Program.Check(view.ChapterIndex == 0 && view.PageIndex == startingPage && Captures() == baseline && Hits() == warmed + 4,
            "A warmed same-chapter turn and an immediate reversal reuse both groups without capturing");

        // Gate readiness for the next page of the existing native document only.
        await web().InvokeReadingScript($"window.__nativeReady=window.__lazycatPages.ready;window.__lazycatPages.ready=()=>window.__lazycatPages.state().index<{startingPage + step}&&window.__nativeReady();true");
        var pending = view.TurnAsync(1);
        try
        {
            await Wait(() => overlay.IsVisible && overlay.Progress == 1, 1400, "animation while native readiness is blocked");
            Program.Check(!pending.IsCompleted && view.IsNativeContentHidden && overlay.IncomingLeft is not null,
                "Prepared same-chapter animation finishes before native text is ready");
        }
        finally
        {
            await web().InvokeReadingScript("window.__lazycatPages.ready=window.__nativeReady;true");
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Program.Check(view.PageIndex == startingPage + step && !view.IsNativeContentHidden, "Native text reveals once at the prepared target");

        var finalGroup = view.PageCount - step;
        await view.JumpPageAsync(finalGroup);
        await Wait(() => cache.Count == step * 3, 12000, "cross-chapter window");
        baseline = Captures(); warmed = Hits();
        await Turn(1, "cross-chapter", true);
        Program.Check(view.ChapterIndex == 1 && view.PageIndex == 0 && Captures() == baseline && Hits() == warmed + 2,
            "Prepared cross-chapter turn uses the new chapter's first group before native navigation");
        await Turn(-1, "cross-chapter-reverse");
        Program.Check(view.ChapterIndex == 0 && view.PageIndex == finalGroup && Captures() == baseline && Hits() == warmed + 4,
            "A cross-chapter reversal reuses the previous chapter's last group");

        await web().InvokeReadingScript("document.body.setAttribute('style','background-color:#f5e3c5!important');true");
        baseline = Captures();
        await Turn(-1, "live-style-changed");
        Program.Check(Captures() > baseline, "A live chapter style change requires a fresh animation source");

        view.SetAppearance(view.Appearance with { Size = view.Appearance.Size + 2 });
        Program.Check(cache.Count == 0, "Changing global typography immediately drops the old prepared layout");
        view.Clear();
        await Wait(() => ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-prefetch-native-estimate") == 0
            && ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot") == 0, 5000, "release native host and bitmap leases");
        Program.Check(cache.Count == 0, "Closing releases the prepared flow frames and the staging WebView");
    }
}
