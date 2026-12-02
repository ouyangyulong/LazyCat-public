using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task TurnKeyChecks(MainWindow window, EpubReaderView view, Func<NativeWebView> web)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        window.WindowState = WindowState.FullScreen;
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [Program.SamplePath ?? Program.Fixture("turn-keys")])!;
        await view.SetWideAsync(false);
        await view.WaitForLayoutAsync();
        if (Program.SamplePath is not null)
        {
            // Real books can start with a one-page cover or a short preface.
            // Use a chapter that can exercise the entire same-chapter burst.
            var count = view.Document!.Spine.Count;
            for (var chapter = 0; view.PageCount < 8 && chapter < count; chapter++)
            {
                await view.NavigateAsync(chapter);
                await view.WaitForLayoutAsync();
            }
            Program.Check(view.PageCount >= 8, "Real book has a chapter with enough pages for a full keyboard burst");
            await view.JumpPageAsync(0);
        }
        object? Field(string name) => typeof(EpubReaderView).GetField(name, flags)!.GetValue(view);
        var overlay = (PageTurnOverlay)Field("pageTurn")!;
        var footer = window.FindControl<TextBlock>("PageNumberText")!;
        bool Blank() => overlay.IsVisible && !overlay.ContentReady && !overlay.UseCurrentImageForPreview;
        bool Idle() => Field("turnCompletion") is null && !view.IsTurning;
        async Task Wait(Func<bool> ready, string description, int timeout = 6000)
        {
            var watch = Stopwatch.StartNew();
            while (!ready() && watch.ElapsedMilliseconds < timeout) await Task.Delay(6);
            if (!ready()) throw new TimeoutException($"Direction keys: {description}, page={view.PageIndex}, footer={footer.Text}");
        }
        Task<string?> Event(string type, string key, bool repeat = false) => web().InvokeReadingScript(
            $"document.body.dispatchEvent(new KeyboardEvent('{type}',{{key:'{key}',bubbles:true,cancelable:true,repeat:{(repeat ? "true" : "false")}}}));true");
        async Task Tap(string key = "ArrowDown")
        {
            await Event("keydown", key);
            await Event("keyup", key);
        }

        await Wait(() => view.TotalPages is > 6, "book numbering", Program.SamplePath is null ? 6000 : 45000);
        if (Environment.GetCommandLineArgs().Contains("--turn-keys-physical"))
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            window.Topmost = true;
            window.Activate();
            await Task.Delay(200);
            if (PrepareForeground() != window.TryGetPlatformHandle()?.Handle || !ReadingWebViewEnvironment.FocusReading(web()))
                throw new InvalidOperationException("The native keyboard test requires the focused reading window.");
            var beforeTaps = view.CurrentBookPage!.Value;
            for (var i = 0; i < 4; i++)
            {
                PrepareKey(0x28, 0, 1, IntPtr.Zero);
                try { await Task.Delay(28); }
                finally { PrepareKey(0x28, 0, 3, IntPtr.Zero); }
                await Task.Delay(55);
            }
            await Wait(() => view.CurrentBookPage == beforeTaps + 4 && Idle(), "four physical taps");
            Program.Check(ReadingWebViewEnvironment.FocusReading(web()),
                "Four physical presses advance exactly four pages across native focus changes");
            var initial = view.CurrentBookPage!.Value;
            var down = Stopwatch.StartNew();
            PrepareKey(0x28, 0, 1, IntPtr.Zero);
            try
            {
                await Wait(() => view.CurrentBookPage == initial + 1 && Idle(), "first physical down");
                Program.Check(down.ElapsedMilliseconds < PageTurnController.KeyboardHoldMilliseconds,
                    "A physical arrow starts one page before the hold threshold");
                await Wait(() => Blank() && Field("heldTurnRelease") is not null, "physical hold promotes to blank preview", 4500);
                Program.Check(down.ElapsedMilliseconds >= PageTurnController.KeyboardHoldMilliseconds,
                    "A physical hold enters preview only after the two-second threshold");
                await Task.Delay(430);
            }
            finally { PrepareKey(0x28, 0, 3, IntPtr.Zero); }
            await Wait(Idle, "physical key release through the hidden WebView");
            var landed = view.CurrentBookPage;
            await Task.Delay(400);
            Program.Check(landed >= initial + 3 && view.CurrentBookPage == landed && !view.IsNativeContentHidden,
                "Releasing a physical arrow during the preview commits the destination exactly once");
            window.Topmost = false;
            return;
        }

        // Keep the first actual target busy after both the second and third
        // presses. This distinguishes promotion from starting a later batch.
        await web().InvokeReadingScript("""
            window.__turnKeyShow=window.__lazycatPages.show;window.__turnKeyReady=window.__lazycatPages.ready;
            window.__turnKeyBlock=false;
            window.__lazycatPages.show=p=>{const s=window.__turnKeyShow(p);if(p>0)window.__turnKeyBlock=true;return s};
            window.__lazycatPages.ready=()=>!window.__turnKeyBlock&&window.__turnKeyReady();true
            """);
        var updates = new List<string?>();
        void FooterChanged(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
        { if (e.Property == TextBlock.TextProperty) updates.Add(footer.Text); }
        var start = view.CurrentBookPage!.Value;
        footer.PropertyChanged += FooterChanged;
        try
        {
            await Tap();
            await Wait(() => view.PageIndex == 1, "first quick tap reaches its native preparation");
            await Tap();
            Program.Check(!Blank(), "Two separate arrow presses do not activate the blank preview");
            await Tap();
            await Wait(() => Blank() && overlay.Progress > 0, "third tap promotes while the first target is blocked", 500);
            Program.Check(view.PageIndex == 1 && view.IsNativeContentHidden,
                "The third tap starts moving blank paper without waiting for the active turn to finish");
            await Tap();
            await Wait(() => Blank() && overlay.Progress == 1, "paper stops when taps stop", 900);
            await Task.Delay(85);
            Program.Check(Blank() && overlay.Progress == 1 && view.IsNativeContentHidden,
                "Pausing the taps holds the final preview steady while the browser is still blocked");
        }
        finally
        {
            await web().InvokeReadingScript("window.__lazycatPages.show=window.__turnKeyShow;window.__lazycatPages.ready=window.__turnKeyReady;true");
            await Wait(Idle, "four-tap destination");
            footer.PropertyChanged -= FooterChanged;
        }
        Program.Check(view.PageIndex == 4 && updates.SequenceEqual(Enumerable.Range(start + 1, 4)
                .Select(page => view.FormatPageFooter(new(page, page, view.TotalPages)))),
            "Four separate taps still update the footer four times and land exactly four pages later");

        await view.JumpPageAsync(2);
        await Tap(); await Tap(); await Tap("ArrowUp"); await Tap();
        await Wait(Idle, "mixed direction destination");
        Program.Check(view.PageIndex == 4, "Rapid taps in opposite directions keep their original command order");

        await view.JumpPageAsync(0);
        var hold = Stopwatch.StartNew();
        await Event("keydown", "ArrowDown");
        for (var i = 0; i < 8; i++)
        {
            await Task.Delay(190);
            await Event("keydown", "ArrowDown", repeat:true);
        }
        Program.Check(hold.ElapsedMilliseconds < PageTurnController.KeyboardHoldMilliseconds
            && view.PageIndex == 1 && !Blank(), "System repeats before two seconds produce no extra moves or preview");
        await Wait(() => Blank() && Field("heldTurnRelease") is not null, "hold reaches its activation time", 2500);
        Program.Check(hold.ElapsedMilliseconds >= PageTurnController.KeyboardHoldMilliseconds,
            "A continuously held arrow enters the blank preview after two seconds");
        await Task.Delay(430);
        await Event("keyup", "ArrowDown");
        await Wait(Idle, "held-key destination");
        var page = view.PageIndex;
        await Task.Delay(450);
        Program.Check(page >= 3 && view.PageIndex == page && !Blank() && !view.IsNativeContentHidden,
            "Key release stops adding pages and reveals the final native text");

        view.TurnAnimationEnabled = false;
        await view.JumpPageAsync(0);
        var unanimatedStart = view.CurrentBookPage;
        await Tap();
        await Wait(Idle, "turn with animation disabled");
        Program.Check(view.CurrentBookPage == unanimatedStart + 1 && !overlay.IsVisible && !view.IsNativeContentHidden,
            "Disabling animation still advances one page and leaves the native document visible");
    }
}
