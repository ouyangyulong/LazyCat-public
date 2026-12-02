using System.Diagnostics;
using System.Text.Json;
using LazyCat.Core;
using LazyCat.Services;
using LazyCat;

internal static partial class Program
{
    private sealed class SlowZipPreparation(byte[] image) : IArchiveContentSource
    {
        public int Started;
        public CancellationToken Token;
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CanHandle(ContentLocation location) => !location.IsLocal && FileFormats.IsZip(location.FilePath);
        public async Task<ContentRead?> OpenCoverAsync(ContentLocation location, CancellationToken token)
        { Started++; Token = token; await Release.Task; return new(new(new(location.FilePath, "cover.png"), "cover.png", false, image.Length), new MemoryStream(image, false)); }
        public Task<ContentItem?> FindCoverAsync(ContentLocation location, CancellationToken token) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false) => throw new NotSupportedException();
        public Task<IReadOnlyList<ContentItem>> ReadingItemsAsync(ContentLocation location, CancellationToken token) => throw new NotSupportedException();
        public ContentLocation? GetParent(ContentLocation location) => null;
    }
    private static void CheckPreviewIsolation(string fixture)
    {
        var picture = SchedulingImage(fixture); var slow = new SlowZipPreparation(File.ReadAllBytes(picture));
        var sources = new ContentSources(slow, new LocalContentSource());
        var disk = new ThumbnailDiskCache(Path.Combine(fixture, "disk"), 1L << 20);
        var key = new string('A', 64); using var bitmap = ResourceBitmap(); Pump(disk.WriteAsync(key, bitmap, disk.Generation, default));
        using (var loader = new VisibleThumbnailLoader(new ThumbnailService(sources), new NoCoverIcons(), disk, concurrentLoads: 2))
        using (var first = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "first.zip")), "first.zip", false, PreviewWorkPolicy.LargeSourceBytes)))
        using (var second = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "second.zip")), "second.zip", false, PreviewWorkPolicy.LargeSourceBytes)))
        using (var normal = new FileEntry(new(ContentLocation.Local(picture), "image.png", false, new FileInfo(picture).Length)))
        {
            File.WriteAllBytes(first.Location.FilePath, []); File.WriteAllBytes(second.Location.FilePath, []);
            try
            {
                loader.SetVisible([first, second]); WaitUntil(() => slow.Started == 1);
                Check(ContentWorkScheduler.Shared.Snapshot().Where(s => s.Lane is "pixels" or "preview-pixels").All(s => s.Active == 0),
                    "Slow ZIP index/member preparation holds no original-image pixel permit");
                loader.SetVisible([first, second, normal]); WaitUntil(() => normal.HasThumbnail);
                Check(!slow.Release.Task.IsCompleted && slow.Started == 1, "Queued slow packages leave a worker available for later ordinary files");
                if (OperatingSystem.IsWindows()) Check(!slow.Token.IsCancellationRequested,
                    "Adding a newly visible image does not cancel an archive that remains on screen");
                var cached = disk.ReadAsync(key, default); Pump(cached); using (cached.Result) Check(cached.Result is not null,
                    "Cached thumbnails display while ZIP preparation is still pending");
                loader.Clear();
                Check(slow.Token.IsCancellationRequested && loader.HasPending, "Cancelling slow ZIP work retains ownership until its actual producer returns");
                slow.Release.TrySetResult(); WaitUntil(() => !loader.HasPending);
                Check(!first.HasThumbnail && !second.HasThumbnail && slow.Started == 1, "Cancelled preparation cannot publish late pixels or revive the queued package");
            }
            finally { slow.Release.TrySetResult(); loader.Clear(); }
        }
        var pixels = ResourceEnter("EnterReadingAsync"); Pump(pixels);
        using (pixels.Result)
        {
            var cached = disk.ReadAsync(key, default); Pump(cached); using (cached.Result) Check(cached.Result is not null,
                "Disk cache hits do not wait behind the original-image decoder");
        }
        var permits = new List<IDisposable>();
        for (var n = 0; n < 2; n++) { var permit = ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.CachedPreviewPixels).AsTask(); Pump(permit); permits.Add(permit.Result); }
        var waitingRead = disk.ReadAsync(key, default);
        try
        {
            WaitUntil(() => ContentWorkScheduler.Shared.Snapshot().Single(s => s.Lane == "cached-preview-pixels").Waiting == 1);
            var miss = disk.ReadAsync(new string('F', 64), default); Pump(miss);
            using (miss.Result) Check(miss.Result is null, "A queued cached decode does not hold the index lock or block unrelated misses");
            Pump(disk.ClearAsync());
            Check(disk.StoredBytes == 0, "Clearing remains possible while a cached decode is queued");
        }
        finally { foreach (var permit in permits) permit.Dispose(); }
        Pump(waitingRead); using (waitingRead.Result) Check(waitingRead.Result is null, "A pre-clear cached read cannot publish deleted or replaced data");

        var largePermit = ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.LargePreviewValidation).AsTask(); Pump(largePermit);
        var paths = Enumerable.Range(0, 2).Select(n => Path.Combine(fixture, $"large-{n}.psd")).ToArray();
        foreach (var path in paths) using (var sparse = File.Create(path)) sparse.SetLength(PreviewWorkPolicy.LargeSourceBytes + (1L << 20));
        var small = Path.Combine(fixture, "small.psd"); File.WriteAllText(small, "small");
        using (var cache = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(new LocalContentSource()), new ReusableCoverProvider()), disk: disk))
        {
            var large = paths.Select(path => cache.ReadAsync(new(ContentLocation.Local(path), Path.GetFileName(path), false, new FileInfo(path).Length), 192, default)).ToArray();
            var usesNtfsVersions = OperatingSystem.IsWindows() && paths.All(path => LocalPreviewRevision.Capture(path) is not null);
            try
            {
                var fast = cache.ReadAsync(new(ContentLocation.Local(small), "small.psd", false, 5), 192, default); Pump(fast);
                if (usesNtfsVersions)
                {
                    foreach (var work in large) { Pump(work, 10000); using var thumbnail = work.Result; Check(thumbnail is not null, "Versioned large previews bypass the whole-file hashing lane"); }
                    using (fast.Result) Check(fast.Result is not null && cache.ValidationBytes == 0,
                        "NTFS previews of any source size require no whole-file hashing");
                }
                else
                {
                    WaitUntil(() => ContentWorkScheduler.Shared.Snapshot().Single(s => s.Lane == "large-preview-validation").Waiting == 2);
                    using (fast.Result) Check(fast.Result is not null && large.All(t => !t.IsCompleted), "Small source validation proceeds while large source validations are queued");
                }
            }
            finally { largePermit.Result.Dispose(); }
            if (!usesNtfsVersions)
            {
                foreach (var work in large) { Pump(work, 10000); work.Result?.Dispose(); }
                Check(ContentWorkScheduler.Shared.Snapshot().Single(s => s.Lane == "large-preview-validation").Started > 4,
                    "Large source hashes yield and rejoin the queue in bounded slices");
            }
        }
        Check(ContentWorkScheduler.Shared.Snapshot().All(s => s.Active == 0 && s.Waiting == 0), "All isolation permits and waiters are released");
    }
    private sealed class MeasuredZipSource(Stopwatch clock) : IArchiveContentSource
    {
        private readonly ZipContentSource inner = new();
        public TaskCompletionSource Opening { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public double? StartedSeconds, PreparedSeconds;
        public long? PreparedBytes;
        public bool CanHandle(ContentLocation location) => inner.CanHandle(location);
        public async Task<ContentRead?> OpenCoverAsync(ContentLocation location, CancellationToken token)
        {
            StartedSeconds = clock.Elapsed.TotalSeconds; Opening.TrySetResult();
            var read = await inner.OpenCoverAsync(location, token);
            PreparedSeconds = clock.Elapsed.TotalSeconds; PreparedBytes = read?.Stream.Length; return read;
        }
        public Task<ContentItem?> FindCoverAsync(ContentLocation location, CancellationToken token) => inner.FindCoverAsync(location, token);
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token) => inner.OpenReadAsync(location, token);
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false) => inner.ListAsync(location, token, directoriesOnly);
        public Task<IReadOnlyList<ContentItem>> ReadingItemsAsync(ContentLocation location, CancellationToken token) => inner.ReadingItemsAsync(location, token);
        public ContentLocation? GetParent(ContentLocation location) => inner.GetParent(location);
    }
    private static void ProbeLargeZipPreview(string path, string output)
    {
        var before = SourceVersion.Capture(path);
        var clock = Stopwatch.StartNew(); var zip = new MeasuredZipSource(clock);
        var sources = new ContentSources(zip, new LocalContentSource());
        var service = new ThumbnailService(sources, new MacSystemThumbnailProvider());
        var disk = new ThumbnailDiskCache(Path.Combine(output, "cache"), 128L << 20);
        using var sample = ResourceBitmap(); var hitKey = new string('A', 64); var missKey = new string('B', 64);
        Pump(disk.WriteAsync(hitKey, sample, disk.Generation, default));
        using var cache = new ThumbnailMemoryCache(service, disk: disk);
        var picture = SchedulingImage(output);
        var measurements = new Dictionary<string, double>(); var states = new List<object>();
        async Task Measure(string name, Func<Task> work)
        { var timer = Stopwatch.StartNew(); await work(); measurements[name] = timer.Elapsed.TotalMilliseconds; }
        async Task Run()
        {
            var cover = cache.ReadAsync(new(ContentLocation.Local(path), Path.GetFileName(path), false, before.Length), 384, default);
            await Task.Delay(30);
            await Measure("SmallDuringValidationMs", async () =>
            { using var page = await cache.ReadAsync(new(ContentLocation.Local(picture), "image.png", false, null), 384, default); });
            while (!cover.IsCompleted && !zip.Opening.Task.IsCompleted)
            {
                states.Add(new { Seconds = clock.Elapsed.TotalSeconds, Lanes = ContentWorkScheduler.Shared.Snapshot() });
                await Task.Delay(100);
            }
            if (zip.Opening.Task.IsCompleted)
            {
                states.Add(new { Seconds = clock.Elapsed.TotalSeconds, Lanes = ContentWorkScheduler.Shared.Snapshot() });
                var cached = Measure("CacheHitDuringPreparationMs", async () => { using var image = await disk.ReadAsync(hitKey, default); });
                var pixels = Measure("ImageDuringPreparationMs", async () => { using var image = await new ImagePageDecoder(sources).DecodeAsync(ContentLocation.Local(picture), default); });
                await Task.Delay(5);
                var miss = Measure("CacheMissDuringPreparationMs", async () => { using var image = await disk.ReadAsync(missKey, default); });
                await Task.WhenAll(cached, pixels, miss);
            }
            using var result = await cover;
            Check(result is not null, "The user's large ZIP produces a readable cover");
        }
        Pump(Run(), 120000);
        var report = new { SourceBytes = before.Length, Seconds = clock.Elapsed.TotalSeconds, cache.ValidationBytes,
            zip.StartedSeconds, zip.PreparedSeconds, zip.PreparedBytes, Measurements = measurements, States = states };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(output, "probe.json"), json);
        Console.WriteLine(JsonSerializer.Serialize(new { report.SourceBytes, report.Seconds, report.ValidationBytes, report.StartedSeconds, report.PreparedSeconds, report.PreparedBytes, measurements }));
        Check(SourceVersion.Capture(path) == before, "The real ZIP source remains unchanged");
    }
}
