using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;
using SkiaSharp;

internal static partial class Program
{
    private static void CheckMacThumbnails()
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Run native thumbnail checks on macOS.");
        AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        var fixture = Path.Combine(Path.GetTempPath(), "LazyCat-ThumbnailChecks-" + Guid.NewGuid());
        Directory.CreateDirectory(fixture);
        try
        {
            using var drawing = new SKBitmap(120, 80);
            using (var canvas = new SKCanvas(drawing))
            {
                canvas.Clear(SKColors.Blue);
                using var paint = new SKPaint { Color = SKColors.Red };
                canvas.DrawRect(0, 0, 120, 40, paint);
            }
            using (var png = drawing.Encode(SKEncodedImageFormat.Png, 100))
                File.WriteAllBytes(Path.Combine(fixture, "图像 空格 (测试).png"), png.ToArray());
            using (var jpeg = drawing.Encode(SKEncodedImageFormat.Jpeg, 95))
                File.WriteAllBytes(Path.Combine(fixture, "video.mov"), MakeThumbnailMovie(jpeg.ToArray()));
            File.Copy(Path.Combine(fixture, "图像 空格 (测试).png"), Path.Combine(fixture, "image.unknown"));
            File.Copy(Path.Combine(fixture, "图像 空格 (测试).png"), Path.Combine(fixture, "image-no-extension"));
            File.WriteAllBytes(Path.Combine(fixture, "cover.pdf"), MakeThumbnailPdf());
            File.WriteAllText(Path.Combine(fixture, "broken.png"), "not an image");
            File.WriteAllText(Path.Combine(fixture, "document.docx"), "provider routing fixture");
            File.WriteAllText(Path.Combine(fixture, "document.txt"), "Quick Look text fixture");
            File.WriteAllBytes(Path.Combine(fixture, "unsupported.bookfixture"), new byte[] { 0, 1, 2, 3 });
            Directory.CreateDirectory(Path.Combine(fixture, "package.app"));

            ContentItem Item(string name) => new(ContentLocation.Local(Path.Combine(fixture, name)), name, false, null);
            Bitmap? Read(ISystemThumbnailProvider provider, string name, CancellationToken token = default)
            {
                var task = provider.ReadAsync(Item(name).Location, 192, token);
                WaitUntil(() => task.IsCompleted, 15000);
                return task.GetAwaiter().GetResult();
            }
            Bitmap? ReadService(ThumbnailService service, string name)
            {
                var task = service.ReadAsync(Item(name), CancellationToken.None);
                WaitUntil(() => task.IsCompleted, 15000);
                return task.GetAwaiter().GetResult();
            }

            var native = new MacSystemThumbnailProvider();
            foreach (var name in new[] { "图像 空格 (测试).png", "cover.pdf", "video.mov" })
            {
                using var bitmap = Read(native, name);
                Check(bitmap is not null && bitmap.PixelSize.Width <= 192 && bitmap.PixelSize.Height <= 192,
                    "Quick Look returns a bounded content thumbnail: " + name);
                bitmap!.Save(Path.Combine(fixture, name + ".preview.png"));
                if (name.EndsWith(".png", StringComparison.Ordinal))
                {
                    using var pixels = SKBitmap.Decode(Path.Combine(fixture, name + ".preview.png"));
                    var top = pixels.GetPixel(pixels.Width / 2, pixels.Height / 4);
                    var bottom = pixels.GetPixel(pixels.Width / 2, pixels.Height * 3 / 4);
                    Check(top.Red > 200 && top.Blue < 50 && bottom.Blue > 200 && bottom.Red < 50,
                        "Native CGImage pixels retain orientation and RGBA channel order");
                }
            }
            using (var missing = Read(native, "absent.png"))
                Check(missing is null, "Missing files do not produce file-type icons disguised as thumbnails");
            using (var unsupported = Read(native, "unsupported.bookfixture"))
                Check(unsupported is null, "Unsupported content returns null rather than a generic icon");

            var source = new ThumbnailProbeSource();
            var probe = new ThumbnailProbeProvider(() => new Bitmap(Path.Combine(fixture, "图像 空格 (测试).png")));
            var service = new ThumbnailService(new ContentSources(source), probe);
            using (var bitmap = ReadService(service, "image.unknown"))
                Check(bitmap is not null && source.Reads == 0 && probe.Calls == 1,
                    "System success bypasses original-file decoding even with unknown extensions");
            foreach (var name in new[] { "cover.pdf", "video.mov", "document.docx", "document.txt" })
            {
                var calls = probe.Calls;
                using var bitmap = ReadService(service, name);
                Check(bitmap?.PixelSize.Height == 80 && source.Reads == 0 && probe.Calls == calls + 1,
                    "System content bypasses format-specific cover work: " + name);
            }
            using (var cache = new ThumbnailMemoryCache(service))
            {
                var calls = probe.Calls;
                var first = cache.ReadAsync(Item("image.unknown"), 192, default); Pump(first);
                using var a = first.Result;
                var second = cache.ReadAsync(Item("image.unknown"), 192, default); Pump(second);
                using var b = second.Result;
                Check(a is not null && b is not null && ReferenceEquals(a.Bitmap, b.Bitmap) && probe.Calls == calls + 1,
                    "System thumbnails reuse the existing leased pixel cache without another provider request");
            }
            var blockedAvailability = new ThumbnailProbeAvailability();
            var blockedService = new ThumbnailService(new ContentSources(source), probe, blockedAvailability);
            var blockedCalls = probe.Calls;
            using (var bitmap = ReadService(blockedService, "image.unknown"))
                Check(bitmap is null && probe.Calls == blockedCalls && blockedAvailability.Prepares == 0 && source.Reads == 0,
                    "Cloud-only content skips both the system provider and original-file access");
            source.Path = Path.Combine(fixture, "图像 空格 (测试).png");
            probe.Factory = () => null;
            foreach (var name in new[] { "image.unknown", "image-no-extension" })
            using (var bitmap = ReadService(service, name))
                Check(bitmap is not null, "Null system result falls back to image content decoding: " + name);
            probe.Factory = () => throw new IOException("Injected system provider failure");
            using (var bitmap = ReadService(service, "image.unknown"))
                Check(bitmap is not null, "A system exception still allows Avalonia image fallback");

            var local = new ThumbnailService(new ContentSources(new LocalContentSource()), native);
            foreach (var name in new[] { "image.unknown", "image-no-extension" })
            using (var bitmap = ReadService(local, name))
                Check(bitmap is not null, "Production flow handles real image data without a recognized extension: " + name);
            using (var bitmap = ReadService(local, "broken.png"))
                Check(bitmap is null, "A corrupt image safely reaches icon fallback");
            var packageCalls = probe.Calls;
            var package = service.ReadAsync(Item("package.app") with { IsPackage = true }, CancellationToken.None);
            Pump(package);
            Check(package.Result is null && probe.Calls == packageCalls, "Application packages are excluded from content decoding");

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var before = native.ReadAsync(Item("video.mov").Location, 192, cancelled.Token);
            WaitUntil(() => before.IsCompleted);
            Check(before.IsCanceled, "Pre-cancelled requests never enter native generation");
            var inFlight = Enumerable.Range(0, 12).Select(index =>
            {
                var path = Path.Combine(fixture, $"cancel-{index}.png");
                File.Copy(source.Path!, path);
                var cancel = new CancellationTokenSource();
                var task = native.ReadAsync(ContentLocation.Local(path), 192, cancel.Token);
                return (cancel, task);
            }).ToArray();
            Pump(Task.Delay(20));
            foreach (var (cancel, _) in inFlight) cancel.Cancel();
            WaitUntil(() => inFlight.All(item => item.task.IsCompleted), 15000);
            foreach (var (cancel, task) in inFlight)
            {
                if (task.IsCompletedSuccessfully) task.Result?.Dispose();
                else Check(task.IsCanceled, "In-flight native cancellation completes without a failed task");
                cancel.Dispose();
            }
            GC.Collect(); GC.WaitForPendingFinalizers();
            using (var bitmap = Read(native, "cover.pdf"))
                Check(bitmap is not null, "Native callbacks remain valid after cancellation and collection");

            using var entry = new FileEntry(Item("unsupported.bookfixture"));
            using var loader = new VisibleThumbnailLoader(local);
            loader.SetVisible(new[] { entry });
            WaitUntil(() => entry.SystemIcon is not null, 15000);
            Check(entry.Thumbnail is null && entry.HasSystemIcon, "Both thumbnail failures reach the real system icon");
            Check(ContentDisplayIssues.Get(entry.Location, ContentDisplayScope.Preview) is null,
                "Unrecognized content does not acquire a corrupt-image warning");
            loader.Clear();
            Check(entry.SystemIcon is null && entry.Thumbnail is null, "Leaving the viewport releases the fallback image");
            WritePropertyFixtures(fixture);
            CheckManagementUi(fixture);
            CheckAccessAndDeletedDirectories(fixture);
        }
        finally
        {
            Console.WriteLine("Synthetic native fixtures and previews: " + fixture);
        }
    }

    private sealed class ThumbnailProbeSource : IContentSource
    {
        public string? Path { get; set; }
        public int Reads { get; private set; }
        public bool CanHandle(ContentLocation location) => true;
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token)
        { Reads++; return Task.FromResult<Stream>(File.OpenRead(Path ?? throw new InvalidOperationException("Unexpected original-file read"))); }
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false)
            => throw new NotSupportedException();
        public ContentLocation? GetParent(ContentLocation location) => null;
    }

    private sealed class ThumbnailProbeAvailability : IContentFileAvailability
    {
        public int Prepares;
        public bool IsDataLess(ContentLocation location) => true;
        public Task PrepareAsync(ContentLocation location, CancellationToken token)
        { Prepares++; throw new InvalidOperationException("Unexpected cloud hydration"); }
    }

    private sealed class ThumbnailProbeProvider(Func<Bitmap?> factory) : ISystemThumbnailProvider
    {
        public bool PreferAllFiles => true;
        public Func<Bitmap?> Factory { get; set; } = factory;
        public int Calls { get; private set; }
        public Task<Bitmap?> ReadAsync(ContentLocation location, int width, CancellationToken token)
        { Calls++; return Task.FromResult(Factory()); }
    }

    private static byte[] MakeThumbnailPdf()
    {
        var content = "1 0 0 rg 0 150 200 150 re f 0 0 1 rg 0 0 200 150 re f\n";
        var objects = new[] { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 300] /Resources << >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream" };
        var text = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var index = 0; index < objects.Length; index++)
        { offsets.Add(text.Length); text.Append($"{index + 1} 0 obj\n{objects[index]}\nendobj\n"); }
        var xref = text.Length;
        text.Append($"xref\n0 5\n0000000000 65535 f \n");
        foreach (var offset in offsets) text.Append($"{offset:0000000000} 00000 n \n");
        text.Append($"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    // A synthetic one-second JPEG QuickTime movie, without encoder tools or downloads.
    private static byte[] MakeThumbnailMovie(byte[] jpeg, uint duration = 1000)
    {
        byte[] U(uint value) { var bytes = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(bytes, value); return bytes; }
        byte[] S(ushort value) { var bytes = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(bytes, value); return bytes; }
        byte[] Join(params byte[][] parts) => parts.SelectMany(part => part).ToArray();
        byte[] A(string type, params byte[][] parts)
        { var payload = Join(parts); return Join(U((uint)payload.Length + 8), Encoding.ASCII.GetBytes(type), payload); }
        var matrix = Join(U(65536), U(0), U(0), U(0), U(65536), U(0), U(0), U(0), U(0x40000000));
        var ftyp = A("ftyp", Encoding.ASCII.GetBytes("qt  "), U(0), Encoding.ASCII.GetBytes("qt  "));
        var mdat = A("mdat", jpeg);
        var sample = A("jpeg", new byte[6], S(1), new byte[16], S(120), S(80), U(72 << 16), U(72 << 16), U(0), S(1), new byte[32], S(24), S(65535));
        var stbl = A("stbl", A("stsd", U(0), U(1), sample), A("stts", U(0), U(1), U(1), U(duration)),
            A("stsc", U(0), U(1), U(1), U(1), U(1)), A("stsz", U(0), U((uint)jpeg.Length), U(1)),
            A("stco", U(0), U(1), U((uint)ftyp.Length + 8)));
        var minf = A("minf", A("vmhd", U(1), new byte[8]),
            A("dinf", A("dref", U(0), U(1), A("url ", U(1)))), stbl);
        var mdia = A("mdia", A("mdhd", U(0), U(0), U(0), U(1000), U(duration), S(0), S(0)),
            A("hdlr", U(0), U(0), Encoding.ASCII.GetBytes("vide"), new byte[12], new byte[] { 0 }), minf);
        var trak = A("trak", A("tkhd", U(7), U(0), U(0), U(1), U(0), U(duration), new byte[8], S(0), S(0), S(0), S(0), matrix, U(120 << 16), U(80 << 16)), mdia);
        var moov = A("moov", A("mvhd", U(0), U(0), U(0), U(1000), U(duration), U(65536), S(256), new byte[10], matrix, new byte[24], U(2)), trak);
        return Join(ftyp, mdat, moov);
    }
}
