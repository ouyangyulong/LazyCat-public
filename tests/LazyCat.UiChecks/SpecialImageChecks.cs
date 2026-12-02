using System.IO.Compression;
using Avalonia;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckSpecialImages(string fixture)
    {
        // Independent uncompressed RGB TIFF, 120 x 80; no production encoder involved.
        var path = Path.Combine(fixture, "rgb.tiff");
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write((ushort)0x4949); writer.Write((ushort)42); writer.Write(8);
            writer.Write((ushort)11);
            void Tag(ushort id, ushort type, int count, int value)
            { writer.Write(id); writer.Write(type); writer.Write(count); writer.Write(value); }
            Tag(256, 4, 1, 120); Tag(257, 4, 1, 80); Tag(258, 3, 3, 146);
            Tag(259, 3, 1, 1); Tag(262, 3, 1, 2); Tag(273, 4, 1, 152); Tag(274, 3, 1, 1);
            Tag(277, 3, 1, 3); Tag(278, 4, 1, 80); Tag(279, 4, 1, 120 * 80 * 3); Tag(284, 3, 1, 1);
            writer.Write(0); writer.Write((ushort)8); writer.Write((ushort)8); writer.Write((ushort)8);
            for (var i = 0; i < 120 * 80; i++) { writer.Write((byte)230); writer.Write((byte)40); writer.Write((byte)90); }
        }
        var sources = new ContentSources(new LocalContentSource(), new ZipContentSource());
        var decoder = new ImagePageDecoder(sources);
        void Verify(ContentLocation location, PageDecodeSize size, PixelSize expected)
        {
            var task = decoder.DecodeAsync(location, default, size); Pump(task);
            using var bitmap = task.Result;
            Check(!FilePlaceholderPages.IsPlaceholder(bitmap) && bitmap.PixelSize == expected, "Special image full decode and requested dimensions: " + location);
            Check(DecodedPageInfo.Size(bitmap) == new ReadingImageSize(120, 80), "Special image keeps original dimensions for zoom");
            var bytes = new byte[expected.Width * expected.Height * 4];
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { bitmap.CopyPixels(new PixelRect(expected), handle.AddrOfPinnedObject(), bytes.Length, expected.Width * 4); }
            finally { handle.Free(); }
            Check(bytes[0] == 90 && bytes[1] == 40 && bytes[2] == 230 && bytes[3] == 255, "Extended decoder preserves BGRA pixel colors");
        }
        Verify(ContentLocation.Local(path), default, new(120, 80));
        Verify(ContentLocation.Local(path), new(60, 60), new(60, 40));
        var orientedPath = Path.Combine(fixture, "oriented.tiff");
        var orientedBytes = File.ReadAllBytes(path); BitConverter.GetBytes((ushort)6).CopyTo(orientedBytes, 90);
        File.WriteAllBytes(orientedPath, orientedBytes);
        var oriented = decoder.DecodeAsync(ContentLocation.Local(orientedPath), default); Pump(oriented);
        using (var bitmap = oriented.Result) Check(!FilePlaceholderPages.IsPlaceholder(bitmap)
            && bitmap.PixelSize == new PixelSize(80, 120) && DecodedPageInfo.Size(bitmap) == new ReadingImageSize(80, 120),
            "TIFF orientation is applied and original zoom dimensions follow displayed orientation");
        var archive = Path.Combine(fixture, "images.zip");
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create)) zip.CreateEntryFromFile(path, "01.tiff");
        Verify(new ContentLocation(archive, "01.tiff"), new(60, 60), new(60, 40));
        if (OperatingSystem.IsWindows())
        {
            using var input = File.OpenRead(path);
            using var native = WindowsImageDecoder.Decode(input, false, new(60, 60), default, out var nativeSize, 0);
            Check(native.PixelSize == new PixelSize(60, 40) && nativeSize == new ReadingImageSize(120, 80),
                "Windows system decoder fallback keeps original dimensions and requested size");
        }
        var thumbnails = new ThumbnailService(sources);
        foreach (var item in new[] { new ContentItem(ContentLocation.Local(path), "rgb.tiff", false, null),
            new ContentItem(ContentLocation.Local(archive), "images.zip", false, null) })
        {
            var task = thumbnails.ReadAsync(item, default, 30); Pump(task);
            using var bitmap = task.Result;
            Check(bitmap?.PixelSize == new PixelSize(30, 20), "TIFF thumbnail and archive cover share platform decoder");
        }
        foreach (var extension in new[] { ".AVIF", ".TIFF", ".tif", ".HEIC", ".heif", ".jxr", ".wdp", ".hdp", ".ico" })
            Check(FileFormats.CanReadInternally("image" + extension), "Image extension participates in reading: " + extension);
        foreach (var name in new[] { "sample.avif", "sample.tiff", "sample.heic", "sample.ico" })
        {
            var sample = Path.Combine(fixture, name);
            if (!File.Exists(sample)) continue;
            var task = decoder.DecodeAsync(ContentLocation.Local(sample), default); Pump(task);
            using var bitmap = task.Result;
            Check(!FilePlaceholderPages.IsPlaceholder(bitmap), $"Real sample decodes: {name}, {bitmap.PixelSize}");
            var sampleArchive = Path.Combine(fixture, name + ".zip");
            using (var zip = new ZipArchive(File.Create(sampleArchive), ZipArchiveMode.Create)) zip.CreateEntryFromFile(sample, name);
            var memberTask = decoder.DecodeAsync(new(sampleArchive, name), default); Pump(memberTask);
            using (var member = memberTask.Result)
                Check(!FilePlaceholderPages.IsPlaceholder(member) && member.PixelSize == bitmap.PixelSize,
                    "Real sample archive member matches local decoding: " + name);
            var coverTask = thumbnails.ReadAsync(new(ContentLocation.Local(sampleArchive), name + ".zip", false, null), default, 40); Pump(coverTask);
            using (var cover = coverTask.Result)
                Check(cover is not null && Math.Max(cover.PixelSize.Width, cover.PixelSize.Height) <= 40,
                    "Real sample archive cover: " + name);
            File.Delete(sampleArchive);
        }
        var oversized = File.ReadAllBytes(path);
        BitConverter.GetBytes(12000).CopyTo(oversized, 18); BitConverter.GetBytes(10000).CopyTo(oversized, 30);
        var limitedArchive = Path.Combine(fixture, "oversized.zip");
        using (var zip = new ZipArchive(File.Create(limitedArchive), ZipArchiveMode.Create))
        using (var output = zip.CreateEntry("large.tiff").Open()) output.Write(oversized);
        var limited = decoder.DecodeAsync(new(limitedArchive, "large.tiff"), default); Pump(limited);
        using (var bitmap = limited.Result) Check(FilePlaceholderPages.IsPlaceholder(bitmap)
            && ArchiveHealth.DamagedMember(limitedArchive) is null, "Oversized archive image is refused before pixel decode without marking archive damaged");
        File.Delete(limitedArchive);
        var brokenPath = Path.Combine(fixture, "broken.heic"); File.WriteAllText(brokenPath, "Not a HEIC image");
        var broken = decoder.DecodeAsync(ContentLocation.Local(brokenPath), default); Pump(broken);
        using (var bitmap = broken.Result) Check(FilePlaceholderPages.IsPlaceholder(bitmap)
            && ContentDisplayIssues.Get(ContentLocation.Local(brokenPath), ContentDisplayScope.Reading) == "图片无法解析。",
            "Malformed special image uses ordinary failure page and accurate reason");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var cancelTask = decoder.DecodeAsync(ContentLocation.Local(path), cancelled.Token);
        Check(cancelTask.IsCanceled, "Special image reads respect cancellation");
        File.Delete(archive);
    }
}
