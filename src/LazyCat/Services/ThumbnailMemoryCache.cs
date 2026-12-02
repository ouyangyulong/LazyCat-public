using Avalonia.Media.Imaging;
using LazyCat.Core;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LazyCat.Services;

// Session-only pixel reuse. Displays and the LRU own independent leases.
public sealed class ThumbnailMemoryCache(ThumbnailService thumbnails, long limit = 64L << 20, int capacity = 256,
    ThumbnailDiskCache? disk = null) : IDisposable
{
    private sealed record Key(string Path, string? Member, int? Page, int Side, SourceVersion Stamp, string? Cover, SourceVersion CoverStamp, long DirectoryVersion,
        string? Digest, long Generation,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LocalPreviewRevision? WindowsRevision,
        // The versioned field changes only APFS keys. A null value preserves existing digest keys.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MacPreviewRevision? MacRevisionV1);
    private sealed record Observation(Key Key, ContentItem? FolderCover);
    private readonly long byteLimit = limit >= 0 ? limit : throw new ArgumentOutOfRangeException(nameof(limit));
    private readonly int countLimit = capacity >= 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));
    private sealed class Entry(Bitmap bitmap, IDisposable reservation)
    {
        public Bitmap Bitmap { get; } = bitmap;
        public IDisposable Reservation { get; } = reservation;
        public long Bytes { get; } = (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
        public int References = 1;
    }
    private sealed class Work
    {
        public long? VisibleAt;
        public CancellationTokenSource Cancellation { get; } = new();
        public Task<Entry?> Task = null!;
        public int Users;
        public int Interested;
        public bool Released;
    }
    // Only a successfully parsed, explicitly absent cover is remembered. Native
    // failures, cancellation and resource refusals must remain retryable.
    private readonly Dictionary<Key, IDisposable> absentCovers = new();
    private readonly LinkedList<Key> absentOrder = new();
    private sealed class HashGate { public ResourceLoadGate Gate { get; } = new(1); public int Users; }
    private readonly Dictionary<string, HashGate> hashGates = new(StringComparer.Ordinal);
    private readonly object gate = new();
    private readonly Dictionary<Key, Entry> cached = new();
    private readonly Dictionary<Key, Work> pending = new();
    private readonly LinkedList<Key> recent = new();
    private sealed record Fingerprint(LocalPreviewRevision Revision, string Digest, IDisposable Budget);
    private readonly Dictionary<string, Fingerprint> fingerprints = new(StringComparer.Ordinal);
    private readonly LinkedList<string> fingerprintOrder = new();
    private long fingerprintGeneration;
    private long bytes;
    private bool disposed;
    private long validationBytes;
    public long ValidationBytes => Interlocked.Read(ref validationBytes);
    private long quietWaits;
    public long QuietWaits => Interlocked.Read(ref quietWaits);
    public int Count { get { lock (gate) return cached.Count; } }
    public long CachedBytes { get { lock (gate) return bytes; } }
    private static string Normalize(string path) => OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
    private Task WaitForPreviewQuietAsync(ContentItem item, long? visibleAt, CancellationToken token)
    {
        if (!FileFormats.IsPdf(item.Name) || visibleAt is not { } since) return Task.CompletedTask;
        var remaining = 120 - System.Diagnostics.Stopwatch.GetElapsedTime(since).TotalMilliseconds;
        if (remaining <= 0) return Task.CompletedTask;
        Interlocked.Increment(ref quietWaits);
        return Task.Delay(TimeSpan.FromMilliseconds(remaining), token);
    }
    private async Task<string> FingerprintAsync(string path, ContentItem item, long? visibleAt, CancellationToken token)
    {
        HashGate work;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!hashGates.TryGetValue(path, out work!)) hashGates.Add(path, work = new());
            work.Users++;
        }
        try
        {
            // Requests for another thumbnail size share the completed proof.
            // Cancelling a waiter never cancels another caller's source read.
            using var permit = await work.Gate.EnterAsync(token).ConfigureAwait(false);
            return await FingerprintCoreAsync(path, item, visibleAt, token).ConfigureAwait(false);
        }
        finally { lock (gate) if (--work.Users == 0) hashGates.Remove(path); }
    }
    private async Task<string> FingerprintCoreAsync(string path, ContentItem item, long? visibleAt, CancellationToken token)
    {
        BackgroundFileRead.RequireResident(path);
        var revision = LocalPreviewRevision.Capture(path);
        long generation;
        lock (gate)
        {
            generation = fingerprintGeneration;
            if (revision is { } current && fingerprints.TryGetValue(path, out var known) && known.Revision == current)
            {
                fingerprintOrder.Remove(path); fingerprintOrder.AddLast(path);
                return known.Digest;
            }
        }
        // Only cold source reads wait for a quiet viewport. Known unchanged
        // sources can reach memory/disk cache immediately when scrolling back.
        await WaitForPreviewQuietAsync(item, visibleAt, token).ConfigureAwait(false);
        // Full-file hashing is bulk IO, not a metadata query. One large source
        // cannot consume the slots needed by small previews or file properties.
        var length = new FileInfo(path).Length;
        var large = length >= PreviewWorkPolicy.LargeSourceBytes;
        var lane = large ? ContentWorkLane.LargePreviewValidation : ContentWorkLane.PreviewValidation;
        // Another request may have finished the proof while this one waited.
        revision = LocalPreviewRevision.Capture(path);
        lock (gate)
            if (revision is { } current && fingerprints.TryGetValue(path, out var known) && known.Revision == current) return known.Digest;
        using var budget = ResourceBudget.Shared.Reserve("preview-validation", 128L << 10);
        await using var input = BackgroundFileRead.Active ? BackgroundFileRead.Open(path)
            : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        var end = false;
        while (!end)
        {
            using (await ContentWorkScheduler.Shared.EnterAsync(lane, token, ContentWorkPriority.Visible).ConfigureAwait(false))
            {
                var slice = 0;
                while (!end && (!large || slice < PreviewWorkPolicy.ValidationSliceBytes))
                {
                    token.ThrowIfCancellationRequested();
                    // Identify already runs on a worker. The Mac stream applies
                    // the native no-download policy around each synchronous read.
                    var read = BackgroundFileRead.Active ? input.Read(buffer) : await input.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (read == 0) { end = true; break; }
                    hash.AppendData(buffer, 0, read); slice += read; Interlocked.Add(ref validationBytes, read);
                }
            }
            // Rejoin the shared queue between large-file slices instead of
            // monopolizing it until a many-gigabyte hash finishes.
            if (!end) await Task.Yield();
        }
        var digest = Convert.ToHexString(hash.GetHashAndReset());
        var after = LocalPreviewRevision.Capture(path);
        if (revision is not null && revision != after) throw new ContentSourceChangedException();
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (!disposed && !ResourceBudget.Shared.UnderPressure && generation == fingerprintGeneration && revision is { } stable && stable == after)
            {
                IDisposable reservation;
                try { reservation = ResourceBudget.Shared.Reserve("preview-fingerprints", checked(512L + path.Length * 2L)); }
                catch (ResourceLimitException) { return digest; } // Optional proof reuse must not reject a valid preview.
                if (fingerprints.Remove(path, out var old)) { old.Budget.Dispose(); fingerprintOrder.Remove(path); }
                fingerprints.Add(path, new(stable, digest, reservation)); fingerprintOrder.AddLast(path);
                while (fingerprints.Count > 4096) RemoveFingerprint(fingerprintOrder.First!.Value);
            }
        }
        return digest;
    }
    private void RemoveFingerprint(string path)
    {
        fingerprints.Remove(path, out var proof); proof?.Budget.Dispose(); fingerprintOrder.Remove(path);
    }
    private void ClearFingerprints()
    {
        fingerprintGeneration++;
        foreach (var proof in fingerprints.Values) proof.Budget.Dispose();
        fingerprints.Clear(); fingerprintOrder.Clear();
    }
    private Task<Observation?> Identify(ContentItem item, int side, CancellationToken token, long? visibleAt = null,
        bool requireRevision = false)
    {
        return Task.Run<Observation?>(async () =>
        {
            using var background = BackgroundFileRead.Enter();
            token.ThrowIfCancellationRequested();
            if (thumbnails.IsDataLess(item.Location) || ArchiveHealth.DamagedMember(item.Location.FilePath) is not null) return null;
            var stamp = ContentDisplayIssues.Capture(item.Location);
            if (disk is not null && !stamp.Exists && !(item.IsDirectory && item.Location.IsLocal)) return null;
            string? cover = null; SourceVersion coverStamp = default; long directoryVersion = 0;
            ContentItem? selected = null;
            if (item.IsDirectory && item.Location.IsLocal)
            {
                selected = await thumbnails.FindLocalCoverAsync(item.Location, token).ConfigureAwait(false);
                if (selected is null) return null;
                cover = Normalize(selected.Location.FilePath); coverStamp = ContentDisplayIssues.Capture(selected.Location);
                directoryVersion = new DirectoryInfo(item.Location.FilePath).LastWriteTimeUtc.Ticks;
            }
            string? digest = null;
            LocalPreviewRevision? windowsRevision = null;
            MacPreviewRevision? macRevision = null;
            var generation = disk?.Generation ?? 0;
            if (disk is not null)
            {
                var path = selected?.Location.FilePath ?? item.Location.FilePath;
                BackgroundFileRead.RequireResident(path);
                if (OperatingSystem.IsWindows())
                {
                    using var slot = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.PreviewValidation,
                        token, ContentWorkPriority.Visible).ConfigureAwait(false);
                    windowsRevision = LocalPreviewRevision.Capture(path);
                }
                else
                    macRevision = LocalPreviewRevision.CapturePersistentMac(path, thumbnails.ReadAvailability);
                if (windowsRevision is null && macRevision is null)
                {
                    if (requireRevision) return null;
                    digest = await FingerprintAsync(path, item, visibleAt, token).ConfigureAwait(false);
                }
                if (stamp != ContentDisplayIssues.Capture(item.Location)
                    || selected is not null && coverStamp != ContentDisplayIssues.Capture(selected.Location))
                    throw new ContentSourceChangedException();
            }
            var key = new Key(Normalize(item.Location.FilePath), item.Location.MemberPath, item.Location.DocumentPageIndex,
                side, stamp, cover, coverStamp, directoryVersion, digest, generation, windowsRevision, macRevision);
            return new(key, selected);
        }, token);
    }
    public async Task<PageBitmapLease?> ReadAsync(ContentItem item, int side, CancellationToken token, long? visibleAt = null)
    {
        Observation? observation;
        // Probe metadata off-thread, then preserve the caller's context for the
        // existing thumbnail adapter contract (including UI-affine providers).
        try { observation = await Identify(item, side, token, visibleAt); }
        catch (Exception error) when (ContentDisplayIssues.IsReadFailure(error))
        {
            ContentDisplayIssues.Set(item.Location, ContentDisplayScope.Preview, ContentDisplayIssues.Reason(item.Location, error), ContentDisplayIssues.Capture(item.Location));
            return null;
        }
        if (observation is null) return null;
        var key = observation.Key;
        Work work;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposed, this);
            if (absentCovers.ContainsKey(key)) { absentOrder.Remove(key); absentOrder.AddLast(key); return null; }
            if (cached.TryGetValue(key, out var hit)) { recent.Remove(key); recent.AddLast(key); return Lease(hit); }
            if (!pending.TryGetValue(key, out work!) || work.Cancellation.IsCancellationRequested)
            {
                work = new() { VisibleAt = visibleAt }; pending[key] = work;
                work.Task = Decode(item, observation, work);
                var started = work;
                _ = work.Task.ContinueWith(_ => Cleanup(key, started), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            work.Users++;
            work.Interested++;
        }
        var detached = false; var cancelled = false;
        using var registration = token.Register(() =>
        {
            lock (gate)
            {
                if (detached) return;
                cancelled = true;
                if (--work.Interested == 0 && !work.Task.IsCompleted) work.Cancellation.Cancel();
            }
        });
        try
        {
            var result = await work.Task.WaitAsync(token).ConfigureAwait(false);
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                if (disposed) throw new OperationCanceledException();
                return result is null ? null : Lease(result);
            }
        }
        finally
        {
            Task? draining = null;
            lock (gate)
            {
                detached = true;
                if (!cancelled) work.Interested--;
                if (--work.Users == 0 && !work.Task.IsCompleted)
                { work.Cancellation.Cancel(); draining = work.Task; }
            }
            // The last cancelled viewport must retain its worker slot while an
            // uncooperative native provider is still returning/cleaning up.
            if (draining is not null) try { await draining.ConfigureAwait(false); } catch (Exception) { }
            Cleanup(key, work);
        }
    }
    private async Task<Entry?> Decode(ContentItem item, Observation observation, Work work)
    {
        await Task.Yield();
        var key = observation.Key;
        var token = work.Cancellation.Token;
        var versioned = key.WindowsRevision is not null || key.MacRevisionV1 is not null;
        async Task<bool> SourceStillMatches() =>
            key == (await Identify(item, key.Side, token, requireRevision: versioned).ConfigureAwait(false))?.Key;
        var stableKey = key with { Generation = 0 };
        // Earlier EPUB previews could come from a system fallback despite no
        // declared cover. Do not reuse those after adopting the icon-only rule.
        var keyBytes = FileFormats.Classify(item.Name) == FileFamily.SystemPreview
            ? JsonSerializer.SerializeToUtf8Bytes(new { SpecialThumbnailReader = 2, Key = stableKey,
                Renderer = VectorThumbnail.FindExternalRenderer(item.Name) })
            : FileFormats.IsEpub(item.Name)
                ? JsonSerializer.SerializeToUtf8Bytes(new { CoverReader = 2, Key = stableKey })
                : JsonSerializer.SerializeToUtf8Bytes(stableKey);
        var diskKey = Convert.ToHexString(SHA256.HashData(keyBytes));
        Bitmap? bitmap = null;
        var fromDisk = false;
        var confirmedAbsent = false;
        if (disk is not null)
            try { bitmap = await disk.ReadAsync(diskKey, token).ConfigureAwait(false); fromDisk = bitmap is not null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(e); }
        if (bitmap is null)
        {
            await WaitForPreviewQuietAsync(item, work.VisibleAt, token).ConfigureAwait(false);
            bitmap = await thumbnails.ReadAsync(item, token, key.Side, () => confirmedAbsent = true,
                versioned ? observation.FolderCover : null).ConfigureAwait(false);
        }
        if (bitmap is null)
        {
            if (confirmedAbsent && await SourceStillMatches().ConfigureAwait(false))
                lock (gate)
                {
                    token.ThrowIfCancellationRequested();
                    if (!disposed && countLimit > 0 && !ResourceBudget.Shared.UnderPressure && !absentCovers.ContainsKey(key))
                    {
                        IDisposable reservation;
                        try { reservation = ResourceBudget.Shared.Reserve("thumbnail-empty-status", checked(512L + key.Path.Length * 2L)); }
                        catch (ResourceLimitException) { return null; }
                        absentCovers.Add(key, reservation); absentOrder.AddLast(key);
                        while (absentCovers.Count > Math.Min(countLimit, 512)) RemoveAbsent(absentOrder.First!.Value);
                    }
                }
            return null;
        }
        ResourceBudget.Reservation? pixels = null;
        try
        {
            var pixelBytes = checked((long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4);
            pixels = ResourceBudget.Shared.Reserve("thumbnail-pixels", pixelBytes);
            if (!await SourceStillMatches().ConfigureAwait(false)) throw new ContentSourceChangedException();
            if (disk is not null && !fromDisk && !FilePlaceholderPages.IsPlaceholder(bitmap))
            {
                try { await disk.WriteAsync(diskKey, bitmap, key.Generation, token).ConfigureAwait(false); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ResourceLimitException)
                { System.Diagnostics.Trace.WriteLine(e); }
                if (versioned && !await SourceStillMatches().ConfigureAwait(false))
                    throw new ContentSourceChangedException();
            }
            lock (gate)
            {
                if (disposed || token.IsCancellationRequested) throw new OperationCanceledException(token);
                var entry = new Entry(bitmap, pixels);
                if (!ResourceBudget.Shared.UnderPressure && entry.Bytes <= byteLimit && !FilePlaceholderPages.IsPlaceholder(bitmap))
                {
                    entry.References++; cached.Add(key, entry); recent.AddLast(key); bytes += entry.Bytes;
                    while (cached.Count > countLimit || bytes > byteLimit) Remove(recent.First!.Value);
                }
                pixels = null; // Ownership passed to the entry and its leases.
                return entry;
            }
        }
        catch { bitmap.Dispose(); throw; }
        finally { pixels?.Dispose(); }
    }
    private PageBitmapLease Lease(Entry entry)
    {
        entry.References++;
        return new(entry.Bitmap, () => { lock (gate) Release(entry); });
    }
    private static void Release(Entry entry)
    { if (--entry.References == 0) { entry.Bitmap.Dispose(); entry.Reservation.Dispose(); } }
    private void Cleanup(Key key, Work work)
    {
        lock (gate)
        {
            if (work.Users != 0 || !work.Task.IsCompleted || work.Released) return;
            work.Released = true;
            if (pending.TryGetValue(key, out var active) && ReferenceEquals(active, work)) pending.Remove(key);
            if (work.Task.IsCompletedSuccessfully && work.Task.Result is { } result) Release(result);
            else _ = work.Task.Exception;
            work.Cancellation.Dispose();
        }
    }
    private void Remove(Key key)
    {
        var entry = cached[key]; cached.Remove(key); recent.Remove(key); bytes -= entry.Bytes; Release(entry);
    }
    private void RemoveAbsent(Key key)
    { if (absentCovers.Remove(key, out var reservation)) reservation.Dispose(); absentOrder.Remove(key); }
    private void ClearAbsent()
    { foreach (var reservation in absentCovers.Values) reservation.Dispose(); absentCovers.Clear(); absentOrder.Clear(); }
    public void TrimForPressure()
    {
        if (!ResourceBudget.Shared.UnderPressure) return;
        lock (gate) { foreach (var key in cached.Keys.ToArray()) Remove(key); ClearFingerprints(); ClearAbsent(); }
    }
    public void Clear()
    {
        lock (gate)
        {
            foreach (var work in pending.Values) work.Cancellation.Cancel();
            foreach (var key in cached.Keys.ToArray()) Remove(key);
            ClearFingerprints(); ClearAbsent();
        }
    }
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            foreach (var work in pending.Values) work.Cancellation.Cancel();
            foreach (var key in cached.Keys.ToArray()) Remove(key);
            ClearFingerprints(); ClearAbsent();
        }
    }
}
