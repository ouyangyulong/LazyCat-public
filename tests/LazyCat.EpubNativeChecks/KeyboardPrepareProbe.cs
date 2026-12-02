using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task KeyboardPrepareProbe(MainWindow window, EpubReaderView view, Func<NativeWebView> web)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        if (Environment.GetCommandLineArgs().Contains("--keyboard-fullscreen")) window.WindowState = WindowState.FullScreen;
        else if (Environment.GetCommandLineArgs().Contains("--keyboard-maximized")) window.WindowState = WindowState.Maximized;
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath", fields)!.Invoke(window, [Program.SamplePath ?? RasterComicFixture()])!;
        if (view.Document is null && Program.SamplePath is not null)
        {
            await CompareNativePageTurnAsync(window, fields);
            return;
        }
        await view.SetWideAsync(!Environment.GetCommandLineArgs().Contains("--keyboard-single"));
        await view.WaitForLayoutAsync();
        var effect = (PageTurnOverlay)typeof(EpubReaderView).GetField("pageTurn", fields)!.GetValue(view)!;
        var underlay = (Image)typeof(EpubReaderView).GetField("pageUnderlay", fields)!.GetValue(view)!;
        var paper = (Grid)typeof(EpubReaderView).GetField("pageSurface", fields)!.GetValue(view)!;
        var turnCompletion = typeof(EpubReaderView).GetField("turnCompletion", fields)!;
        window.Topmost = true;
        window.Activate();
        await Task.Delay(300);
        var dc = PrepareGetDc(IntPtr.Zero);
        if (dc == IntPtr.Zero) throw new InvalidOperationException("Cannot sample desktop pixels.");
        try
        {
            var fractions = view.DisplayPages == 2 ? new[] { .2, .3, .7, .8 } : new[] { .2, .4, .6, .8 };
            var points = fractions.Select(x => paper.PointToScreen(new Point(paper.Bounds.Width * x, paper.Bounds.Height * .45))).ToArray();
            uint[] Pixels() => points.Select(p => PrepareGetPixel(dc, p.X, p.Y)).ToArray();
            var initial = Pixels();
            Console.WriteLine("KEY_PREP pixels=" + string.Join(",", initial.Select(x => x.ToString("X6"))));
            if (Program.SamplePath is null)
                Program.Check(initial.All(pixel => (pixel >> 16) == 120), "Screen probe sees the colored fixture on both paper leaves");

            var repeat = Environment.GetCommandLineArgs().Contains("--keyboard-repeat");
            var pointer = Environment.GetCommandLineArgs().Contains("--keyboard-pointer");
            var nativeKey = Environment.GetCommandLineArgs().Contains("--keyboard-native");
            var timingOnly = Environment.GetCommandLineArgs().Contains("--keyboard-timing-only");
            Task MoveAsync(int direction) => pointer ? view.TurnFromPointerAsync(direction)
                : nativeKey ? SendKeyAsync(direction) : view.TurnAsync(direction);
            async Task SendKeyAsync(int direction)
            {
                if (PrepareForeground() != window.TryGetPlatformHandle()?.Handle)
                    throw new InvalidOperationException("The test window is not in the foreground.");
                var code = (byte)((direction > 0) != view.RightToLeft ? 0x27 : 0x25);
                PrepareKey(code, 0, 1, IntPtr.Zero);
                PrepareKey(code, 0, 3, IntPtr.Zero);
                for (var tries = 0; tries < 200; tries++)
                {
                    if (turnCompletion.GetValue(view) is TaskCompletionSource<bool> started)
                    {
                        await started.Task;
                        return;
                    }
                    await Task.Delay(5);
                }
                throw new TimeoutException("The native arrow key did not start a page turn.");
            }
            var topLeft = paper.PointToScreen(new Point(0, 0));
            var bottomRight = paper.PointToScreen(new Point(paper.Bounds.Width, paper.Bounds.Height));
            for (var i = 0; i < (repeat ? 1 : 4); i++)
            {
                if (nativeKey && !ReadingWebViewEnvironment.FocusReading(web()))
                    throw new InvalidOperationException("Cannot focus the live reading view for keyboard input.");
                var watch = Stopwatch.StartNew();
                using var sampling = new CancellationTokenSource();
                var sampleTask = timingOnly ? null : Task.Run(() => SamplePaper(topLeft, bottomRight, watch, sampling.Token));
                var delay = i == 1 && Environment.GetCommandLineArgs().Contains("--delay-key-target")
                    ? DelayTargetAsync() : Task.CompletedTask;
                var direction = i < 2 ? 1 : -1;
                var move = MoveAsync(direction);
                string? previous = null;
                var repeats = 0;
                long lastRepeat = 0;
                double lastProgress = 0;
                long firstMotion = -1, previousMotion = -1, longestGap = 0, holdStart = -1, holdDuration = 0;
                while (!move.IsCompleted)
                {
                    var now = watch.ElapsedMilliseconds;
                    if (effect.IsVisible && effect.Progress > 0 && effect.Progress < 1)
                    {
                        if (firstMotion < 0) firstMotion = now;
                        if (Math.Abs(effect.Progress - .42525) < .0001)
                        {
                            if (holdStart < 0) holdStart = now;
                            holdDuration = Math.Max(holdDuration, now - holdStart);
                        }
                        else holdStart = -1;
                        if (effect.Progress != lastProgress)
                        {
                            if (previousMotion >= 0 && holdStart < 0 && Math.Abs(lastProgress - .42525) >= .0001)
                                longestGap = Math.Max(longestGap, now - previousMotion);
                            previousMotion = now;
                            lastProgress = effect.Progress;
                        }
                    }
                    if (repeat && repeats < 12 && watch.ElapsedMilliseconds - lastRepeat >= 60
                        && (repeats > 0 || effect.IsVisible && effect.Progress >= .65))
                    {
                        _ = MoveAsync(1);
                        repeats++;
                        lastRepeat = watch.ElapsedMilliseconds;
                    }
                    var state = $"snap={underlay.IsVisible} hidden={view.IsNativeContentHidden} moving={effect.IsVisible && effect.Progress > 0} target-ready={effect.ContentReady} chapter={view.ChapterIndex}";
                    if (state != previous)
                        Console.WriteLine($"KEY_PREP turn={i} t={watch.ElapsedMilliseconds} {state}");
                    previous = state;
                    await Task.Delay(1);
                }
                try { await Task.WhenAll(move, delay); }
                finally { sampling.Cancel(); }
                if (sampleTask is not null)
                {
                    var samples = await sampleTask;
                    Console.WriteLine($"KEY_SCREEN turn={i} samples={samples.Count} maxGap={samples.MaxGap}ms leftWhite={samples.LeftWhite} rightWhite={samples.RightWhite}");
                }
                Console.WriteLine($"KEY_PREP turn={i} end={watch.ElapsedMilliseconds} chapter={view.ChapterIndex}");
                Console.WriteLine($"KEY_MOTION turn={i} first={firstMotion}ms hold={holdDuration}ms gap={longestGap}ms window={window.WindowState} client={window.ClientSize}");
            }
        }
        finally { PrepareReleaseDc(IntPtr.Zero, dc); window.Topmost = false; }
    }

    private static async Task CompareNativePageTurnAsync(MainWindow window, BindingFlags flags)
    {
        var session = (IReaderSession?)typeof(MainWindow).GetProperty("ActiveReaderSession", flags)!.GetValue(window)
            ?? throw new InvalidOperationException("The comparison file did not open in a reader.");
        var text = window.FindControl<TextReaderView>("TextView")!;
        var reading = (ReadingSession)typeof(MainWindow).GetField("reading",flags)!.GetValue(window)!;
        bool Wide() => text.IsVisible ? text.Wide : reading.DoublePage;
        var wantWide = !Environment.GetCommandLineArgs().Contains("--keyboard-single");
        if (Wide() != wantWide && session.Capabilities.HasFlag(ReaderCapabilities.DoublePage))
            await (Task)typeof(MainWindow).GetMethod("TogglePageLayoutAsync",flags)!.Invoke(window,null)!;
        var overlay = text.IsVisible ? text.GetVisualDescendants().OfType<PageTurnOverlay>().Single()
            : window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
        await session.WaitForLayoutAsync();
        await Task.Delay(300);
        for (var i = 0; i < 4; i++)
        {
            var direction = i < 2 ? 1 : -1;
            if (!(direction > 0 ? session.CanNext : session.CanPrevious)) throw new InvalidOperationException("Comparison sample has no adjacent page.");
            var watch = Stopwatch.StartNew();
            long first = -1, last = 0, gap = 0;
            double progress = 0;
            session.Move(direction);
            while (session.HasPendingPageTurn || overlay.IsVisible)
            {
                if (watch.ElapsedMilliseconds > 15000) throw new TimeoutException("Comparison turn exceeded fifteen seconds.");
                if (overlay.IsVisible && overlay.Progress > 0 && overlay.Progress != progress)
                {
                    var now = watch.ElapsedMilliseconds;
                    if (first < 0) first = now;
                    else gap = Math.Max(gap, now - last);
                    last = now;
                    progress = overlay.Progress;
                }
                await Task.Delay(1);
            }
            Program.Check(first >= 0, "The comparison page displays its paper turn effect");
            Console.WriteLine($"KEY_COMPARISON type={Path.GetExtension(Program.SamplePath)} turn={i} first={first}ms gap={gap}ms total={watch.ElapsedMilliseconds}ms wide={Wide()} window={window.WindowState} client={window.ClientSize}");
        }
    }

    private static (int Count, long MaxGap, string LeftWhite, string RightWhite) SamplePaper(
        PixelPoint topLeft, PixelPoint bottomRight, Stopwatch watch, CancellationToken token)
    {
        const int width = 64, height = 48;
        var screen = PrepareGetDc(IntPtr.Zero);
        var memory = PrepareCompatibleDc(screen);
        var header = new PrepareBitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
        var bitmap = PrepareDib(screen, ref header, 0, out var bits, IntPtr.Zero, 0);
        var saved = PrepareSelect(memory, bitmap);
        try
        {
            if (screen == IntPtr.Zero || memory == IntPtr.Zero || bitmap == IntPtr.Zero || saved == IntPtr.Zero)
                throw new InvalidOperationException("Cannot allocate the screen sampler.");
            var pixels = new int[width * height];
            var left = new List<long>(); var right = new List<long>();
            long last = 0, maxGap = 0; var frames = 0;
            while (!token.IsCancellationRequested)
            {
                if (!PrepareStretch(memory, 0, 0, width, height, screen, topLeft.X, topLeft.Y,
                    bottomRight.X - topLeft.X, bottomRight.Y - topLeft.Y, 0x00CC0020)) break;
                PrepareGdiFlush();
                Marshal.Copy(bits, pixels, 0, pixels.Length);
                var now = watch.ElapsedMilliseconds;
                if (frames++ > 0) maxGap = Math.Max(maxGap, now - last);
                last = now;
                for (var half = 0; half < 2; half++)
                {
                    var nonWhite = 0;
                    for (var y = 3; y < height - 3; y++)
                    for (var x = half * 32 + 3; x < (half + 1) * 32 - 3; x++)
                        if ((pixels[y * width + x] & 0x00FFFFFF) != 0x00FFFFFF) nonWhite++;
                    if (nonWhite < 6) (half == 0 ? left : right).Add(now);
                }
                token.WaitHandle.WaitOne(4);
            }
            return (frames, maxGap, Describe(left), Describe(right));
        }
        finally
        {
            if (saved != IntPtr.Zero) PrepareSelect(memory, saved);
            if (bitmap != IntPtr.Zero) PrepareDeleteObject(bitmap);
            if (memory != IntPtr.Zero) PrepareDeleteDc(memory);
            if (screen != IntPtr.Zero) PrepareReleaseDc(IntPtr.Zero, screen);
        }

        static string Describe(List<long> timestamps) => timestamps.Count == 0 ? "none"
            : $"{timestamps.Count} frames [{timestamps[0]}..{timestamps[^1]}]ms";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PrepareBitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint Colors, ImportantColors;
    }

    private static async Task DelayTargetAsync()
    {
        using var first = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.WebResource, default);
        using var second = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.WebResource, default);
        await Task.Delay(800);
    }

    [DllImport("user32.dll", EntryPoint = "GetDC")] private static extern IntPtr PrepareGetDc(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")] private static extern IntPtr PrepareForeground();
    [DllImport("user32.dll", EntryPoint = "keybd_event")] private static extern void PrepareKey(byte key, byte scan, uint flags, IntPtr extra);
    [DllImport("user32.dll", EntryPoint = "ReleaseDC")] private static extern int PrepareReleaseDc(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll", EntryPoint = "GetPixel")] private static extern uint PrepareGetPixel(IntPtr dc, int x, int y);
    [DllImport("gdi32.dll", EntryPoint = "CreateCompatibleDC")] private static extern IntPtr PrepareCompatibleDc(IntPtr dc);
    [DllImport("gdi32.dll", EntryPoint = "CreateDIBSection")] private static extern IntPtr PrepareDib(IntPtr dc, ref PrepareBitmapHeader header, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll", EntryPoint = "SelectObject")] private static extern IntPtr PrepareSelect(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll", EntryPoint = "DeleteObject")] private static extern bool PrepareDeleteObject(IntPtr obj);
    [DllImport("gdi32.dll", EntryPoint = "DeleteDC")] private static extern bool PrepareDeleteDc(IntPtr dc);
    [DllImport("gdi32.dll", EntryPoint = "GdiFlush")] private static extern bool PrepareGdiFlush();
    [DllImport("gdi32.dll", EntryPoint = "StretchBlt")] private static extern bool PrepareStretch(IntPtr dc, int x, int y, int width, int height, IntPtr source, int left, int top, int sourceWidth, int sourceHeight, uint mode);
}
