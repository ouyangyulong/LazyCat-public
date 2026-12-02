using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;
using SkiaSharp;

internal static partial class Program
{
    private static void CheckVectorThumbnails(string folder, string[] samples)
    {
        ContentItem Item(string path) => new(ContentLocation.Local(path), Path.GetFileName(path), false, new FileInfo(path).Length);
        var service = new ThumbnailService(new ContentSources(new LocalContentSource()));
        Bitmap? Read(string path, int side = 400, ThumbnailService? custom = null)
        {
            var task = (custom ?? service).ReadAsync(Item(path), default, side);
            Pump(task, 20000);
            return task.GetAwaiter().GetResult();
        }
        var svg = Path.Combine(folder, "drawing.svg");
        var svgz = Path.Combine(folder, "drawing.svgz");
        const string vector = """
            <svg xmlns="http://www.w3.org/2000/svg" width="80" height="40" viewBox="0 0 80 40">
              <style>.accent { fill: #f00020 }</style>
              <rect class="accent" x="20" y="0" width="60" height="40"/>
            </svg>
            """;
        File.WriteAllText(svg, vector);
        using (var file = File.Create(svgz))
        using (var gzip = new GZipStream(file, CompressionMode.Compress))
            gzip.Write(Encoding.UTF8.GetBytes(vector));

        var ai = Path.Combine(folder, "artboard.ai"); File.WriteAllBytes(ai, MakeThumbnailPdf());
        var epsi = Path.Combine(folder, "embedded.eps");
        File.WriteAllText(epsi, "%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 80 40\n%%BeginPreview: 8 2 1 2\n% f0\n% 0f\n%%EndPreview\nshowpage\n");
        var epsWithoutThumbnail = Path.Combine(folder, "no-preview.eps");
        File.WriteAllText(epsWithoutThumbnail, "%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 80 40\nshowpage\n");
        var tiffEps = Path.Combine(folder, "binary.eps");
        using (var art = new ImageMagick.MagickImage(ImageMagick.MagickColors.Lime, 80, 44))
        {
            var tiff = art.ToByteArray(ImageMagick.MagickFormat.Tiff);
            var header = new byte[30];
            BinaryPrimitives.WriteUInt32LittleEndian(header, 0xc6d3d0c5);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), header.Length);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), tiff.Length);
            File.WriteAllBytes(tiffEps, [..header, ..tiff]);
        }

        using var pixels = new SKBitmap(160, 80);
        pixels.Erase(SKColors.Orange);
        using var png = pixels.Encode(SKEncodedImageFormat.Png, 100);
        var cdr = Path.Combine(folder, "stored.cdr");
        using (var file = File.Create(cdr))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            using (zip.CreateEntry("content/root.dat").Open()) { }
            using var saved = zip.CreateEntry("previews/page1.png").Open();
            saved.Write(png.ToArray());
        }
        var packedDib = new byte[40 + 8 * 2];
        BinaryPrimitives.WriteInt32LittleEndian(packedDib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(packedDib.AsSpan(4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(packedDib.AsSpan(8), 2);
        BinaryPrimitives.WriteInt16LittleEndian(packedDib.AsSpan(12), 1);
        BinaryPrimitives.WriteInt16LittleEndian(packedDib.AsSpan(14), 24);
        Array.Fill<byte>(packedDib, 0xff, 40, 16);
        var legacy = Path.Combine(folder, "legacy.cdr");
        var riff = new byte[24];
        "RIFF"u8.CopyTo(riff);
        BinaryPrimitives.WriteInt32LittleEndian(riff.AsSpan(4), riff.Length + packedDib.Length - 8);
        "CDRC"u8.CopyTo(riff.AsSpan(8));
        "DISP"u8.CopyTo(riff.AsSpan(12));
        BinaryPrimitives.WriteInt32LittleEndian(riff.AsSpan(16), packedDib.Length + 4);
        BinaryPrimitives.WriteInt32LittleEndian(riff.AsSpan(20), 8);
        File.WriteAllBytes(legacy, [..riff, ..packedDib]);
        var dxf = Path.Combine(folder, "stored.dxf");
        File.WriteAllText(dxf, $"  0\r\nSECTION\r\n  2\r\nTHUMBNAILIMAGE\r\n 90\r\n{packedDib.Length}\r\n310\r\n{Convert.ToHexString(packedDib)}\r\n  0\r\nENDSEC\r\n  0\r\nEOF\r\n");

        foreach (var name in new[] { ai, svg, svgz, epsi, tiffEps, cdr, legacy, dxf })
        {
            using var image = Read(name);
            Check(image is not null && FileFormats.Classify(name) == FileFamily.SystemPreview
                && !FileFormats.IsDocumentReadable(name) && !FileFormats.CanReadInternally(name),
                $"{Path.GetFileName(name)} produces a thumbnail through normal routing and stays outside the reader");
            if (name == svg || name == svgz)
            {
                using var stream = new MemoryStream();
                image!.Save(stream);
                stream.Position = 0;
                using var output = SKBitmap.Decode(stream);
                Check(image.PixelSize == new PixelSize(400, 200) && output.GetPixel(5, 30).Alpha == 0
                    && output.GetPixel(350, 100).Red > 200, "SVG is rendered at physical size with stylesheet colors and transparency");
            }
        }

        using var missing = Read(epsWithoutThumbnail);
        Check(missing is null, "EPS with no saved preview returns safely to the system/icon path");
        var forbiddenSvg = Path.Combine(folder, "external.svg");
        File.WriteAllText(forbiddenSvg, """<svg width="50" height="50" xmlns="http://www.w3.org/2000/svg"><image href="file:///not-a-thumbnail-preview.png" width="10" height="10"/></svg>""");
        using var rejected = Read(forbiddenSvg);
        Check(rejected is null, "An SVG with an external file reference is rejected before rendering");

        using (var entry = new FileEntry(Item(cdr)))
        using (var loader = new VisibleThumbnailLoader(service))
        {
            loader.SetVisible([entry]);
            WaitUntil(() => entry.HasThumbnail);
            Check(entry.Thumbnail?.PixelSize == new PixelSize(160, 80), "CDR preview is shown at its saved size in the file tile");
        }
        foreach (var sample in samples)
        {
            var fullPath = Path.GetFullPath(sample);
            var native = OperatingSystem.IsMacOS() ? new ThumbnailService(new ContentSources(), new MacSystemThumbnailProvider()) : service;
            using var preview = Read(fullPath, 1024, native);
            Console.WriteLine($"SAMPLE {Path.GetFileName(sample)} {preview?.PixelSize.ToString() ?? "icon"}");
        }
    }
}
