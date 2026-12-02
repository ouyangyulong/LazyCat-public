using System.Diagnostics;
using System.Text;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class BufferedSlowArchive(byte[] image) : IBufferedArchiveContentSource
    {
        public int Started;
        public CancellationToken Token;
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CanHandle(ContentLocation location) => !location.IsLocal && FileFormats.IsRarOrSevenZip(location.FilePath);
        public async Task<ContentRead?> OpenCoverAsync(ContentLocation location, CancellationToken token)
        {
            Started++; Token = token;
            await Release.Task; // Deliberately emulate a decoder that does not immediately cancel.
            return new(new(new(location.FilePath, "cover.png"), "cover.png", false, image.Length), new MemoryStream(image, false));
        }
        public Task<ContentItem?> FindCoverAsync(ContentLocation location, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ContentItem>> ReadingItemsAsync(ContentLocation location, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false) => throw new NotSupportedException();
        public async Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token)
        { Started++; Token = token; await Release.Task; return new MemoryStream(image, false); }
        public ContentLocation? GetParent(ContentLocation location) => null;
    }
    private sealed class ImmediatePreview : ISystemThumbnailProvider
    {
        public Task<Bitmap?> ReadAsync(ContentLocation location, int width, CancellationToken token) => Task.FromResult<Bitmap?>(ResourceBitmap());
    }
    private static string SchedulingPdf(string fixture, int pageCount = 1, int? outlinePage = null)
    {
        var path = Path.Combine(fixture, "unrelated.pdf");
        var kids = string.Join(" ", Enumerable.Range(3, pageCount).Select(index => $"{index} 0 R"));
        var outlines = outlinePage is null ? "" : $" /Outlines {pageCount+3} 0 R";
        var objects = new List<string> { $"<< /Type /Catalog /Pages 2 0 R{outlines} >>", $"<< /Type /Pages /Count {pageCount} /Kids [{kids}] >>" };
        objects.AddRange(Enumerable.Repeat("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /Resources <<>> >>", pageCount));
        if (outlinePage is { } page)
        {
            objects.Add($"<< /Type /Outlines /First {pageCount+4} 0 R /Last {pageCount+4} 0 R /Count 1 >>");
            objects.Add($"<< /Title (Scroll target) /Parent {pageCount+3} 0 R /Dest [{page+3} 0 R /Fit] >>");
        }
        var pdf = new StringBuilder("%PDF-1.7\n"); var offsets = new List<int> { 0 };
        for (var i = 0; i < objects.Count; i++) { offsets.Add(pdf.Length); pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        var xref = pdf.Length; pdf.Append($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(path, pdf.ToString(), Encoding.ASCII); return path;
    }
    private static string SchedulingImage(string fixture)
    {
        var path = Path.Combine(fixture, "unrelated.png");
        using var image = new SkiaSharp.SKBitmap(8, 12); image.Erase(SkiaSharp.SKColors.Red);
        using var encoded = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100); File.WriteAllBytes(path, encoded.ToArray()); return path;
    }
    private static void CheckArchiveScheduling(string fixture)
    {
        var picture = SchedulingImage(fixture); var pdf = SchedulingPdf(fixture);
        var slow = new BufferedSlowArchive(File.ReadAllBytes(picture));
        var sources = new ContentSources(slow, new LocalContentSource());
        using var loader = new VisibleThumbnailLoader(new ThumbnailService(sources, new ImmediatePreview()), new NoCoverIcons());
        using var first = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "a.7z")), "a.7z", false, null));
        using var second = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "b.7z")), "b.7z", false, null));
        using var icon = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "c.psd")), "c.psd", false, null));
        foreach (var entry in new[] { first, second, icon }) File.WriteAllBytes(entry.Location.FilePath, Array.Empty<byte>());
        try
        {
            loader.SetVisible([first, second]); WaitUntil(() => slow.Started == 1);
            loader.SetVisible([first, second, icon]); WaitUntil(() => icon.HasThumbnail);
            Check(slow.Started == 1 && !slow.Release.Task.IsCompleted && !first.HasThumbnail && !second.HasThumbnail,
                "Two queued solid archives leave the other existing preview worker available for unrelated files");
            var image = new ImagePageDecoder(sources).DecodeAsync(ContentLocation.Local(picture), default);
            Pump(image); using (image.Result) Check(!slow.Release.Task.IsCompleted,
                "Local reading pixels complete while a slow solid archive is still preparing");
            var opening = OfficeDocumentPages.OpenPdfAsync(pdf, null, default); Pump(opening, 30000);
            using (var pages = opening.Result)
            {
                var render = pages.RenderAsync(0, new(100, 200), default); Pump(render, 30000);
                using (render.Result) Check(!slow.Release.Task.IsCompleted,
                    "PDF metadata and pixels do not wait behind solid archive replay");
            }
            loader.Clear();
            Check(slow.Token.IsCancellationRequested && loader.HasPending && slow.Started == 1,
                "Cancelled uncooperative archive work retains its existing slot until cleanup, without starting queued covers");
            slow.Release.SetResult(); WaitUntil(() => !loader.HasPending);
            Check(!first.HasThumbnail && !second.HasThumbnail && slow.Started == 1,
                "Cancelled solid work cannot publish a late cover or revive its queued sibling");
        }
        finally { slow.Release.TrySetResult(); loader.Clear(); }
        var held = ResourceEnter("EnterAsync"); Pump(held);
        try
        {
            var ready = new BufferedSlowArchive(File.ReadAllBytes(picture)); ready.Release.SetResult();
            var task = new ThumbnailService(new ContentSources(ready)).ReadAsync(first.Item, default);
            WaitUntil(() => ready.Started == 1);
            Check(!task.IsCompleted, "Prepared archive bytes still wait for the single shared pixel decoder");
            held.Result.Dispose(); Pump(task);
            using (var bitmap = task.Result) Check(bitmap is not null, "A buffered archive cover decodes normally after the pixel permit is released");
        }
        finally { held.Result.Dispose(); }
        var foreground = new BufferedSlowArchive(File.ReadAllBytes(picture));
        var decoder = new ImagePageDecoder(new ContentSources(foreground));
        var blockedPixels = ResourceEnter("EnterAsync"); Pump(blockedPixels);
        using var cancel = new CancellationTokenSource();
        try
        {
            var page = decoder.DecodeAsync(new(first.Location.FilePath, "cover.png"), cancel.Token);
            WaitUntil(() => foreground.Started == 1);
            Check(!page.IsCompleted, "Buffered archive reading prepares outside the pixel gate while retaining its bounded request");
            cancel.Cancel(); foreground.Release.SetResult();
            try { Pump(page); throw new Exception("Canceled archive page accepted"); }
            catch (OperationCanceledException) { Check(true, "Canceling an extracted archive page prevents pixel decode and releases its preparation slot"); }
        }
        finally { foreground.Release.TrySetResult(); blockedPixels.Result.Dispose(); }
        var animated = new BufferedSlowArchive(Convert.FromBase64String(AnimationFixtures["01.gif"]));
        animated.Release.SetResult();
        var frames = 0; Exception? failure = null;
        using (var playback = new AnimatedImagePlayback(new ContentSources(animated), new(first.Location.FilePath, "animated.gif"), new(48, 32),
            bitmap => { frames++; bitmap.Dispose(); return true; }, error => failure = error))
        {
            Pump(playback.Completion, 15000);
            Check(failure is null && frames == 6 && animated.Started == 1,
                "Buffered archive animation prepares once and preserves every frame through the shared pixel gate");
        }
    }

    private static void ProbeArchiveContention(string path, string fixture)
    {
        var picture = SchedulingImage(fixture); var pdf = SchedulingPdf(fixture);
        var sources = new ContentSources(new RarSevenZipContentSource(), new LocalContentSource());
        var started = Stopwatch.StartNew();
        var cover = new ThumbnailService(sources).ReadAsync(new(ContentLocation.Local(path), Path.GetFileName(path), false, null), default);
        var gate = typeof(ThumbnailService).Assembly.GetType("LazyCat.Services.ArchiveReadGate")!;
        WaitUntil(() => (bool)gate.GetField("occupied", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!, 10000);
        var watch = Stopwatch.StartNew();
        var image = new ImagePageDecoder(sources).DecodeAsync(ContentLocation.Local(picture), default);
        Pump(image, 30000); using (image.Result) Console.WriteLine($"UNRELATED image_ms={watch.Elapsed.TotalMilliseconds:F1} cover_pending={!cover.IsCompleted}");
        watch.Restart(); var open = OfficeDocumentPages.OpenPdfAsync(pdf, null, default); Pump(open, 30000);
        using (var pages = open.Result)
        {
            var render = pages.RenderAsync(0, new(200, 300), default); Pump(render, 30000);
            using (render.Result) Console.WriteLine($"UNRELATED pdf_ms={watch.Elapsed.TotalMilliseconds:F1} cover_pending={!cover.IsCompleted}");
        }
        Pump(cover, 95000); using (cover.Result) Console.WriteLine($"ARCHIVE cover_ms={started.Elapsed.TotalMilliseconds:F1} available={cover.Result is not null}");
    }
}
