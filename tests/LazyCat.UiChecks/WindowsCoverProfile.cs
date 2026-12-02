using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void ProfileWindowsCovers(string source, string output, int loads, string pass)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (!PreviewCacheSettings.LoadChoices.Contains(loads)) throw new ArgumentOutOfRangeException(nameof(loads));
        var local = new LocalContentSource();
        var list = local.ListAsync(ContentLocation.Local(Path.GetFullPath(source)), default);
        Pump(list);
        var archives = list.Result.Where(item => !item.IsDirectory && FileFormats.IsZip(item.Name))
            .OrderBy(item => item.Name, StringComparer.Ordinal).Take(10).ToArray();
        var folders = list.Result.Where(item => item.IsDirectory && item.Location.IsLocal && !item.IsPackage)
            .OrderBy(item => item.Name, StringComparer.Ordinal).Take(2).ToArray();
        var items = folders.Concat(archives).ToArray();
        if (items.Length < 12) throw new InvalidOperationException("The profile needs ten ZIP files and two folders.");
        var entries = items.Select(item => new FileEntry(item)).ToArray();
        var disk = new ThumbnailDiskCache(Path.GetFullPath(output), 2048L << 20);
        ContentWorkScheduler.Shared.SetPreviewConcurrency(loads);
        using var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(local, new ZipContentSource())), disk: disk, concurrentLoads: loads);
        loader.SetPixelSide(190);
        var cache = (ThumbnailMemoryCache)typeof(VisibleThumbnailLoader).GetField("cache", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(loader)!;
        using var process = Process.GetCurrentProcess();
        try
        {
            if (pass == "rapid")
            {
                Observe("rapid-scroll", entries[4..], () =>
                {
                    loader.SetVisible(entries[..8]);
                    Pump(Task.Delay(30));
                });
            }
            else
            {
                Observe("initial", entries[..8]);
                Observe("scroll", entries[4..]);
                Observe("return", entries[..8]);
            }
        }
        finally
        {
            loader.Clear();
            foreach (var entry in entries) entry.Dispose();
        }

        void Observe(string stage, FileEntry[] viewport, Action? beforeScroll = null)
        {
            var validation = cache.ValidationBytes;
            var hits = disk.Hits;
            var writes = disk.Writes;
            var stored = disk.StoredBytes;
            var ioBefore = ReadPreviewIo(process);
            var previouslyVisible = viewport.Where(entry => entry.HasThumbnail).ToHashSet();
            var clock = Stopwatch.StartNew();
            long? first = null;
            beforeScroll?.Invoke();
            loader.SetVisible(viewport);
            WaitUntil(() =>
            {
                if (first is null && viewport.Any(entry => !previouslyVisible.Contains(entry) && entry.HasThumbnail))
                    first = clock.ElapsedMilliseconds;
                return !loader.HasPending;
            }, 120000);
            var ioAfter = ReadPreviewIo(process);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                pass, stage, loads, firstMs = first, completeMs = clock.ElapsedMilliseconds,
                covers = viewport.Count(entry => entry.HasThumbnail), peakTasks = loader.PeakConcurrentLoads,
                validationBytes = cache.ValidationBytes - validation, hits = disk.Hits - hits, writes = disk.Writes - writes,
                pngBytes = disk.StoredBytes - stored, memoryPixels = cache.CachedBytes,
                processReadBytes = ioAfter.ReadBytes - ioBefore.ReadBytes, processWriteBytes = ioAfter.WriteBytes - ioBefore.WriteBytes
            }));
        }
    }

    private static PreviewIoCounters ReadPreviewIo(Process process) =>
        GetProcessIoCounters(process.Handle, out var result) ? result : default;

    [StructLayout(LayoutKind.Sequential)]
    private struct PreviewIoCounters
    {
        public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(IntPtr process, out PreviewIoCounters counters);
}
