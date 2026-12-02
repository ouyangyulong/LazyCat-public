using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Media.Imaging;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern int getiopolicy_np(int type, int scope);
    private sealed class CountNativeProperties : ISystemFileProperties
    {
        public int Calls;
        public NativeFileProperties Read(string path, CancellationToken token)
        { Calls++; return new(new Dictionary<PropertyField, string>()); }
    }
    private static void CheckBackgroundReadBoundaries(string fixture, string placeholder)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var original = getiopolicy_np(3, 1);
        using (BackgroundFileRead.Enter())
        {
            Check(BackgroundFileRead.Active, "Background request intent is active");
            using (BackgroundFileRead.DenyHydration())
            {
                Check(getiopolicy_np(3, 1) == 1, "Darwin thread policy disables dataless materialization");
                using (BackgroundFileRead.DenyHydration()) Check(getiopolicy_np(3, 1) == 1, "Nested native policy remains restricted");
                Check(getiopolicy_np(3, 1) == 1, "Nested policy restores outer restriction");
            }
            Check(getiopolicy_np(3, 1) == original, "Native policy is restored on the same thread");
            var inherited = Task.Run(async () => { await Task.Delay(1); return BackgroundFileRead.Active; }); Pump(inherited);
            Check(inherited.Result, "Background request intent flows across asynchronous work");
            var missing = Path.Combine(fixture, "missing.png");
            Check(FileAvailability.Read(missing) == new FileAvailability(FileResidence.Unknown, false), "Missing or unreadable Mac metadata never claims local availability");
            try { ContentFileAvailability.Shared.PrepareAsync(ContentLocation.Local(missing), default).GetAwaiter().GetResult(); throw new Exception("Unknown file reached access probe"); }
            catch (IOException) { Check(true, "Unknown background source is rejected before a download/access probe"); }
        }
        Check(!BackgroundFileRead.Active, "Background request scope does not leak into foreground work");
        var local = Path.Combine(fixture, "local.png");
        using (var pixels = new SkiaSharp.SKBitmap(24, 36))
        using (var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(local, encoded.ToArray());
        Stream held;
        using (BackgroundFileRead.Enter()) held = BackgroundFileRead.Open(local);
        using (held)
        {
            var bytes = new byte[8]; var read = held.ReadAsync(bytes).AsTask(); Pump(read);
            Check(read.Result == 8 && getiopolicy_np(3, 1) == original, "A background stream remains readable after await without leaking thread policy");
        }
        var sources = new ContentSources(new LocalContentSource(), new ZipContentSource());
        var decoder = new ImagePageDecoder(sources);
        var localPage = decoder.DecodeAsync(ContentLocation.Local(local), default); Pump(localPage);
        using (localPage.Result) Check(!FilePlaceholderPages.IsPlaceholder(localPage.Result), "Explicit foreground reading still works after background scopes finish");
        var item = new ContentItem(ContentLocation.Local(local), "local.png", false, new FileInfo(local).Length);
        var thumbnail = new ThumbnailService(sources).ReadAsync(item, default); Pump(thumbnail);
        using (thumbnail.Result) Check(thumbnail.Result is not null, "Resident files still produce automatic thumbnails");
        var zip = Path.Combine(fixture, "local.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        { using var stream = archive.CreateEntry("page.png").Open(); stream.Write(File.ReadAllBytes(local)); }
        var cover = new ThumbnailService(sources).ReadAsync(new(ContentLocation.Local(zip), "local.zip", false, null), default); Pump(cover);
        using (cover.Result) Check(cover.Result is not null, "Resident ZIP cover reads retain full validation and native download restrictions");
        Check(getiopolicy_np(3, 1) == original && !BackgroundFileRead.Active, "Preview work leaves caller native policy and foreground intent intact");
        if (placeholder.Length == 0) throw new IOException("A real dataless sample is required for this check.");
        var location = ContentLocation.Local(placeholder);
        Check(MacFileSystem.IsDataLess(placeholder) && !FileAvailability.CanPreviewPath(placeholder), "Real File Provider sample reports dataless without reading content");
        using (BackgroundFileRead.DenyHydration(always: true))
        {
            try { using var stream = File.OpenRead(placeholder); _ = stream.ReadByte(); throw new Exception("Dataless read was unexpectedly allowed"); }
            catch (IOException) { Check(true, "Darwin rejects actual dataless payload access while materialization is disabled"); }
        }
        var native = new CountNativeProperties();
        var properties = new FilePropertyReader(native).ReadAsync(new(location, "cloud.png", false, null), default); Pump(properties);
        Check(native.Calls == 0, "Cloud properties never invoke a potentially downloading native content handler");
        var cloudPreview = new ThumbnailService(sources).ReadAsync(new(location, "cloud.png", false, null), default); Pump(cloudPreview);
        using (cloudPreview.Result) Check(cloudPreview.Result is null, "Real dataless file is skipped by automatic preview");
        var disk = new ThumbnailDiskCache(Path.Combine(fixture, "previews"), 4L << 20);
        using (var cache = new ThumbnailMemoryCache(new ThumbnailService(sources), disk: disk))
        {
            var cloud = cache.ReadAsync(new(location, Path.GetFileName(placeholder), false, null), 192, default);
            Pump(cloud);
            using var absent = cloud.Result;
            Check(absent is null && cache.ValidationBytes == 0, "A real dataless file is skipped before disk cache validation");
            var resident = cache.ReadAsync(item, 192, default);
            Pump(resident);
            using var preview = resident.Result;
            Check(preview is not null && disk.Writes == 1, "A resident file still caches its preview while the dataless file is skipped");
        }
        Check(!decoder.CanPrefetch(location) && !decoder.CanPrefetch(new(placeholder, "member.png")), "Cloud files and archive members cannot enter neighboring prefetch");
        var processPolicy = getiopolicy_np(3, 0);
        using (var worker = StartLifetimeProbe("--background-worker-denial", placeholder))
        {
            var reply = worker.StandardOutput.ReadToEndAsync(); Pump(reply, 15000);
            Check(worker.WaitForExit(5000) && worker.ExitCode == 0 && reply.Result.Trim() == "denied=True;policy=1",
                "A preview worker's process policy also denies payload access on another native thread");
        }
        Check(getiopolicy_np(3, 0) == processPolicy, "Preview-worker restriction never changes the foreground application's process policy");
        var ipc = Task.Run(() =>
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(typeof(OfficeDocumentPages).Assembly.Location); start.ArgumentList.Add("--pdf-worker");
            start.Environment["LAZYCAT_WORKER_PARENT_PID"] = Environment.ProcessId.ToString();
            using var worker = Process.Start(start)!;
            var errors = worker.StandardError.ReadToEndAsync();
            try
            {
                using var output = new BinaryWriter(worker.StandardInput.BaseStream);
                using var input = new BinaryReader(worker.StandardOutput.BaseStream);
                JsonDocument Exchange(string path, bool background)
                {
                    var request = JsonSerializer.SerializeToUtf8Bytes(new { Operation = "open", Path = path, BackgroundRead = background });
                    output.Write(request.Length); output.Write(request); output.Flush();
                    var length = input.ReadInt32();
                    if (length < 1 || length > 1048576) throw new IOException("Invalid worker response");
                    return JsonDocument.Parse(input.ReadBytes(length));
                }
                using var blocked = Exchange(placeholder, true);
                if (blocked.RootElement.GetProperty("Error").ValueKind == JsonValueKind.Null) throw new IOException("Background worker opened dataless content");
                using var opened = Exchange(SchedulingPdf(fixture), false);
                if (opened.RootElement.GetProperty("Error").ValueKind != JsonValueKind.Null
                    || opened.RootElement.GetProperty("Count").GetInt32() < 1) throw new IOException("Worker failed to resume explicit reading");
                worker.StandardInput.Close();
                if (!worker.WaitForExit(10000)) throw new TimeoutException();
                errors.GetAwaiter().GetResult();
            }
            finally { if (!worker.HasExited) { worker.Kill(); worker.WaitForExit(5000); } }
        });
        Pump(ipc, 30000);
        Check(true, "Actual PDF worker rejects background dataless open and then accepts an explicit resident document");
        Check(MacFileSystem.IsDataLess(placeholder), "Real sample remains dataless after native denial, properties and preview checks");
    }
}
