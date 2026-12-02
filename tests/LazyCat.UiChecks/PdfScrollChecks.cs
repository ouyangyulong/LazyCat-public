using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void ProbePdfDirectoryScroll(string path, string output)
    {
        var window = new MainWindow(new RecentFilesStore(Path.Combine(output, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(output, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(output, "thumb.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(output, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(output, "play.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(output, "window.json")), locationProvider: () => [])
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var samples = new List<double>(); var heartbeat = new List<double>();
        using var heartbeatStop = new CancellationTokenSource();
        Task heartbeatTask = Task.CompletedTask;
        var phase = "warmup";
        try
        {
            window.Show(); Layout(window, 1100, 800);
            var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, [typeof(string), typeof(string)])!;
            Pump((Task)open.Invoke(window, [path, null])!, 120000);
            var grid = window.FindControl<FileGrid>("FileList")!;
            Layout(window, 1100, 800);
            var scroll = grid.GetVisualDescendants().OfType<ScrollViewer>().First();
            var presenter = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            // Start in the PDF-heavy portion, not the long leading sequence of EPUB filenames.
            scroll.Offset = new Vector(0, scroll.Extent.Height * .55);
            Layout(window, 1100, 800); Pump(Task.Delay(150));
            var start = scroll.Offset.Y;
            var pointer = new Avalonia.Input.Pointer(191, PointerType.Mouse, true);
            // This harness pumps managed jobs, not a real native app loop. A
            // DispatcherTimer can therefore miss native timer delivery while
            // inputs still execute. Measure posted input work directly instead.
            heartbeatTask = Task.Run(async () =>
            {
                try
                {
                    while (!heartbeatStop.IsCancellationRequested)
                    {
                        var queued = Stopwatch.GetTimestamp();
                        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        Dispatcher.UIThread.Post(() =>
                        {
                            var delay = Stopwatch.GetElapsedTime(queued).TotalMilliseconds;
                            heartbeat.Add(delay);
                            if (delay > 100) Console.WriteLine($"INPUT DISPATCH GAP {delay:F1}ms during {phase}");
                            delivered.TrySetResult();
                        }, DispatcherPriority.Input);
                        await delivered.Task.WaitAsync(heartbeatStop.Token).ConfigureAwait(false);
                        await Task.Delay(10, heartbeatStop.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (heartbeatStop.IsCancellationRequested) { }
            });
            var maxOffset = start;
            for (var i = 0; i < 160; i++)
            {
                phase = $"ordinary wheel {i}";
                var sample = Stopwatch.StartNew();
                presenter.RaiseEvent(new PointerWheelEventArgs(presenter, pointer, window, new Point(700, 400), (ulong)i,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None,
                    new Vector(0, i < 100 ? -8 : 8)));
                Pump(Task.Delay(16)); Layout(window, 1100, 800);
                samples.Add(sample.Elapsed.TotalMilliseconds); maxOffset = Math.Max(maxOffset, scroll.Offset.Y);
            }
            // A high-resolution/free-spinning wheel can deliver several events per UI frame.
            for (var i = 0; i < 1200; i++)
            {
                phase = $"burst wheel {i}";
                presenter.RaiseEvent(new PointerWheelEventArgs(presenter, pointer, window, new Point(700, 400), (ulong)(160 + i),
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None,
                    new Vector(0, i % 240 < 120 ? -4 : 4)));
                if (i % 8 == 7) Pump(Task.Delay(8));
            }
            heartbeatStop.Cancel(); Pump(heartbeatTask);
            scroll.Offset = new Vector(0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
            Layout(window, 1100, 800); Pump(Task.Delay(50));
            var loader = (VisibleThumbnailLoader)typeof(MainWindow).GetField("thumbnailLoader", flags)!.GetValue(window)!;
            WaitUntil(() => !loader.HasPending, 120000);
            var visible = grid.FindControl<ListBox>("RowsList")!.GetRealizedContainers().OfType<ListBoxItem>()
                .SelectMany(row => row.GetVisualDescendants().OfType<Grid>()).Where(box => box.Classes.Contains("preview-box"))
                .Select(box => box.DataContext).OfType<FileEntry>().Distinct().ToArray();
            var pdfs = visible.Where(entry => FileFormats.IsPdf(entry.Name)).ToArray();
            Console.WriteLine($"SCROLL events={samples.Count}+1200 burst, maximum offset={maxOffset:F0}, final offset={scroll.Offset.Y:F0}");
            Console.WriteLine($"WHEEL+LAYOUT median={samples.Order().ElementAt(samples.Count / 2):F1}ms, p95={samples.Order().ElementAt((int)(samples.Count * .95)):F1}ms, max={samples.Max():F1}ms");
            Console.WriteLine($"POSTED INPUT max={(heartbeat.Count == 0 ? 0 : heartbeat.Max()):F1}ms; visible PDFs={pdfs.Length}, loaded={pdfs.Count(entry => entry.HasThumbnail)}");
            Check(maxOffset > start && pdfs.Length > 0 && pdfs.All(entry => entry.HasThumbnail) && !loader.HasPending
                && window.FindControl<FileGrid>("FileList")!.IsVisible,
                "Rapid directory wheel input changes the viewport and final thumbnail work drains");
            var bounds = (Dictionary<FileEntry, Rect>)typeof(FileGrid).GetProperty("TileBoundsSnapshot", flags)!.GetValue(grid)!;
            var atViewport = visible.Where(entry => bounds.TryGetValue(entry, out var box)
                && box.Bottom >= scroll.Offset.Y && box.Top <= scroll.Offset.Y + scroll.Viewport.Height).ToArray();
            Check(atViewport.Length > 0 && atViewport.Any(entry => FileFormats.IsPdf(entry.Name) && entry.HasThumbnail),
                "The final visible tiles match the new scroll position instead of retaining an earlier viewport");
        }
        finally { heartbeatStop.Cancel(); Pump(heartbeatTask); window.Close(); }
    }
}
