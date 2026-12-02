using System.Diagnostics;
using Avalonia.Media.Imaging;
using LazyCat.Core;
using LazyCat.Services;
using Avalonia.Threading;
using System.Reflection;
using System.Text;

internal static partial class Program
{
    private static void CheckMacIconPerformance(string fixture, string label)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var area = Directory.CreateDirectory(Path.Combine(fixture, "icons")).FullName;
        var file = Path.Combine(area, "中文 file.txt"); File.WriteAllText(file, "icon fixture");
        var cases = new[] { (area, false, 256), (file, false, 256), (area, true, 32), (file, true, 32) };
        double synchronous = 0; var total = Stopwatch.StartNew();
        for (var round = 0; round < 12; round++)
        for (var index = 0; index < cases.Length; index++)
        {
            var (path, symbol, width) = cases[index];
            var provider = new PlatformSystemIconProvider(width, symbol);
            var item = new ContentItem(ContentLocation.Local(path), Path.GetFileName(path), Directory.Exists(path), null);
            var watch = Stopwatch.StartNew();
            var task = provider.ReadAsync(item, default);
            synchronous += watch.Elapsed.TotalMilliseconds;
            while (!task.IsCompleted)
            {
                watch.Restart(); Dispatcher.UIThread.RunJobs(); synchronous += watch.Elapsed.TotalMilliseconds;
                if (total.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException();
                Thread.Sleep(1);
            }
            using var image = task.GetAwaiter().GetResult();
            Check(image is not null && image.PixelSize.Width == width, "Native Mac icon returns requested resolution");
            if (round == 0) image!.Save(Path.Combine(fixture, $"{label}-{index}.png"));
        }
        Console.WriteLine($"MAC ICON {label}: requests=48 synchronous-ui-ms={synchronous:F2} elapsed-ms={total.Elapsed.TotalMilliseconds:F2}");
        if (label != "baseline" && File.Exists(Path.Combine(fixture, "baseline-0.png")))
        for (var index = 0; index < cases.Length; index++)
        {
            using var before = SkiaSharp.SKBitmap.Decode(Path.Combine(fixture, $"baseline-{index}.png"));
            using var after = SkiaSharp.SKBitmap.Decode(Path.Combine(fixture, $"{label}-{index}.png"));
            double difference = 0;
            for (var y = 0; y < before.Height; y++)
            for (var x = 0; x < before.Width; x++)
            {
                var a = before.GetPixel(x, y); var b = after.GetPixel(x, y);
                difference += Math.Abs(a.Alpha - b.Alpha);
                // Compare visible premultiplied channels; RGB under almost-zero
                // alpha is unstable and does not represent a visible color error.
                difference += (Math.Abs(a.Red * a.Alpha - b.Red * b.Alpha)
                    + Math.Abs(a.Green * a.Alpha - b.Green * b.Alpha)
                    + Math.Abs(a.Blue * a.Alpha - b.Blue * b.Alpha)) / 255d;
            }
            var mean = difference / (before.Width * before.Height * 4);
            Console.WriteLine($"Mac icon pixel comparison {index}: mean-channel-difference={mean:F4}/255");
            // Quartz and the former Skia PNG resize use different edge filters.
            // Permit <1.2% mean channel error; this is visual equivalence, not
            // byte equality (small sidebar symbols have proportionally more edges).
            Check(mean < 3, "Native conversion preserves icon appearance within resampling tolerance");
        }

        var cancellationItem = new ContentItem(ContentLocation.Local(file), Path.GetFileName(file), false, null);
        var icons = new PlatformSystemIconProvider();
        using var cancelled = new CancellationTokenSource();
        // Cancel after enqueueing AppKit work, before its dispatcher callback.
        var queued = icons.ReadAsync(cancellationItem, cancelled.Token); cancelled.Cancel();
        try { Pump(queued); throw new Exception("Cancelled icon was published"); }
        catch (OperationCanceledException) { Check(true, "Queued AppKit icon cancellation is observed"); }
        var requests = Enumerable.Range(0, 24).Select(index =>
        {
            var source = new CancellationTokenSource();
            var request = icons.ReadAsync(cancellationItem, source.Token);
            if (index % 2 == 0) source.Cancel();
            return (request, source);
        }).ToArray();
        foreach (var (request, source) in requests)
        {
            try { Pump(request); request.Result?.Dispose(); }
            catch (OperationCanceledException) { Check(source.IsCancellationRequested, "Concurrent icons cancel without publishing stale pixels"); }
            finally { source.Dispose(); }
        }
    }

    private static int EmitSpotlightFixture(string mode, string pidFile)
    {
        File.WriteAllText(pidFile, Environment.ProcessId.ToString());
        using var output = Console.OpenStandardOutput();
        void Write(string value) => output.Write(Encoding.UTF8.GetBytes(value));
        if (mode == "paths")
        {
            Console.Error.Write(new string('e', 100000));
            // Deliberately split multibyte characters across writes.
            foreach (var value in Encoding.UTF8.GetBytes("/tmp/中文\nfile\0/tmp/second\0")) output.WriteByte(value);
            return 0;
        }
        if (mode == "count") { for (var i = 0; i < 20000; i++) Write($"/tmp/{i}\0"); }
        if (mode == "bytes") { for (var i = 0; i < 2000; i++) Write("/tmp/" + new string('a', 8192) + "\0"); }
        if (mode == "long") Write(new string('a', 40000));
        if (mode == "partial") { Write("/tmp/incomplete"); return 0; }
        if (mode == "error") { Console.Error.Write("fixture failure"); return 2; }
        output.Flush(); Thread.Sleep(Timeout.Infinite); return 0;
    }

    private static void CheckSpotlightBounds(string fixture)
    {
        var method = typeof(ContentSearchService).Assembly.GetType("LazyCat.Services.MacSpotlightQuery")!.GetMethod("RunAsync")!;
        Task<IReadOnlyList<string>> Start(string mode, TimeSpan timeout, CancellationToken token, out string pidFile)
        {
            pidFile = Path.Combine(fixture, mode + "-pid.txt");
            if (File.Exists(pidFile)) File.Delete(pidFile);
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet") start.ArgumentList.Add(typeof(Program).Assembly.Location);
            foreach (var arg in new[] { "--spotlight-fixture", mode, pidFile }) start.ArgumentList.Add(arg);
            return (Task<IReadOnlyList<string>>)method.Invoke(null, [start, ContentSearchService.ResultLimit, timeout, token])!;
        }
        void Reaped(string pidFile)
        {
            var pid = int.Parse(File.ReadAllText(pidFile));
            try { using var child = Process.GetProcessById(pid); Check(child.HasExited, "Spotlight child has exited after completion/cancellation"); }
            catch (ArgumentException) { Check(true, "Spotlight child was reaped"); }
        }
        var paths = Start("paths", TimeSpan.FromSeconds(5), default, out var pathPid); Pump(paths);
        Check(paths.Result.SequenceEqual(new[] { "/tmp/中文\nfile", "/tmp/second" }), "NUL records preserve Unicode and newlines; oversized stderr is drained"); Reaped(pathPid);
        foreach (var mode in new[] { "count", "bytes", "long" })
        {
            var task = Start(mode, TimeSpan.FromSeconds(10), default, out var pid); Pump(task, 15000);
            Check(mode switch { "count" => task.Result.Count == 10000, "bytes" => task.Result.Count is > 0 and < 1100, _ => task.Result.Count == 0 },
                "Spotlight stops at bounded " + mode + " without waiting for producer exit"); Reaped(pid);
        }
        foreach (var mode in new[] { "partial", "error", "timeout" })
        {
            var task = Start(mode, TimeSpan.FromMilliseconds(600), default, out var pid);
            try { Pump(task); throw new Exception("Unsuccessful query accepted"); }
            catch (IOException) { Check(true, "Spotlight rejects " + mode + " so filesystem fallback remains available"); }
            Reaped(pid);
        }
        using var cancel = new CancellationTokenSource();
        var pending = Start("cancel", TimeSpan.FromSeconds(10), cancel.Token, out var cancelPid);
        WaitUntil(() => File.Exists(cancelPid)); cancel.Cancel();
        try { Pump(pending); throw new Exception("Cancelled query accepted"); }
        catch (OperationCanceledException) { Check(true, "Caller cancellation remains cancellation"); }
        Reaped(cancelPid);
    }
}
