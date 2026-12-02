using LazyCat.Core;

namespace LazyCat.Services;

// UI-owned viewport requests; worker count follows settings and resource pressure.
public sealed class VisibleThumbnailLoader : IDisposable
{
    private readonly ThumbnailService thumbnails;
    private readonly ThumbnailMemoryCache cache;
    private readonly ISystemIconProvider icons;
    public VisibleThumbnailLoader(ThumbnailService thumbnails, ISystemIconProvider? icons = null,
        ThumbnailDiskCache? disk = null, int concurrentLoads = 2)
    {
        this.thumbnails = thumbnails;
        cache = new(thumbnails, Math.Clamp(LazyCat.Core.ResourceBudget.Shared.Limit / 8, 16L << 20, 128L << 20),
            int.MaxValue, disk);
        loadLimit = concurrentLoads;
        this.icons = icons ?? new PlatformSystemIconProvider();
        LazyCat.Core.ArchiveHealth.Changed += HealthChanged;
    }
    private void HealthChanged(string path) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (stopped) return;
        foreach (var entry in active.Keys.Where(entry => LazyCat.Core.FileOrdering.PathComparer.Equals(entry.Location.FilePath, path)))
            entry.RefreshArchiveHealth();
    });
    private bool stopped;
    private int loadLimit;
    public int PeakConcurrentLoads { get; private set; }
    public void SetConcurrentLoads(int value) { loadLimit = value; Schedule(); }
    public void ClearMemoryCache(bool reloadVisible = false)
    {
        cache.Clear();
        // Directory switches call this after PauseAsync has drained producers.
        // Keep display leases while rebuilding previews in the new disk store.
        if (reloadVisible) foreach (var request in active.Values) request.NeedsReload = true;
    }
    private bool paused;
    private string? pausedPath;
    private readonly Dictionary<Task, FileEntry> reads = new();
    private readonly Dictionary<Task, FileEntry> availabilityReads = new();
    private int pixelSide = 192;
    // Removed viewport requests may still be releasing native resources. They
    // continue to occupy worker slots until their Load task actually finishes.
    public bool HasPending => reads.Count > 0 || active.Values.Any(request => !request.Completed);
    private sealed class Request
    {
        public CancellationTokenSource Cancellation { get; } = new();
        public bool Completed { get; set; }
        public bool NeedsReload { get; set; }
        public bool Started { get; set; }
        public long VisibleAt { get; } = System.Diagnostics.Stopwatch.GetTimestamp();
        public int Priority { get; init; }
        public int ViewportOrder { get; set; }
    }
    private readonly Dictionary<FileEntry, Request> active = new();

    private static void Cancel(Request request)
    {
        if (request.Completed) return;
        request.Cancellation.Cancel();
        if (!request.Started) { request.Completed = true; request.Cancellation.Dispose(); }
    }

    private void Schedule()
    {
        if (stopped || paused && pausedPath is null) return;
        var limit = LazyCat.Core.ResourceBudget.Shared.UnderPressure ? 1 : loadLimit;
        while (reads.Count < limit)
        {
            var next = active.Where(pair => !pair.Value.Started && !pair.Value.Completed
                    && !(paused && AffectsPausedPath(pair.Key))
                    && !(IsSlowWork(pair.Key) && reads.Values.Count(IsSlowWork) >= Math.Max(1, limit - 1)))
                .OrderBy(pair => pair.Value.Priority)
                .ThenBy(pair => OperatingSystem.IsWindows() ? pair.Value.ViewportOrder : pair.Key.Item.Size ?? 0)
                .FirstOrDefault();
            if (next.Key is null) return;
            next.Value.Started = true;
            var read = Load(next.Key, next.Value);
            reads.Add(read, next.Key);
            PeakConcurrentLoads = Math.Max(PeakConcurrentLoads, reads.Count);
            _ = ForgetAsync(read);
        }
    }

    // Keep one outer worker available for ordinary files while slow sources
    // progress. Multiple archives can validate fairly; preparation stays bounded.
    private static bool IsSlowWork(FileEntry entry) => LazyCat.Core.PreviewWorkPolicy.IsSlow(entry.Item);

    public void SetVisible(IReadOnlyList<FileEntry> entries)
    {
        if (stopped || paused && pausedPath is null) return;
        var visible = entries.ToHashSet();
        foreach (var entry in active.Keys.Where(entry => !visible.Contains(entry)).ToArray())
        {
            active.Remove(entry, out var request);
            Cancel(request!);
            entry.SetThumbnail(null);
            entry.SetSystemIcon(null);
        }
        // A solid archive cover may replay hundreds of MiB. Queue real image files
        // and ordinary type icons before covers, using the same bounded workers.
        var ordered = entries.OrderBy(PreviewPriority).ToArray();
        if (!OperatingSystem.IsWindows() && ordered.Any(entry => PreviewPriority(entry) == 0
            && (!active.TryGetValue(entry, out var request) || request.NeedsReload)))
        {
            foreach (var pair in active.Where(pair => pair.Value.Priority >= 2 && !pair.Value.Completed))
            { Cancel(pair.Value); pair.Value.NeedsReload = true; }
        }
        for (var index = 0; index < ordered.Length; index++)
        {
            var entry = ordered[index];
            entry.RefreshArchiveHealth();
            if (paused && AffectsPausedPath(entry)) continue;
            if (active.TryGetValue(entry, out var previous) && !previous.NeedsReload)
            {
                previous.ViewportOrder = index;
                continue;
            }
            var request = new Request { Priority = PreviewPriority(entry), ViewportOrder = index };
            active[entry] = request;
        }
        Schedule();
    }

    private int PreviewPriority(FileEntry entry)
    {
        if (active.TryGetValue(entry, out var request) && request.Priority >= 2
            && (!request.Completed || request.NeedsReload)) return request.Priority;
        return InitialPreviewPriority(entry);
    }

    private static int InitialPreviewPriority(FileEntry entry)
    {
        return entry.Availability.Residence == FileResidence.Cloud ? 3 : entry.IsDirectory || FileFormats.IsReadableArchive(entry.Name)
            || FileFormats.IsPdf(entry.Name) ? 2 : FileFormats.CanReadInternally(entry.Name) ? 0 : 1;
    }

    public void Clear()
    {
        foreach (var pair in active)
        {
            Cancel(pair.Value);
            pair.Key.SetThumbnail(null); pair.Key.SetSystemIcon(null);
        }
        active.Clear();
    }
    private bool refreshingAvailability;
    private bool availabilityRefreshRequested;
    internal void ForgetEntries(IEnumerable<FileEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (active.Remove(entry, out var request)) Cancel(request);
            entry.SetThumbnail(null); entry.SetSystemIcon(null);
        }
    }
    private Task<LazyCat.Core.FileAvailability> ReadAvailability(FileEntry entry) => Task.Run(() =>
    {
        var value = thumbnails.ReadAvailability(entry.Location);
        if (value.Managed && OperatingSystem.IsWindows()) value = value with { Syncing = (SystemFileProperties.ReadSyncTransfer(entry.Location.FilePath) & 4) != 0 };
        return value;
    });
    public void MaintainResources()
    {
        cache.TrimForPressure();
        if (paused || stopped) return;
        Schedule();
        if (!refreshingAvailability) RefreshVisibleAvailability();
    }

    internal void RefreshVisibleAvailability()
    {
        if (paused || stopped) return;
        availabilityRefreshRequested = true;
        if (!refreshingAvailability) _ = RefreshAvailabilityAsync();
    }

    private async Task RefreshAvailabilityAsync()
    {
        refreshingAvailability = true;
        try
        {
            while (availabilityRefreshRequested && !stopped && !paused)
            {
                availabilityRefreshRequested = false;
                foreach (var (entry, request) in active.ToArray())
                {
                    if (stopped || paused) break;
                    if (!active.TryGetValue(entry, out var current) || current != request) continue;
                    var before = entry.Availability;
                    var probe = ReadAvailability(entry);
                    availabilityReads.Add(probe, entry);
                    FileAvailability value;
                    try { value = await probe; }
                    finally { availabilityReads.Remove(probe); }
                    // A newer load, scroll, or refresh can supersede the metadata probe.
                    if (stopped || paused || !active.TryGetValue(entry, out current) || current != request
                        || entry.Availability != before || value == before) continue;
                    entry.SetAvailability(value);
                    if (value.CanPreview != before.CanPreview || request.Completed && !entry.HasThumbnail)
                    {
                        Cancel(request);
                        active[entry] = new Request { Priority = InitialPreviewPriority(entry) };
                        Schedule();
                    }
                }
            }
        }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error.Message); }
        finally { refreshingAvailability = false; }
    }
    private async Task ForgetAsync(Task read)
    {
        try { await read; }
        finally { reads.Remove(read); Schedule(); }
    }
    private bool AffectsPausedPath(FileEntry entry) => pausedPath is null
        || LazyCat.Core.FilePathChanges.Rewrite(entry.Location.FilePath, pausedPath, null, true) is null
        || entry.IsDirectory && LazyCat.Core.FilePathChanges.Rewrite(pausedPath, entry.Location.FilePath, null, true) is null;

    private bool IsCurrent(FileEntry entry, Request request, int requestedSide) => !stopped
        && !request.Cancellation.IsCancellationRequested && requestedSide == pixelSide
        && active.TryGetValue(entry, out var current) && ReferenceEquals(current, request)
        && !(paused && AffectsPausedPath(entry));

    public async Task PauseAsync(string? path = null, CancellationToken token = default)
    {
        paused = true;
        pausedPath = path;
        // Decoded bitmaps do not hold source files open. Keep them displayed while
        // draining only unfinished reads, so a failed file operation never blanks tiles.
        var interrupted = active.Where(pair => AffectsPausedPath(pair.Key) && !pair.Value.Completed).ToArray();
        foreach (var pair in interrupted) { pair.Value.NeedsReload = true; Cancel(pair.Value); }
        // Include older cancelled viewport reads: native handlers can finish late.
        await Task.WhenAll(reads.Concat(availabilityReads).Where(pair => AffectsPausedPath(pair.Value)).Select(pair => pair.Key).ToArray()).WaitAsync(token);
    }
    public void Resume() { paused = false; pausedPath = null; SetVisible(active.Keys.ToArray()); }

    public void SetPixelSide(int value)
    {
        value = Math.Clamp(value, 1, 1024);
        if (pixelSide == value) return;
        if (paused)
        {
            pixelSide = value;
            foreach (var request in active.Values)
            {
                request.NeedsReload = true;
                Cancel(request);
            }
            return;
        }
        var visible = active.Keys.ToArray();
        Clear();
        pixelSide = value;
        SetVisible(visible);
    }

    public void Dispose()
    {
        paused = false;
        Clear();
        stopped = true;
        cache.Dispose();
        LazyCat.Core.ArchiveHealth.Changed -= HealthChanged;
    }

    private async Task Load(FileEntry entry, Request request)
    {
        var requestedSide = pixelSide;
        try
        {
            // Yield once so the bounded worker is registered before any synchronous provider completes.
            await Task.Yield();
            var availability = await ReadAvailability(entry);
            if (!IsCurrent(entry, request, requestedSide)) return;
            entry.SetAvailability(availability);
            if (!availability.CanPreview)
            {
                await LoadIconAsync(entry, request, requestedSide);
                return;
            }
            if ((OperatingSystem.IsMacOS() || OperatingSystem.IsWindows()) && LazyCat.Core.FileFormats.IsMedia(entry.Name))
            {
                var playable = OperatingSystem.IsMacOS()
                    ? await MacMediaSupport.ReadAsync(entry.Location, request.Cancellation.Token)
                    : await WindowsMediaSupport.ReadAsync(entry.Location, request.Cancellation.Token);
                if (!IsCurrent(entry, request, requestedSide)) return;
                entry.SetMediaSupport(playable);
                if (!playable)
                {
                    await LoadIconAsync(entry, request, requestedSide);
                    return;
                }
            }
            // Without a system thumbnail backend these formats use type icons directly.
            if (!thumbnails.UsesSystemThumbnails && !entry.IsDirectory && !entry.Item.IsPackage
                && LazyCat.Core.FileFormats.Classify(entry.Name) is LazyCat.Core.FileFamily.Office or LazyCat.Core.FileFamily.Text or LazyCat.Core.FileFamily.Markdown)
            {
                await LoadIconAsync(entry, request, requestedSide);
                return;
            }
            // Cold PDF work retains its quiet period inside the cache; a hit
            // must not pay the same delay whenever it re-enters the viewport.
            request.Cancellation.Token.ThrowIfCancellationRequested();
            if (!IsCurrent(entry, request, requestedSide)) return;
            // Folder cover discovery can be slow on a cloud/network location. Show the real
            // Mac folder icon first so loading never flashes the old Windows-yellow placeholder.
            var folderIconLoaded = OperatingSystem.IsMacOS() && entry.IsDirectory;
            if (folderIconLoaded)
            {
                await LoadIconAsync(entry, request, requestedSide);
                if (!IsCurrent(entry, request, requestedSide)) return;
            }
            PageBitmapLease? image = null;
            try { image = await cache.ReadAsync(entry.Item, requestedSide, request.Cancellation.Token, request.VisibleAt); }
            catch (Exception error) when (error is not OperationCanceledException)
            { System.Diagnostics.Trace.WriteLine($"Thumbnail unavailable: {entry.Name}: {error.Message}"); }
            if (!IsCurrent(entry, request, requestedSide)) image?.Dispose();
            else
            {
                entry.RefreshArchiveHealth();
                entry.SetThumbnailLease(image);
                if (image is null && !folderIconLoaded) await LoadIconAsync(entry, request, requestedSide);
            }
        }
        catch (OperationCanceledException) { }
        // Failed platform icon reads leave the built-in placeholder visible.
        catch (Exception) { }
        finally
        {
            // Keep the completed marker until the entry leaves the viewport.
            request.Completed = true;
            request.Cancellation.Dispose();
        }
    }

    private async Task LoadIconAsync(FileEntry entry, Request request, int side)
    {
        var token = request.Cancellation.Token;
        var icon = entry.IsDirectory || entry.Item.IsPackage
            ? await icons.ReadAsync(entry.Item, token) : await icons.ReadTypeAsync(entry.Item, token);
        if (IsCurrent(entry, request, side)) entry.SetSystemIcon(icon);
        else icon?.Dispose();
    }
}
