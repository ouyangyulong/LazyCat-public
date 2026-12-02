using Avalonia.Media.Imaging;
using LazyCat.Core;

namespace LazyCat.Services;

public readonly record struct PageDecodeSize(int Width, int Height)
{
    public bool Original => Width == 0 || Height == 0;
}

// The display and cache share a bitmap through independent leases, not copies.
public sealed class PageBitmapLease(Bitmap bitmap, Action release) : IDisposable
{
    private Action? release = release;
    public Bitmap Bitmap { get; } = bitmap;
    public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke();
    public static PageBitmapLease Own(Bitmap bitmap) => new(bitmap, bitmap.Dispose);
}

public sealed class ReadingPageCache(IPageDecoder decoder, long budget = ReadingPrefetchWindow.MaximumBytes) : IDisposable
{
    private sealed record Key(string Path, string? Member, long Length, long Modified, PageDecodeSize Size, int? DocumentPage);
    private sealed class Entry(Key key, Bitmap bitmap)
    {
        public Key Key { get; } = key;
        public Bitmap Bitmap { get; } = bitmap;
        public long Bytes { get; } = (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
        public int References { get; set; } = 1; // Pending decode owns the initial reference.
        public IDisposable? Reservation { get; set; }
    }
    private sealed class Pending(Key key, ContentLocation location, PageDecodeSize size)
    {
        public Key Key { get; } = key;
        public ContentLocation Location { get; } = location;
        public PageDecodeSize Size { get; } = size;
        public CancellationTokenSource Cancellation { get; } = new();
        public Task<Entry> Task { get; set; } = null!;
        public int Users { get; set; }
        public bool Released { get; set; }
        public bool Speculative { get; set; }
        public ImageReadGate.Priority Priority { get; set; } = new(false);
        public bool ReservedForForeground { get; set; }
    }
    private readonly object gate = new();
    private readonly Dictionary<Key, Entry> cached = new();
    private readonly Dictionary<string, (long Length, long Modified)> sourceVersions = new();
    private readonly HashSet<string> changedSources = new();
    private readonly Dictionary<Key, Pending> pending = new();
    private readonly LinkedList<Key> recent = new();
    private CancellationTokenSource? prefetch;
    private List<ContentItem> plan = new();
    private PageDecodeSize planSize;
    private int generation;
    private bool disposed;
    private bool prefetchBlocked;
    private long estimatedPageBytes;
    private long bytes;
    private long hits;
    private long decodes;
    public long CachedBytes { get { lock (gate) return bytes; } }
    public int Count { get { lock (gate) return cached.Count; } }
    public long HitCount { get { lock (gate) return hits; } }
    public long DecodeCount { get { lock (gate) return decodes; } }
    internal event Action? DocumentPagesChanged;
    internal int[] PreparedDocumentPages(string source, PageDecodeSize size)
    {
        var path = OperatingSystem.IsWindows() ? source.ToUpperInvariant() : source;
        lock (gate)
            return changedSources.Contains(path) ? [] : cached.Keys
                .Where(key => key.Path == path && key.Size == size && key.DocumentPage.HasValue)
                .Select(key => key.DocumentPage!.Value).ToArray();
    }
    public bool ContainsAll(IEnumerable<ContentItem> pages, PageDecodeSize size)
    {
        var keys = pages.Select(page => Identify(page.Location, size)).ToArray();
        lock (gate) return !disposed && keys.Length > 0 && keys.All(key => !changedSources.Contains(key.Path) && cached.ContainsKey(key));
    }

    private static Key Identify(ContentLocation location, PageDecodeSize size)
    {
        var version = SourceVersion.Capture(location.FilePath);
        var path = OperatingSystem.IsWindows() ? location.FilePath.ToUpperInvariant() : location.FilePath;
        return new(path, location.MemberPath, version.Length,
            version.Exists ? version.Modified.Ticks : 0, size, location.DocumentPageIndex);
    }

    public Task<PageBitmapLease> ReadAsync(ContentLocation location, PageDecodeSize size, CancellationToken token) =>
        ReadAsync(location, size, token, speculative: false);
    private async Task<PageBitmapLease> ReadAsync(ContentLocation location, PageDecodeSize size, CancellationToken token, bool speculative)
    {
        token.ThrowIfCancellationRequested();
        var key = Identify(location, size);
        bool changed;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            changed = SourceChanged(key, remember: false);
        }
        if (changed) return PageBitmapLease.Own(await ChangedPlaceholder(location, token).ConfigureAwait(false));
        Pending work;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (cached.TryGetValue(key, out var entry))
            {
                hits++;
                recent.Remove(key); recent.AddLast(key);
                return Lease(entry);
            }
            if (!pending.TryGetValue(key, out work!) || work.Cancellation.IsCancellationRequested)
            {
                if (!speculative) TrimBeforeForegroundRead(location);
                work = new(key, location, size) { Users = 1, Speculative = speculative, Priority = new(speculative) };
                pending[key] = work;
                var created = work;
                work.Task = Task.Run(() => DecodeAsync(created));
                _ = work.Task.ContinueWith(_ => Cleanup(created), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            else { work.Users++; if (!speculative) { work.Speculative = false; work.ReservedForForeground = false; work.Priority.Promote(); } }
        }
        try
        {
            var entry = await work.Task.WaitAsync(token).ConfigureAwait(false);
            lock (gate) { token.ThrowIfCancellationRequested(); return Lease(entry); }
        }
        finally
        {
            lock (gate)
            {
                work.Users--;
                if (work.Users == 0 && !work.Task.IsCompleted && !work.ReservedForForeground) work.Cancellation.Cancel();
                Cleanup(work);
            }
        }
    }

    // Metadata is checked only as part of an existing page request, never by a
    // watcher, timer or directory scan. A refresh/new directory accepts a new version.
    private bool SourceChanged(Key key, bool remember = true)
    {
        var version = (key.Length, key.Modified);
        if (sourceVersions.TryGetValue(key.Path, out var original) && original != version)
            changedSources.Add(key.Path);
        else if (remember) sourceVersions.TryAdd(key.Path, version);
        return changedSources.Contains(key.Path);
    }
    private static async Task<Bitmap> ChangedPlaceholder(ContentLocation location, CancellationToken token)
    {
        ContentDisplayIssues.Set(location, ContentDisplayScope.Reading, null, ContentDisplayIssues.Capture(location));
        return await FilePlaceholderPages.CreateAsync(location, token, sourceChanged: true).ConfigureAwait(false);
    }
    public void ResetSourceVersions()
    {
        lock (gate) { Clear(); sourceVersions.Clear(); changedSources.Clear(); }
    }

    private PageBitmapLease Lease(Entry entry)
    {
        entry.References++;
        return new(entry.Bitmap, () => { lock (gate) Release(entry); });
    }
    private static void Release(Entry entry)
    {
        if (--entry.References == 0) { entry.Bitmap.Dispose(); entry.Reservation?.Dispose(); }
    }
    private void Cleanup(Pending work)
    {
        lock (gate)
        {
            if (work.Users != 0 || !work.Task.IsCompleted || work.Released) return;
            if (pending.TryGetValue(work.Key, out var active) && ReferenceEquals(active, work)) pending.Remove(work.Key);
            // Cleanup can run both from the waiter and from the completion continuation.
            work.Released = true;
            if (work.Task.IsCompletedSuccessfully) Release(work.Task.Result);
            else _ = work.Task.Exception; // Observe background failures, including when all waiters cancelled.
            work.Cancellation.Dispose();
        }
    }
    private async Task<Entry> DecodeAsync(Pending work)
    {
        var token = work.Cancellation.Token;
        Interlocked.Increment(ref decodes);
        Bitmap bitmap;
        using var background = work.Speculative ? BackgroundFileRead.Enter() : null;
        using (ImageReadGate.PriorityScope(work.Priority))
            bitmap = await decoder.DecodeAsync(work.Location, token, work.Size).ConfigureAwait(false);
        bool changed;
        try
        {
            token.ThrowIfCancellationRequested();
            // The provider can block while reading file metadata. Keep it
            // outside the lock also used to cancel work and release the cache.
            var version = Identify(work.Location, work.Size);
            lock (gate)
            {
                if (disposed || token.IsCancellationRequested) throw new OperationCanceledException(token);
                changed = SourceChanged(version);
                if (FilePlaceholderPages.IsSourceChanged(bitmap)) { changedSources.Add(work.Key.Path); changed = true; }
            }
        }
        catch { bitmap.Dispose(); throw; }
        if (changed)
        {
            bitmap.Dispose();
            bitmap = await ChangedPlaceholder(work.Location, token).ConfigureAwait(false);
        }
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested) { bitmap.Dispose(); throw new OperationCanceledException(token); }
            var entry = new Entry(work.Key, bitmap);
            try { entry.Reservation = ResourceBudget.Shared.Reserve("reading-pixels", entry.Bytes, work.Speculative); }
            catch { bitmap.Dispose(); throw; }
            if (changed) return entry;
            // The requested original may itself exceed the speculative cache budget.
            // Keep it only through display leases, and stop speculative huge decodes.
            // Failures remain retryable even when file timestamps haven't changed (permissions, credentials, memory).
            if (FilePlaceholderPages.IsPlaceholder(bitmap) && !FilePlaceholderPages.IsUnsupported(work.Location)) return entry;
            if (!work.Speculative) estimatedPageBytes = entry.Bytes;
            if (entry.Bytes > budget || work.Speculative && (cached.Count >= ReadingPrefetchWindow.MaximumPages || bytes + entry.Bytes > budget))
            { prefetchBlocked = true; return entry; }
            entry.References++; // Cache ownership; independent from caller/display ownership.
            cached.Add(work.Key, entry); recent.AddLast(work.Key); bytes += entry.Bytes;
            while (cached.Count > ReadingPrefetchWindow.MaximumPages || bytes > budget) Remove(recent.First!.Value);
            if (work.Key.DocumentPage.HasValue) DocumentPagesChanged?.Invoke();
            return entry;
        }
    }
    private void Remove(Key key)
    {
        if (!cached.Remove(key, out var entry)) return;
        recent.Remove(key); bytes -= entry.Bytes; Release(entry);
        if (key.DocumentPage.HasValue) DocumentPagesChanged?.Invoke();
    }

    public void Configure(IReadOnlyList<ContentItem> pages, int start, int end, PageDecodeSize size, int direction,
        CancellationToken token = default)
    {
        var window = ReadingPrefetchWindow.Select(pages.Count, start, end, direction).Select(index => pages[index]).ToArray();
        ConfigureWindow(window,end-start+1,size,token);
    }

    internal void ConfigureWindow(IReadOnlyList<ContentItem> window, int visibleCount, PageDecodeSize size,
        CancellationToken token)
    {
        var keys = window.Select(page =>
        {
            token.ThrowIfCancellationRequested();
            return Identify(page.Location, size);
        }).ToArray();
        var current = keys.Take(visibleCount).ToHashSet();
        var desired = keys.ToHashSet();
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (disposed) return;
            foreach (var work in pending.Values.Where(work => current.Contains(work.Key)))
            { work.Speculative = false; work.ReservedForForeground = true; work.Priority.Promote(); }
            prefetch?.Cancel(); prefetch?.Dispose(); prefetch = null;
            generation++;
            prefetchBlocked = false;
            plan = window.Skip(visibleCount).ToList(); planSize = size;
            // Promote an in-flight neighbour when it is now a requested page. Other
            // speculative reads are cancelled before foreground work enters the decoder.
            foreach (var work in pending.Values.Where(work => !current.Contains(work.Key)).ToArray()) work.Cancellation.Cancel();
            foreach (var key in cached.Keys.Where(key => !desired.Contains(key)).ToArray()) Remove(key);
        }
    }

    public void StartPrefetch()
    {
        lock (gate)
        {
            if (disposed || prefetch is not null || prefetchBlocked || ResourceBudget.Shared.UnderPressure) return;
            prefetch = new();
            _ = PrefetchAsync(plan.ToArray(), planSize, generation, prefetch.Token);
        }
    }
    public void PauseNavigationReads()
    {
        lock (gate)
        {
            generation++;
            prefetch?.Cancel(); prefetch?.Dispose(); prefetch = null;
            foreach (var work in pending.Values.ToArray()) work.Cancellation.Cancel();
            plan.Clear();
            prefetchBlocked = true;
        }
    }
    private long EstimatePrefetchWorkingBytes(ContentItem item)
    {
        // The encoded member remains alive during decode. Four display-sized
        // pixel buffers cover the ordinary reduced-image working estimate, not
        // just the final cache entry. Decoders still reserve their actual buffers
        // before allocation; native internals are not a process-wide hard cap.
        var input = !item.Location.IsLocal && item.Location.DocumentPageIndex is null
            ? (item.Size is >= 0 ? item.Size.Value : ZipContentSource.MaxMemberBytes) : 0;
        try { return checked(input + Math.Max(estimatedPageBytes, 1L << 20) * 4 + (256L << 10)); }
        catch (OverflowException) { return long.MaxValue; }
    }
    private void TrimBeforeForegroundRead(ContentLocation location)
    {
        var input = !location.IsLocal && location.DocumentPageIndex is null ? ZipContentSource.MaxMemberBytes : 0;
        var required = input + Math.Max(16L << 20, estimatedPageBytes * 4);
        if (!ResourceBudget.Shared.UnderPressure && required <= ResourceBudget.Shared.Limit - ResourceBudget.Shared.Used) return;
        foreach (var work in pending.Values.Where(value => value.Speculative).ToArray()) work.Cancellation.Cancel();
        // Remove only cache ownership. Display leases and still-running producers
        // retain their reservations until the real consumers/producers finish.
        while (recent.First is not null && required > ResourceBudget.Shared.Limit - ResourceBudget.Shared.Used)
            Remove(recent.First.Value);
    }
    private async Task PrefetchAsync(ContentItem[] items, PageDecodeSize size, int expected, CancellationToken token)
    {
        foreach (var item in items)
        {
            var location = item.Location;
            lock (gate) if (disposed || generation != expected || token.IsCancellationRequested || prefetchBlocked
                || estimatedPageBytes > budget - bytes || ResourceBudget.Shared.UnderPressure
                || EstimatePrefetchWorkingBytes(item) > ResourceBudget.Shared.Limit - ResourceBudget.Shared.Used) return;
            try
            {
                if (!await Task.Run(() => decoder.CanPrefetch(location), token).ConfigureAwait(false)) continue;
                using var lease = await ReadAsync(location, size, token, speculative: true).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception) { } // Speculative errors never open dialogs or block later pages.
        }
    }
    public void TrimForPressure()
    {
        if (!ResourceBudget.Shared.UnderPressure) return;
        lock (gate)
        {
            prefetch?.Cancel(); prefetch?.Dispose(); prefetch = null;
            foreach (var work in pending.Values.Where(value => value.Speculative).ToArray()) work.Cancellation.Cancel();
            foreach (var key in cached.Keys.ToArray()) Remove(key);
        }
    }
    public void Clear()
    {
        lock (gate)
        {
            generation++;
            prefetch?.Cancel(); prefetch?.Dispose(); prefetch = null;
            foreach (var work in pending.Values.ToArray()) work.Cancellation.Cancel();
            foreach (var key in cached.Keys.ToArray()) Remove(key);
            plan.Clear();
            estimatedPageBytes = 0;
        }
    }
    public void Dispose() { lock (gate) { disposed = true; Clear(); } }
}
