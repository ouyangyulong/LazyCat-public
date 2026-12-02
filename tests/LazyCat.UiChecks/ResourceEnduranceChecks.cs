using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckResourceEndurance(string fixture)
    {
        var source = new LocalContentSource();
        var sources = new ContentSources(source);
        var folders = Enumerable.Range(0, 3).Select(i => Directory.CreateDirectory(Path.Combine(fixture, "folder" + i)).FullName).ToArray();
        var original = SchedulingImage(fixture);
        foreach (var folder in folders)
            for (var i = 0; i < 150; i++) File.Copy(original, Path.Combine(folder, $"page-{i:D4}.png"), true);
        var pdf = SchedulingPdf(fixture);
        var baseline = ResourceBudget.Shared.Snapshot();
        var samples = new List<long>();
        var timer = Stopwatch.StartNew();
        for (var cycle = 0; cycle < 40; cycle++)
        {
            RunResourceCycle(folders[cycle % folders.Length], source, sources);
            if (cycle % 5 == 0)
            {
                var opened = OfficeDocumentPages.OpenPdfAsync(pdf, null, default); Pump(opened, 30000);
                var pages = opened.Result;
                try
                {
                    var render = pages.RenderAsync(0, new(128, 128), default); Pump(render, 30000); render.Result.Dispose();
                    Pump(Task.Delay(1100)); // Exercise the real worker-memory sampler before closing.
                }
                finally { Pump(pages.DisposeAsync().AsTask(), 15000); }
                Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("document-workers") == baseline.GetValueOrDefault("document-workers"),
                    "Repeated PDF open/render/close returns the worker reservation: cycle " + cycle);
            }
            if (cycle % 10 == 9)
            {
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                using var process = Process.GetCurrentProcess();
                samples.Add(process.PrivateMemorySize64);
                Console.WriteLine($"ENDURANCE cycle={cycle + 1}; privateMiB={process.PrivateMemorySize64 / 1048576d:F1}; workingMiB={process.WorkingSet64 / 1048576d:F1}; budget={ResourceBudget.Shared.Used}");
            }
        }
        var animationPath = Path.Combine(fixture, "animation.gif");
        File.WriteAllBytes(animationPath, Convert.FromBase64String(AnimationFixtures["01.gif"]));
        for (var cycle = 0; cycle < 12; cycle++)
        {
            var frames = 0; Exception? failure = null;
            using var playback = new AnimatedImagePlayback(sources, ContentLocation.Local(animationPath), new(48, 32),
                bitmap => { frames++; bitmap.Dispose(); return true; }, error => failure = error);
            Pump(playback.Completion, 15000);
            Check(frames > 0 && failure is null, "Repeated animation completion releases native decode resources: cycle " + cycle);
        }
        foreach (var category in new[] { "reading-pixels", "preview-pixels", "thumbnail-pixels", "icon-pixels", "directory-view", "document-workers", "image-decode", "animation-canvas" })
            WaitUntil(() => ResourceBudget.Shared.Snapshot().GetValueOrDefault(category) == baseline.GetValueOrDefault(category), 10000);
        Check(true, "Endurance cycles return all explicitly owned pixel, view and document reservations to baseline");
        using (File.Open(original, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        using (File.Open(pdf, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        using (File.Open(animationPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        Check(true, "Endurance completion leaves image, PDF and animation files exclusively reopenable");
        ResourceBudget.Shared.SamplePressure();
        Console.WriteLine($"ENDURANCE elapsedSeconds={timer.Elapsed.TotalSeconds:F1}; samplesMiB={string.Join(",", samples.Select(value => (value / 1048576d).ToString("F1")))}; pressure={ResourceBudget.Shared.UnderPressure}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunResourceCycle(string folder, LocalContentSource source, ContentSources sources)
    {
        var listing = source.ListAsync(ContentLocation.Local(folder), default); Pump(listing);
        Check(listing.Result.Count == 150, "Repeated directory enumeration retains all entries");
        var entries = listing.Result.Select(item => new FileEntry(item)).ToArray();
        using var loader = new VisibleThumbnailLoader(new ThumbnailService(sources));
        using var cache = new ReadingPageCache(new OfficePageDecoder(new ImagePageDecoder(sources), () => null));
        try
        {
            loader.SetVisible(entries.Take(12).ToArray());
            WaitUntil(() => entries.Take(12).All(entry => entry.HasThumbnail));
            cache.Configure(listing.Result, 0, 0, new(128, 128), 1);
            var read = cache.ReadAsync(listing.Result[0].Location, new(128, 128), default); Pump(read);
            using (var shown = read.Result)
            {
                ResourceBudget.Shared.UpdatePressure(95, 100, 0);
                cache.TrimForPressure();
                Check(cache.Count == 0 && shown.Bitmap.PixelSize.Width > 0, "Pressure retreat evicts cache ownership while retaining the current display");
                ResourceBudget.Shared.UpdatePressure(0, 100, 0);
                cache.StartPrefetch(); WaitUntil(() => cache.Count > 0);
            }
        }
        finally
        {
            ResourceBudget.Shared.UpdatePressure(0, 100, 0);
            cache.Clear(); loader.Clear(); WaitUntil(() => !loader.HasPending);
            foreach (var entry in entries) entry.Dispose();
        }
    }
}
