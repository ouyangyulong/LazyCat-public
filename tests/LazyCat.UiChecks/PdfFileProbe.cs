using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void ProbePdfFile(string path, string output, string selected)
    {
        Console.WriteLine($"OPEN {path}");
        var open = OfficeDocumentPages.OpenPdfAsync(path, null, default); Pump(open, 120000);
        using var document = open.Result;
        Console.WriteLine($"OPENED pages={document.Sizes.Count}, bytes read={document.SourceBytesRead}");
        var failed = 0;
        var requested = selected == "all" ? Enumerable.Range(1, document.Sizes.Count) : selected.Split(',').Select(int.Parse);
        foreach (var page in requested)
        {
            Console.WriteLine($"BEGIN page={page}, private={Process.GetCurrentProcess().PrivateMemorySize64}");
            try
            {
                var task = document.RenderAsync(page - 1, new(1400, 1800), default); Pump(task, 120000);
                using var bitmap = task.Result;
                Console.WriteLine($"SIZE {document.Sizes[page - 1]}");
                if (selected != "all" || page <= 8 || page == document.Sizes.Count) bitmap.Save(Path.Combine(output, $"page-{page}.png"));
                Console.WriteLine($"PASS page={page}, pixels={bitmap.PixelSize}, private={Process.GetCurrentProcess().PrivateMemorySize64}, read={document.SourceBytesRead}");
            }
            catch (Exception error) { failed++; Console.WriteLine($"FAIL page={page}: {error}"); }
        }
        Console.WriteLine("CLOSING");
        if (failed != 0) throw new Exception($"{failed} PDF pages failed.");
    }

    private static void ProbePdfReading(string path, string output, string selected, bool doublePage = false, bool directOpen = false)
    {
        var window = new MainWindow(new RecentFilesStore(Path.Combine(output, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(output, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(output, "thumb.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(output, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(output, "play.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(output, "window.json")), locationProvider: () => [])
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Call(string name, params object?[] values) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, values);
        try
        {
            window.Show(); Layout(window, 1100, 800);
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
            session.DoublePage = doublePage;
            Console.WriteLine("OPEN UI " + path);
            var openingTime = Stopwatch.StartNew();
            if (directOpen)
            {
                Pump((Task)Call("OpenFilePath", path)!, 120000);
                WaitUntil(() => typeof(MainWindow).GetField("displayedPageNumbers", flags)!.GetValue(window) is not null
                    && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible, 120000);
                Console.WriteLine($"DIRECT OPEN first pixels={openingTime.Elapsed.TotalMilliseconds:F1}ms");
                Check(!window.FindControl<LazyCat.Controls.FileGrid>("FileList")!.IsVisible &&
                    typeof(MainWindow).GetField("bitmap", flags)!.GetValue(window) is Avalonia.Media.Imaging.Bitmap first && !FilePlaceholderPages.IsPlaceholder(first),
                    "Direct file entry displays real PDF pixels without a preceding folder view");
            }
            else { Pump((Task)Call("OpenOffice", ContentLocation.Local(path))!, 120000); Pump(Task.Delay(1500)); }
            var step = 0;
            foreach (var target in selected.Split(','))
            {
                var fields = target.Split(':');
                Console.WriteLine($"JUMP UI target={fields[0]}, private={Process.GetCurrentProcess().PrivateMemorySize64}");
                if (fields[0].StartsWith("zoom=", StringComparison.Ordinal)) Call("SetCustomZoom", double.Parse(fields[0][5..], System.Globalization.CultureInfo.InvariantCulture));
                else if (fields[0] == "next") Call("NextClick", null, new Avalonia.Interactivity.RoutedEventArgs());
                else if (fields[0] != "current") Call("GoToReadingPage", int.Parse(fields[0]) - 1);
                Pump(Task.Delay(fields.Length > 1 ? int.Parse(fields[1]) : 200));
                Console.WriteLine("STATUS " + window.FindControl<TextBlock>("StatusText")!.Text);
                var current = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
                if (current.Current is { } shown)
                    Console.WriteLine("ISSUE " + ContentDisplayIssues.Get(shown.Location, ContentDisplayScope.Reading));
                Console.WriteLine($"GROUP {current.SpreadStart + 1}-{current.SpreadEnd + 1} / {current.Pages.Count}, vacant={window.FindControl<Border>("VacantPage")!.IsVisible}");
                step++;
                foreach (var name in new[] { "bitmap", "secondBitmap" })
                    if (typeof(MainWindow).GetField(name, flags)!.GetValue(window) is Avalonia.Media.Imaging.Bitmap bitmap)
                    {
                        Console.WriteLine($"BITMAP {name} placeholder={FilePlaceholderPages.IsPlaceholder(bitmap)}");
                        if (!directOpen) bitmap.Save(Path.Combine(output, $"step-{step}-{name}.png"));
                    }
            }
            Pump(Task.Delay(3000));
            Console.WriteLine("READY UI " + window.FindControl<TextBlock>("StatusText")!.Text);
            if (!directOpen)
            {
                window.Opacity = 1; Layout(window, 1100, 800);
                using var screenshot = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(1100, 800));
                screenshot.Render(window); screenshot.Save(Path.Combine(output, "reader-window.png"));
            }
        }
        finally { Console.WriteLine("CLOSING UI"); window.Close(); }
    }

    private static void ProbePdfDirectory(string path, string output)
    {
        var listing = new LocalContentSource().ListAsync(ContentLocation.Local(path), default); Pump(listing, 120000);
        var entries = listing.Result.Where(item => !item.IsDirectory && FileFormats.IsPdf(item.Name)).Select(item => new FileEntry(item)).ToArray();
        using var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(new LocalContentSource())));
        var shown = 0;
        foreach (var batch in entries.Chunk(16))
        {
            loader.SetVisible(batch); WaitUntil(() => !loader.HasPending, 120000);
            foreach (var entry in batch)
            {
                Console.WriteLine($"{(entry.HasThumbnail ? "PREVIEW OK" : "PREVIEW FALLBACK")} {entry.Name} {ContentDisplayIssues.Get(entry.Location, ContentDisplayScope.Preview)}");
                if (entry.HasThumbnail) shown++;
            }
            loader.Clear();
        }
        foreach (var entry in entries) entry.Dispose();
        Console.WriteLine($"DIRECTORY COMPLETE total={entries.Length}, thumbnails={shown}, fallback={entries.Length - shown}");
    }

    private static void ProbePdfCancellation(string path, string selected)
    {
        var open = OfficeDocumentPages.OpenPdfAsync(path, null, default); Pump(open, 120000);
        using var document = open.Result;
        var failures = 0;
        foreach (var target in selected.Split(','))
        {
            var fields = target.Split(':'); var page = int.Parse(fields[0]);
            Console.WriteLine($"CANCEL BEGIN page={page}");
            using var cancellation = new CancellationTokenSource();
            var render = document.RenderAsync(page - 1, new(1400, 1800), cancellation.Token);
            cancellation.CancelAfter(fields.Length > 1 ? int.Parse(fields[1]) : 30);
            try { Pump(render, 120000); render.Result.Dispose(); }
            catch (OperationCanceledException) { Console.WriteLine("CANCELLED"); }
            catch (Exception error) { Console.WriteLine("CANCEL ERROR " + error); }
            Console.WriteLine($"RETRY page={page}");
            try
            {
                var retry = document.RenderAsync(page - 1, new(1400, 1800), default); Pump(retry, 120000); retry.Result.Dispose();
                Console.WriteLine($"RETRY OK page={page}");
            }
            catch (Exception error) { failures++; Console.WriteLine("RETRY FAILED " + error.Message); }
        }
        if (failures != 0) throw new Exception($"{failures} pages failed after cancellation.");
    }
}
