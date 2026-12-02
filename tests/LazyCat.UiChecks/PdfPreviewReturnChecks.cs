using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class PreviewPdfProvider : ISystemThumbnailProvider
    {
        public bool PreferAllFiles => true;
        public int Calls;
        public Task<Bitmap?> ReadAsync(ContentLocation location, int width, CancellationToken token)
        { Calls++; return Task.FromResult<Bitmap?>(ResourceBitmap()); }
    }
    private static void CheckPdfPreviewReturnLifecycle(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "pdf-return")).FullName;
        var path = Path.Combine(area, "source.pdf"); File.WriteAllText(path, "first content");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var stamp = File.GetLastWriteTimeUtc(path);
        var initialVersion = SourceVersion.Capture(path);
        var supported = typeof(ThumbnailMemoryCache).Assembly.GetType("LazyCat.Services.LocalPreviewRevision")!
            .GetMethod("Capture", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [path]) is not null;
        var persistentExpected = OperatingSystem.IsMacOS() && supported && !FileAvailability.Read(path).Managed;
        var baseline = ResourceBudget.Shared.Snapshot().GetValueOrDefault("preview-fingerprints");
        var provider = new PreviewPdfProvider();
        var disk = new ThumbnailDiskCache(Path.Combine(area, "cache"), 1L << 20);
        using (var cache = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(new LocalContentSource()), provider), disk: disk))
        {
            var item = new ContentItem(ContentLocation.Local(path), "source.pdf", false, null);
            PageBitmapLease Read()
            { var work = cache.ReadAsync(item, 192, default, Stopwatch.GetTimestamp()); Pump(work); return work.Result!; }
            using var first = Read();
            var bytes = cache.ValidationBytes; var waits = cache.QuietWaits;
            if (persistentExpected) Check(bytes == 0, "First local APFS preview skips full-file validation");
            using (var returned = Read())
            {
                Check(ReferenceEquals(first.Bitmap, returned.Bitmap) && provider.Calls == 1, "Returning PDF reuses the original bitmap");
                if (supported) Check(cache.ValidationBytes == bytes && cache.QuietWaits == waits,
                    "Unchanged local filesystem proof skips source hashing and the viewport quiet delay");
            }
            File.WriteAllText(path, "other content"); File.SetLastWriteTimeUtc(path, stamp);
            Check(SourceVersion.Capture(path) == initialVersion, "Replacement fixture preserves both length and modification time exactly");
            using (var changed = Read()) Check(!ReferenceEquals(first.Bitmap, changed.Bitmap) && provider.Calls == 2,
                "Same-session in-place replacement with restored size/time invalidates the cached PDF");
            var replacement = Path.Combine(area, "replacement.pdf"); File.WriteAllText(replacement, "third content");
            File.SetLastWriteTimeUtc(replacement, stamp); File.Move(replacement, path, true);
            using (var replaced = Read()) Check(provider.Calls == 3,
                "Atomic replacement with identical length/time invalidates the PDF identity");
            bytes = cache.ValidationBytes; var hits = disk.Hits;
            cache.Clear();
            using (Read()) Check((persistentExpected || OperatingSystem.IsWindows() && supported ? cache.ValidationBytes == bytes : cache.ValidationBytes > bytes)
                && disk.Hits == hits + 1 && provider.Calls == 3, "Clearing memory preserves the disk hit and applies the filesystem's validation policy");
            if (persistentExpected)
            {
                var reopenedDisk = new ThumbnailDiskCache(disk.DirectoryPath, 1L << 20);
                using var reopened = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(new LocalContentSource()), provider), disk: reopenedDisk);
                var fresh = reopened.ReadAsync(item, 192, default, Stopwatch.GetTimestamp()); Pump(fresh);
                using (fresh.Result) Check(fresh.Result is not null && reopenedDisk.Hits == 1 && provider.Calls == 3
                    && reopened.ValidationBytes == 0 && reopened.QuietWaits == 0, "Fresh APFS cache opens the same PNG without hashing or waiting");
            }
            File.Delete(path);
            var missing = cache.ReadAsync(item, 192, default); Pump(missing);
            using (missing.Result) Check(missing.Result is null, "A removed PDF never receives the old cached cover");
        }
        Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("preview-fingerprints") == baseline,
            "Disposing the preview cache releases every validation-proof reservation");
        var cold = Path.Combine(area, "cold.pdf"); File.WriteAllText(cold, "cold content");
        using (var cache = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(new LocalContentSource()), provider), disk: disk))
        using (var cancellation = new CancellationTokenSource())
        {
            var calls = provider.Calls;
            var work = cache.ReadAsync(new(ContentLocation.Local(cold), "cold.pdf", false, null), 192, cancellation.Token, Stopwatch.GetTimestamp());
            Pump(Task.Delay(20)); cancellation.Cancel();
            try { Pump(work); throw new Exception("Cold PDF was not cancelled"); } catch (OperationCanceledException) { }
            Check(provider.Calls == calls && cache.ValidationBytes == 0,
                "A transient cold PDF viewport cancels before source hashing or native generation");
        }
    }
    private static void ProbePdfPreviewReturn(string source, string output, string pass)
    {
        var pdfs = Directory.EnumerateFiles(source, "*.pdf").OrderBy(p => new FileInfo(p).Length).ToArray();
        var selected = pass is "all" or "restart-all" ? pdfs : pdfs.Take(3).Concat(pdfs.TakeLast(3)).Distinct().ToArray();
        var entries = selected.Select(p => new FileEntry(new(ContentLocation.Local(p), Path.GetFileName(p), false, new FileInfo(p).Length))).ToArray();
        var disk = new ThumbnailDiskCache(Path.Combine(output, "cache"), 512L << 20);
        var provider = new CountingPreviewProvider(new MacSystemThumbnailProvider());
        ContentWorkScheduler.Shared.SetPreviewConcurrency(4);
        using var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(new LocalContentSource()), provider), disk: disk, concurrentLoads: 5);
        var cache = (ThumbnailMemoryCache)typeof(VisibleThumbnailLoader).GetField("cache", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(loader)!;
        void Visible()
        { loader.SetVisible(entries); WaitUntil(() => !loader.HasPending, 60000); }
        var first = Stopwatch.StartNew(); Visible(); first.Stop();
        Check(entries.All(e => e.HasThumbnail), "Mixed small and large real PDFs have visible covers before scrolling away");
        var firstDiskHits = disk.Hits;
        var firstGeneratorCalls = provider.Calls;
        if (pass == "restart-all") Check(firstDiskHits == entries.Length && firstGeneratorCalls == 0 && cache.ValidationBytes == 0,
            "Restart reuses all persisted APFS PNGs without hashing source files or generating covers");
        var original = entries.Select(e => e.Thumbnail).ToArray();
        var returns = new List<object>();
        for (var round = 0; round < 3; round++)
        {
            loader.SetVisible([]);
            Check(entries.All(e => !e.HasThumbnail), "Leaving the viewport releases display references");
            var bytes = cache.ValidationBytes; var calls = provider.Calls; var hits = disk.Hits; var waits = cache.QuietWaits;
            var elapsed = Stopwatch.StartNew(); Visible(); elapsed.Stop();
            var delta = cache.ValidationBytes - bytes;
            var reused = entries.Select((e, i) => ReferenceEquals(e.Thumbnail, original[i])).All(v => v);
            returns.Add(new { Round = round + 1, Seconds = elapsed.Elapsed.TotalSeconds, ValidationBytes = delta, GeneratorCalls = provider.Calls - calls,
                DiskReads = disk.Hits - hits, QuietWaits = cache.QuietWaits - waits, ReusedSameBitmaps = reused });
            Check(reused && provider.Calls == calls, "Returning PDFs reuse the original cached bitmap without generating another cover");
            if (pass != "baseline") Check(delta == 0 && cache.QuietWaits == waits, "Returning unchanged local PDFs skips full source content reads and quiet delays");
        }
        var result = new { Pass = pass, Pdfs = selected.Length, SourceBytes = selected.Sum(p => new FileInfo(p).Length), FirstSeconds = first.Elapsed.TotalSeconds,
            FirstDiskHits = firstDiskHits, FirstGeneratorCalls = firstGeneratorCalls,
            TotalValidationBytes = cache.ValidationBytes, CachedBytes = cache.CachedBytes, Returns = returns };
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(output, pass + ".json"), json); Console.WriteLine(json);
        loader.Dispose(); foreach (var entry in entries) entry.Dispose();
    }
}
