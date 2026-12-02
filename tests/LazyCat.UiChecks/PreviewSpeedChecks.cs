using Avalonia.Media.Imaging;
using Avalonia;
using Avalonia.Platform;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    // Hold real source reads, not just outer tasks, to prove that a configured
    // decode concurrency reaches N before any producer is allowed to finish.
    private sealed class HeldPreviewSource(byte[] image) : IContentSource
    {
        private int active;
        public int Active => Volatile.Read(ref active);
        public int Peak;
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CanHandle(ContentLocation location) => true;
        public async Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token)
        {
            var count = Interlocked.Increment(ref active);
            lock (this) Peak = Math.Max(Peak, count);
            try { await Release.Task.WaitAsync(token); return new HeldImageStream(image, () => Interlocked.Decrement(ref active)); }
            catch { Interlocked.Decrement(ref active); throw; }
        }
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false) => throw new NotSupportedException();
        public ContentLocation? GetParent(ContentLocation location) => null;
    }
    private sealed class HeldImageStream(byte[] bytes, Action release) : MemoryStream(bytes, writable: false)
    {
        private Action? release = release;
        protected override void Dispose(bool disposing) { base.Dispose(disposing); Interlocked.Exchange(ref release, null)?.Invoke(); }
    }
    private static void CheckPreviewSpeed(string fixture)
    {
        var sample = SchedulingImage(fixture); var image = File.ReadAllBytes(sample);
        var before = ResourceBudget.Shared.Snapshot().GetValueOrDefault("thumbnail-pixels");
        var lanes = new[] { "thumbnails", "preview-validation", "large-preview-validation", "cached-preview-pixels", "preview-pixels", "preview-archive", "preview-encoding" };
        foreach (var n in PreviewCacheSettings.LoadChoices)
        {
            ContentWorkScheduler.Shared.SetPreviewConcurrency(n);
            Check(ContentWorkScheduler.Shared.Snapshot().Where(s => lanes.Contains(s.Lane)).All(s => s.Capacity == n),
                $"Concurrency {n} changes every normal preview processing stage, not only its outer queue");
            var source = new HeldPreviewSource(image);
            var entries = Enumerable.Range(0, n + 3).Select(i =>
            {
                var path = Path.Combine(fixture, $"preview-{n}-{i}.png"); File.WriteAllBytes(path, image);
                return new FileEntry(new(ContentLocation.Local(path), Path.GetFileName(path), false, image.Length));
            }).ToArray();
            using var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(source)), new NoCoverIcons(), concurrentLoads: n);
            try
            {
                loader.SetVisible(entries); WaitUntil(() => source.Active == n);
                Check(source.Peak == n && loader.PeakConcurrentLoads == n && source.Active == n,
                    $"Concurrency {n} admits {n} actual image source reads while all earlier reads remain unfinished");
                source.Release.TrySetResult(); WaitUntil(() => !loader.HasPending);
                Check(entries.All(e => e.HasThumbnail) && source.Peak == n && source.Active == 0,
                    $"Concurrency {n} finishes all previews without exceeding the selected processing limit or leaking streams");
            }
            finally { source.Release.TrySetResult(); loader.Clear(); foreach (var entry in entries) entry.Dispose(); }
        }
        Check(ContentWorkScheduler.Shared.Snapshot().Where(s => s.Lane is "pixels" or "archive" or "document-worker")
                .All(s => s.Capacity == (s.Lane == "document-worker" ? 3 : 1)),
            "Preview speed settings preserve reading decode, heavy archive and document-worker protections");
        var disk = new ThumbnailDiskCache(Path.Combine(fixture, "encoding"), 1L << 20);
        var encodingPermits = new List<IDisposable>();
        for (var i = 0; i < 8; i++)
        { var permit = ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.PreviewEncoding).AsTask(); Pump(permit); encodingPermits.Add(permit.Result); }
        using (var bitmap = ResourceBitmap())
        {
            var write = disk.WriteAsync(new string('A', 64), bitmap, disk.Generation, default);
            try
            {
                WaitUntil(() => ContentWorkScheduler.Shared.Snapshot().Single(s => s.Lane == "preview-encoding").Waiting == 1);
                Pump(disk.ClearAsync());
                Check(disk.StoredBytes == 0, "Queued PNG compression does not hold the cache index lock or block clearing");
            }
            finally { foreach (var permit in encodingPermits) permit.Dispose(); }
            Pump(write);
            Check(disk.StoredBytes == 0 && !Directory.EnumerateFiles(disk.DirectoryPath).Any(),
                "PNG writers queued before clearing cannot restore stale previews or leave temporary files");
        }
        Pump(disk.SetCapacityAsync(64L << 20));
        using (var bitmap = new WriteableBitmap(new PixelSize(1024, 1024), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul))
        {
            using (var pixels = bitmap.Lock())
            {
                var noise = new byte[pixels.RowBytes * pixels.Size.Height]; new Random(7103).NextBytes(noise);
                for (var i = 3; i < noise.Length; i += 4) noise[i] = 255;
                System.Runtime.InteropServices.Marshal.Copy(noise, 0, pixels.Address, noise.Length);
            }
            var writes = Enumerable.Range(0, 8).Select(i => disk.WriteAsync(i.ToString("X64"), bitmap, disk.Generation, default)).ToArray();
            WaitUntil(() => Directory.EnumerateFiles(disk.DirectoryPath, "*.tmp").Any());
            Pump(disk.ClearAsync()); Pump(Task.WhenAll(writes), 10000);
            Check(disk.StoredBytes == 0 && !Directory.EnumerateFiles(disk.DirectoryPath).Any(),
                "Clearing during active parallel PNG encoding protects open temporary files and rejects every late commit");
        }
        Check(ContentWorkScheduler.Shared.Snapshot().All(s => s.Active == 0 && s.Waiting == 0)
            && ResourceBudget.Shared.Snapshot().GetValueOrDefault("thumbnail-pixels") == before
            && ResourceBudget.Shared.Snapshot().GetValueOrDefault("preview-disk-encode") == 0,
            "Actual-concurrency checks release all permits, streams and preview pixel ownership");
        foreach (var (oldValue, expected) in new[] { (5, 4), (10, 8), (15, 8), (20, 8), (30, 8), (50, 8) })
            Check(new PreviewCacheSettings(oldValue).Normalize().ConcurrentLoads == expected,
                $"Legacy concurrency {oldValue} migrates to actual-processing choice {expected}");
    }
}
