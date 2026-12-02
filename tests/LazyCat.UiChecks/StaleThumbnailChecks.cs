using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class LateCoverProvider : ISystemThumbnailProvider
    {
        public sealed record Read(ContentLocation Location, int Side, CancellationToken Token, TaskCompletionSource<Bitmap?> Result);
        public List<Read> Reads { get; } = [];
        public Task<Bitmap?> ReadAsync(ContentLocation location, int width, CancellationToken token)
        {
            var read = new Read(location, width, token, new(TaskCreationOptions.RunContinuationsAsynchronously));
            Reads.Add(read); return read.Result.Task; // Deliberately ignore cancellation, like a late native completion.
        }
    }
    private sealed class NoCoverIcons : ISystemIconProvider
    {
        public Task<Bitmap?> ReadAsync(ContentItem item, CancellationToken token) => Task.FromResult<Bitmap?>(null);
    }
    private sealed class CoverAvailability(Func<ContentLocation, Task> prepare) : IContentFileAvailability
    {
        public bool IsDataLess(ContentLocation location) => false;
        public Task PrepareAsync(ContentLocation location, CancellationToken token) => prepare(location);
    }
    private static void CheckStaleThumbnails(string fixture)
    {
        FileEntry Entry(string name)
        {
            var path = Path.Combine(fixture, name);
            File.WriteAllBytes(path, Array.Empty<byte>()); // Real metadata; controlled provider supplies the artwork.
            return new(new(ContentLocation.Local(path), name, false, null));
        }
        VisibleThumbnailLoader Loader(LateCoverProvider provider) => new(new ThumbnailService(new ContentSources(new LocalContentSource()), provider), new NoCoverIcons());
        var provider = new LateCoverProvider();
        using (var loader = Loader(provider))
        using (var first = Entry("stale-first.psd"))
        using (var second = Entry("stale-second.psd"))
        using (var queued = Entry("stale-queued.psd"))
        using (var current = Entry("stale-current.psd"))
        {
            loader.SetVisible([first, second, queued]); WaitUntil(() => provider.Reads.Count == 2);
            loader.Clear();
            Check(loader.HasPending && provider.Reads.All(read => read.Token.IsCancellationRequested),
                "Cleared thumbnail jobs remain pending until native cleanup finishes");
            loader.SetVisible([current]); Pump(Task.Delay(20));
            Check(provider.Reads.Count == 2, "Late canceled workers keep their slots instead of exceeding the concurrency limit");
            provider.Reads[0].Result.SetResult(ResourceBitmap()); provider.Reads[1].Result.SetResult(ResourceBitmap());
            WaitUntil(() => provider.Reads.Count == 3);
            Check(provider.Reads[2].Location == current.Location && !first.HasThumbnail && !second.HasThumbnail,
                "Folder replacement discards queued work and rejects old cover results");
            var bitmap = ResourceBitmap(); provider.Reads[2].Result.SetResult(bitmap); WaitUntil(() => !loader.HasPending);
            Check(ReferenceEquals(current.Thumbnail, bitmap), "The latest viewport starts as soon as obsolete workers drain");
        }
        provider = new();
        using (var loader = Loader(provider))
        using (var entry = Entry("stale-return.psd"))
        {
            loader.SetVisible([entry]); WaitUntil(() => provider.Reads.Count == 1);
            loader.SetVisible([]); loader.SetVisible([entry]); WaitUntil(() => provider.Reads.Count == 2);
            var latest = ResourceBitmap(); provider.Reads[1].Result.SetResult(latest); WaitUntil(() => entry.HasThumbnail);
            provider.Reads[0].Result.SetResult(ResourceBitmap()); WaitUntil(() => !loader.HasPending);
            Check(ReferenceEquals(entry.Thumbnail, latest), "Returning to the same entry cannot let an older request overwrite its new cover");
            File.AppendAllText(entry.Location.FilePath, " force a fresh in-flight read for the size-change check");
            loader.Clear(); loader.SetVisible([entry]); WaitUntil(() => provider.Reads.Count == 3);
            loader.SetPixelSide(384); WaitUntil(() => provider.Reads.Count == 4);
            Check(provider.Reads[2].Token.IsCancellationRequested && provider.Reads[3].Side == 384,
                "Changing thumbnail resolution cancels the old size and requests the current size");
            latest = ResourceBitmap(); provider.Reads[3].Result.SetResult(latest); WaitUntil(() => entry.HasThumbnail);
            provider.Reads[2].Result.SetResult(ResourceBitmap()); WaitUntil(() => !loader.HasPending);
            Check(ReferenceEquals(entry.Thumbnail, latest), "A late old-resolution bitmap cannot replace the current-resolution result");
            File.AppendAllText(entry.Location.FilePath, " force a fresh in-flight read for the shutdown check");
            loader.Clear(); loader.SetVisible([entry]); WaitUntil(() => provider.Reads.Count == 5);
            loader.Dispose(); provider.Reads[4].Result.SetResult(ResourceBitmap()); WaitUntil(() => !loader.HasPending);
            loader.SetVisible([entry]); Pump(Task.Delay(20));
            Check(!entry.HasThumbnail && provider.Reads.Count == 5, "Shutdown discards late bitmaps and prevents queued work from restarting");
        }
        provider = new();
        using (var loader = Loader(provider))
        using (var entry = Entry("stale-replaced.psd"))
        {
            File.WriteAllText(entry.Location.FilePath, "first");
            loader.SetVisible([entry]); WaitUntil(() => provider.Reads.Count == 1);
            File.AppendAllText(entry.Location.FilePath, " replaced while the provider was reading");
            provider.Reads[0].Result.SetResult(ResourceBitmap()); WaitUntil(() => !loader.HasPending);
            Check(!entry.HasThumbnail, "A source replaced during preview generation cannot publish its old cover");
            loader.Clear(); loader.SetVisible([entry]); WaitUntil(() => provider.Reads.Count == 2);
            var latest = ResourceBitmap(); provider.Reads[1].Result.SetResult(latest); WaitUntil(() => !loader.HasPending);
            Check(ReferenceEquals(entry.Thumbnail, latest), "Refreshing a changed source can generate a current cover normally");
        }
        provider = new();
        using (var entry = Entry("stale-hydrated.psd"))
        {
            File.WriteAllText(entry.Location.FilePath, "placeholder");
            var availability = new CoverAvailability(location => { File.AppendAllText(location.FilePath, " downloaded and ready"); return Task.CompletedTask; });
            var service = new ThumbnailService(new ContentSources(new LocalContentSource()), provider, availability);
            var read = service.ReadAsync(entry.Item, default); WaitUntil(() => provider.Reads.Count == 1);
            var bitmap = ResourceBitmap(); provider.Reads[0].Result.SetResult(bitmap); Pump(read);
            using var result = read.Result;
            Check(ReferenceEquals(result, bitmap), "File hydration before preview reading is not mistaken for a stale source replacement");
        }
        provider = new();
        using (var entry = Entry("stale-preparing.psd"))
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = false;
            var availability = new CoverAvailability(_ => { started = true; return ready.Task; });
            using var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(new LocalContentSource()), provider, availability), new NoCoverIcons());
            loader.SetVisible([entry]); WaitUntil(() => started);
            loader.Clear(); ready.SetResult(); WaitUntil(() => !loader.HasPending);
            Check(provider.Reads.Count == 0, "A canceled availability wait cannot start a native preview provider after it finishes late");
        }
    }
}
