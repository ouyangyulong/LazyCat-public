using System.Diagnostics;
using System.Security.Cryptography;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckLargeNativeTransfers(string fixture)
    {
        if (!OperatingSystem.IsWindows()) return;
        var source = Directory.CreateDirectory(Path.Combine(fixture, "source")).FullName;
        var destination = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "LazyCat-large-transfer-" + Guid.NewGuid().ToString("N"))).FullName;
        var path = Path.Combine(source, "large-transfer.bin");
        try
        {
            Check(!FileOrdering.PathComparer.Equals(Path.GetPathRoot(path), Path.GetPathRoot(destination)),
                "Large transfer fixture uses two real local volumes");
            using (var file = File.Create(path))
            {
                var block = new byte[1024 * 1024]; new Random(8721).NextBytes(block);
                for (var i = 0; i < 1024; i++) file.Write(block);
                file.Flush(true);
            }
            byte[] Hash(string name) { using var file = File.OpenRead(name); return SHA256.HashData(file); }
            var original = Hash(path);
            foreach (var move in new[] { false, true })
            {
                var watch = Stopwatch.StartNew(); var nativeSeen = false; double? firstTarget = null;
                var work = new FileTransfer().RunAsync([ContentLocation.Local(path)], destination, move, default);
                var target = Path.Combine(destination, Path.GetFileName(path));
                while (!work.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(90))
                {
                    if (File.Exists(target)) firstTarget ??= watch.Elapsed.TotalMilliseconds;
                    NativeDialogCheck.EnumWindows((window, _) =>
                    {
                        NativeDialogCheck.GetWindowThreadProcessId(window, out var process);
                        if (process != Environment.ProcessId || !NativeDialogCheck.IsWindowVisible(window)) return true;
                        var title = new System.Text.StringBuilder(512); NativeDialogCheck.GetWindowText(window, title, title.Capacity);
                        if (title.Length > 0) { nativeSeen = true; Console.WriteLine("NATIVE TRANSFER WINDOW: " + title); }
                        return true;
                    }, IntPtr.Zero);
                    Thread.Sleep(20);
                }
                if (!work.IsCompleted) throw new TimeoutException("Large native transfer did not finish in 90 seconds.");
                var report = work.GetAwaiter().GetResult();
                Console.WriteLine($"LARGE {(move ? "MOVE" : "COPY")}: bytes={new FileInfo(target).Length}; total={watch.Elapsed.TotalMilliseconds:F1}ms; target-first={firstTarget:F1}ms; native-window={nativeSeen}");
                Check(report.Completed.Count == 1 && report.ErrorCount == 0 && !report.Cancelled
                    && Hash(target).SequenceEqual(original) && File.Exists(path) != move,
                    "Real cross-volume large-file " + (move ? "move" : "copy") + " preserves bytes and source semantics");
                File.Delete(target);
            }
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            var target = Path.Combine(destination, "large-transfer.bin"); if (File.Exists(target)) File.Delete(target);
            if (!Directory.EnumerateFileSystemEntries(destination).Any()) Directory.Delete(destination);
        }
    }
}
