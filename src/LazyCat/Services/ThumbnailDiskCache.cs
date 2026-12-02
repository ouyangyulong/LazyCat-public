using Avalonia.Media.Imaging;
using LazyCat.Core;

namespace LazyCat.Services;

// Only derived PNG previews live here. Bookmarks, typography and source files
// have no path into this store. The app's single-instance coordinator owns the
// production directory; checks use an isolated directory.
public sealed class ThumbnailDiskCache
{
    private string root;
    public string DirectoryPath => root;
    public static string DefaultDirectory => ProjectStorage.PortableCacheDirectory is { } cache
        ? Path.Combine(cache, "previews")
        : Path.Combine(ProjectStorage.DirectoryPath ?? ProjectStorage.LocalDirectory, "Cache", "Previews-v1");
    private readonly SemaphoreSlim gate = new(1, 1);
    private sealed class DiskEntry(long bytes, DateTime used) : IDisposable
    {
        private readonly ResourceBudget.Reservation reservation = ResourceBudget.Shared.Reserve("preview-disk-index", 512);
        public long Bytes { get; } = bytes;
        public DateTime Used { get; set; } = used;
        public DateTime PersistedUse { get; set; } = used;
        public void Dispose() { reservation.Dispose(); GC.SuppressFinalize(this); }
        ~DiskEntry() { reservation?.Dispose(); }
    }
    private readonly Dictionary<string, DiskEntry> entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> activeWrites = new(FileOrdering.PathComparer);
    private bool initialized;
    private long limit;
    private long bytes;
    private long generation;
    public long Generation => Interlocked.Read(ref generation);
    public long Hits { get; private set; }
    public long Misses { get; private set; }
    public long Writes { get; private set; }
    public long StoredBytes => Interlocked.Read(ref bytes);
    public Task PendingCleanup { get; private set; } = Task.CompletedTask;
    public ThumbnailDiskCache(string root, long capacity)
    { this.root = FileTransfer.Physical(root); limit = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity)); }
    public static ThumbnailDiskCache ForCurrentUser(int capacityMiB, string? directory = null) => new(directory ?? DefaultDirectory, (long)capacityMiB << 20);
    private static bool Valid(string key) => key.Length == 64 && key.All(char.IsAsciiHexDigit);
    private string FileName(string key) => Path.Combine(root, key + ".png");
    private void Initialize(CancellationToken token = default)
    {
        if (initialized) return;
        Directory.CreateDirectory(root);
        foreach (var temporary in Directory.EnumerateFiles(root, "*.tmp"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(temporary), "N", out _) && !activeWrites.Contains(temporary)) File.Delete(temporary);
        foreach (var path in Directory.EnumerateFiles(root, "*.png"))
        {
            token.ThrowIfCancellationRequested();
            var key = Path.GetFileNameWithoutExtension(path);
            if (!Valid(key) || entries.ContainsKey(key)) continue;
            var info = new FileInfo(path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            Add(key, info.Length, info.LastWriteTimeUtc);
        }
        initialized = true;
        Trim(0);
    }
    private void Add(string key, long size, DateTime used)
    {
        var entry = new DiskEntry(size, used);
        entries.Add(key, entry); bytes += size;
    }
    private void Remove(string key)
    {
        File.Delete(FileName(key));
        if (entries.Remove(key, out var entry)) { bytes -= entry.Bytes; entry.Dispose(); }
    }
    private void Trim(long incoming)
    {
        if (bytes <= limit - incoming) return;
        foreach (var key in entries.OrderBy(p => p.Value.Used).Select(p => p.Key).ToArray())
        {
            if (bytes <= limit - incoming) break;
            Remove(key);
        }
    }
    public Task<Bitmap?> ReadAsync(string key, CancellationToken token) => Task.Run(async () =>
    {
        if (!Valid(key)) throw new ArgumentException("Invalid preview key.", nameof(key));
        string path; DiskEntry entry; long expectedGeneration;
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Initialize(token); token.ThrowIfCancellationRequested();
            if (!entries.TryGetValue(key, out entry!)) { Misses++; return null; }
            path = FileName(key); expectedGeneration = generation;
        }
        finally { gate.Release(); }
        Bitmap? result = null;
        bool SameEntry() => generation == expectedGeneration && entries.TryGetValue(key, out var current) && ReferenceEquals(current, entry);
        try
        {
            // The index lock is not an IO/decode permit. Cached images have a
            // small bounded lane independent of original-image/archive decoding.
            using (await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.CachedPreviewPixels, token, ContentWorkPriority.Visible).ConfigureAwait(false))
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length > 16L << 20) throw new InvalidDataException("Invalid preview length.");
                var header = new byte[24]; stream.ReadExactly(header); stream.Position = 0;
                if (!header.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                    || System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(16, 4)) is 0 or > 1024
                    || System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(20, 4)) is 0 or > 1024)
                    throw new InvalidDataException("Invalid preview dimensions.");
                var width = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(16, 4));
                var height = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(20, 4));
                using var pixels = ResourceBudget.Shared.Reserve("preview-disk-decode", checked((long)width * height * 4));
                result = new Bitmap(stream);
            }
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                if (!SameEntry()) { result.Dispose(); return null; }
                var now = DateTime.UtcNow;
                entry.Used = now;
                // Keep exact recency in memory. On Windows, coalesce repeat
                // touches to the same PNG so revisiting it need not write metadata.
                if (!OperatingSystem.IsWindows() || now - entry.PersistedUse >= TimeSpan.FromMinutes(5))
                {
                    try { File.SetLastWriteTimeUtc(path, now); entry.PersistedUse = now; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    { System.Diagnostics.Trace.WriteLine(error); }
                }
                Hits++; return result;
            }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) { result?.Dispose(); throw; }
        catch (ResourceLimitException) { result?.Dispose(); throw; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or InvalidOperationException or NotSupportedException)
        {
            result?.Dispose();
            await gate.WaitAsync().ConfigureAwait(false);
            try { if (SameEntry()) Remove(key); Misses++; }
            finally { gate.Release(); }
            return null;
        }
    }, token);
    public Task WriteAsync(string key, Bitmap bitmap, long expectedGeneration, CancellationToken token) => Task.Run(async () =>
    {
        if (!Valid(key)) throw new ArgumentException("Invalid preview key.", nameof(key));
        using var encoding = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.PreviewEncoding, token, ContentWorkPriority.Visible).ConfigureAwait(false);
        // PNG encoding owns bounded scratch space while the caller retains the
        // bitmap lease. It must not monopolize the shared cache index lock.
        using var scratch = ResourceBudget.Shared.Reserve("preview-disk-encode", checked((long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4 + 1024));
        await gate.WaitAsync(token).ConfigureAwait(false);
        string temporary;
        try
        {
            Initialize(token); token.ThrowIfCancellationRequested();
            if (generation != expectedGeneration || entries.ContainsKey(key)) return;
            temporary = Path.Combine(root, Guid.NewGuid().ToString("N") + ".tmp");
            activeWrites.Add(temporary);
        }
        finally { gate.Release(); }
        DiskEntry? stagedEntry = null;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete)) bitmap.Save(output);
            token.ThrowIfCancellationRequested();
            var size = new FileInfo(temporary).Length;
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (generation != expectedGeneration || entries.ContainsKey(key) || size > limit) return;
                stagedEntry = new DiskEntry(size, DateTime.UtcNow);
                Trim(size);
                File.Move(temporary, FileName(key), true);
                entries.Add(key, stagedEntry); stagedEntry = null; bytes += size; Writes++;
            }
            finally { gate.Release(); }
        }
        finally
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                stagedEntry?.Dispose();
                try { File.Delete(temporary); }
                finally { activeWrites.Remove(temporary); }
            }
            finally { gate.Release(); }
        }
    }, token);
    public Task SetCapacityAsync(long capacity, CancellationToken token = default) => Task.Run(async () =>
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { Initialize(token); limit = capacity; Trim(0); }
        finally { gate.Release(); }
    }, token);
    // Confirm persists the actual destination before activating it or deleting
    // old derived data. No old previews are copied into the destination.
    public Task ChangeDirectoryAsync(string directory, long capacity, Action<string>? confirm = null, CancellationToken token = default) => Task.Run(async () =>
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        var target = FileTransfer.Physical(directory);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            var source = FileTransfer.Physical(root);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(source, target, comparison))
            { confirm?.Invoke(target); limit = capacity; Initialize(token); Trim(0); return; }
            if (target.StartsWith(source + Path.DirectorySeparatorChar, comparison) || source.StartsWith(target + Path.DirectorySeparatorChar, comparison))
                throw new IOException("新旧缓存目录不能互相包含。");
            Directory.CreateDirectory(target);
            // An empty folder alone does not prove that new previews can be
            // written. Probe before saving the preference or touching old data.
            using (var probe = new FileStream(Path.Combine(target, Guid.NewGuid().ToString("N") + ".tmp"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) probe.WriteByte(0);
            foreach (var file in OwnedFiles(target)) { token.ThrowIfCancellationRequested(); if (!activeWrites.Contains(file)) File.Delete(file); }
            token.ThrowIfCancellationRequested();
            confirm?.Invoke(target);
            // Cancellation after persistence must not leave settings and the
            // active directory disagreeing. The remaining commit is in-memory.
            foreach (var entry in entries.Values) entry.Dispose();
            entries.Clear(); bytes = 0;
            root = target; limit = capacity; initialized = true; Interlocked.Increment(ref generation);
            var previousCleanup = PendingCleanup;
            PendingCleanup = Task.Run(async () => { await previousCleanup.ConfigureAwait(false); await CleanupOldDirectoryAsync(source).ConfigureAwait(false); });
        }
        finally { gate.Release(); }
    }, token);
    private static IEnumerable<string> OwnedFiles(string directory) => Directory.EnumerateFiles(directory).Where(path =>
        Path.GetExtension(path) == ".png" && Valid(Path.GetFileNameWithoutExtension(path))
        || Path.GetExtension(path) == ".tmp" && Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _));
    private async Task CleanupOldDirectoryAsync(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            foreach (var path in OwnedFiles(directory))
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    // A quick switch back must never let old cleanup delete a
                    // newly active cache. Physical paths also catch link aliases.
                    if (FileOrdering.PathComparer.Equals(root, directory)) return;
                    if (activeWrites.Contains(path)) continue;
                    try { File.Delete(path); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(error); }
                }
                finally { gate.Release(); }
                await Task.Yield();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(error); }
    }
    public Task ClearAsync(CancellationToken token = default) => Task.Run(async () =>
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Interlocked.Increment(ref generation);
            // Clearing must also work when pressure prevented a full index load.
            Directory.CreateDirectory(root);
            if (Directory.Exists(root))
            {
                foreach (var path in Directory.EnumerateFiles(root, "*.png"))
                {
                    token.ThrowIfCancellationRequested();
                    var key = Path.GetFileNameWithoutExtension(path);
                    if (Valid(key)) Remove(key);
                }
                foreach (var path in Directory.EnumerateFiles(root, "*.tmp"))
                    if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _) && !activeWrites.Contains(path)) File.Delete(path);
            }
            foreach (var entry in entries.Values) entry.Dispose();
            entries.Clear(); bytes = 0; initialized = true;
        }
        finally { gate.Release(); }
    }, token);
}
