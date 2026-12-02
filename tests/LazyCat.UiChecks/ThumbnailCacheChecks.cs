using Avalonia.Media.Imaging;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    // Exercise the base source contract, without the optional fast-cover interface.
    private sealed class BasicCoverSource : IContentSource
    {
        private readonly LocalContentSource local = new();
        public int Reads;
        public bool CanHandle(ContentLocation location) => local.CanHandle(location);
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false) =>
            local.ListAsync(location, token, directoriesOnly);
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token)
        { Interlocked.Increment(ref Reads); return local.OpenReadAsync(location, token); }
        public ContentLocation? GetParent(ContentLocation location) => local.GetParent(location);
    }
    private sealed class ReusableCoverProvider : ISystemThumbnailProvider
    {
        public int Reads;
        public Task<Bitmap?> ReadAsync(ContentLocation location, int width, CancellationToken token)
        { Reads++; return Task.FromResult<Bitmap?>(ResourceBitmap()); }
    }
    private static void CheckThumbnailReuse(string fixture)
    {
        var baseline = ResourceBudget.Shared.Snapshot().GetValueOrDefault("thumbnail-pixels");
        ContentItem Item(string name)
        {
            var path = Path.Combine(fixture, name + ".psd"); File.WriteAllText(path, "local");
            return new(ContentLocation.Local(path), Path.GetFileName(path), false, null);
        }
        var first = Item("reuse-first"); var second = Item("reuse-second"); var third = Item("reuse-third");
        var provider = new ReusableCoverProvider();
        using var cache = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(new LocalContentSource()), provider), 1024, 2);
        PageBitmapLease Read(ContentItem item, int size = 192)
        { var task = cache.ReadAsync(item, size, default); Pump(task); return task.Result!; }
        using (var initial = Read(first))
        using (var reused = Read(first))
        {
            Check(ReferenceEquals(initial.Bitmap, reused.Bitmap) && provider.Reads == 1, "Returning to a cover reuses the same leased bitmap without another source read");
            Check(ResourceBudget.Shared.Snapshot()["thumbnail-pixels"] == baseline + 256, "Cache and multiple cover displays account for the same bitmap only once");
        }
        File.AppendAllText(first.Location.FilePath, "changed");
        using (Read(first)) Check(provider.Reads == 2, "Cover source replacement invalidates its memory cache key");
        using (Read(first, 256)) Check(provider.Reads == 3, "Different preview sizes do not reuse the wrong raster");
        using (Read(second)) { }
        using (var displayed = Read(third))
        {
            Check(cache.Count <= 2 && cache.CachedBytes <= 1024, "Cover LRU enforces both count and byte limits");
            try
            {
                ResourceBudget.Shared.UpdatePressure(95, 100, 0); cache.TrimForPressure();
                using var saved = new MemoryStream(); displayed.Bitmap.Save(saved);
                Check(cache.Count == 0 && saved.Length > 0, "Pressure eviction leaves the displayed cover alive until its lease is released");
            }
            finally { ResourceBudget.Shared.UpdatePressure(0, 100, 0); }
        }
        var late = new LateCoverProvider();
        using var shared = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(new LocalContentSource()), late));
        using var cancel = new CancellationTokenSource();
        var abandoned = shared.ReadAsync(first, 192, cancel.Token);
        var retained = shared.ReadAsync(first, 192, default);
        WaitUntil(() => late.Reads.Count == 1); Pump(Task.Delay(40)); cancel.Cancel();
        try { Pump(abandoned); throw new Exception("Canceled cover waiter completed"); } catch (OperationCanceledException) { }
        late.Reads[0].Result.SetResult(ResourceBitmap()); Pump(retained);
        using (var lease = retained.Result!)
        {
            shared.Dispose(); using var saved = new MemoryStream(); lease.Bitmap.Save(saved);
            Check(late.Reads.Count == 1 && saved.Length > 0, "Shared cover decode survives one canceled waiter and cache shutdown retains the display lease");
        }
        var folder = Directory.CreateDirectory(Path.Combine(fixture, "cached-folder")).FullName;
        var image = SchedulingImage(folder);
        using (var folders = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(new LocalContentSource()))))
        {
            var item = new ContentItem(ContentLocation.Local(folder), "folder", true, null);
            var firstCover = folders.ReadAsync(item, 192, default); Pump(firstCover);
            using var original = firstCover.Result!;
            var again = folders.ReadAsync(item, 192, default); Pump(again);
            using (again.Result) Check(ReferenceEquals(original.Bitmap, again.Result!.Bitmap), "Folder covers reuse pixels after metadata-only cover discovery");
            File.SetLastWriteTimeUtc(image, File.GetLastWriteTimeUtc(image).AddSeconds(2));
            var changed = folders.ReadAsync(item, 192, default); Pump(changed);
            using (changed.Result) Check(!ReferenceEquals(original.Bitmap, changed.Result!.Bitmap), "Changing a folder's cover file invalidates cached pixels even when the directory identity is unchanged");
        }
        var basic = new BasicCoverSource();
        using (var folders = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(basic))))
        {
            var item = new ContentItem(ContentLocation.Local(folder), "folder", true, null);
            var firstCover = folders.ReadAsync(item, 192, default); Pump(firstCover);
            using var original = firstCover.Result;
            Check(original is not null, "Folder covers retain the basic IContentSource fallback without the optional cover interface");
            var again = folders.ReadAsync(item, 192, default); Pump(again);
            using (again.Result) Check(ReferenceEquals(original!.Bitmap, again.Result!.Bitmap) && basic.Reads == 1,
                "Basic-source folder covers reuse pixels after fallback metadata discovery");
        }
        cache.Dispose();
        WaitUntil(() => ResourceBudget.Shared.Snapshot().GetValueOrDefault("thumbnail-pixels") == baseline);
        Check(true, "Closing cover caches and display leases returns the entire thumbnail reservation");
        var loaderProvider = new ReusableCoverProvider();
        using (var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(new LocalContentSource()), loaderProvider)))
        using (var before = new LazyCat.FileEntry(first))
        using (var after = new LazyCat.FileEntry(first))
        {
            loader.SetVisible([before]); WaitUntil(() => before.HasThumbnail && !loader.HasPending);
            var raster = before.Thumbnail;
            loader.Clear(); before.Dispose();
            loader.SetVisible([after]); WaitUntil(() => after.HasThumbnail && !loader.HasPending);
            Check(loaderProvider.Reads == 1 && ReferenceEquals(after.Thumbnail, raster),
                "Directory replacement and new entry objects reuse the loader's session cover cache");
        }
    }
}
