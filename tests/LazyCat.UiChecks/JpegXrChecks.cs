using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckJpegXr(string area)
    {
        var encoder = Environment.GetEnvironmentVariable("LAZYCAT_TEST_JXR_ENCODER");
        if (encoder is null || !Path.IsPathFullyQualified(encoder) || !File.Exists(encoder))
            throw new InvalidOperationException("Set LAZYCAT_TEST_JXR_ENCODER to the reference JxrEncApp fixture tool.");
        string Encode(string input, string name, int format, params string[] options)
        {
            var output = Path.Combine(area, name);
            var start = new ProcessStartInfo(encoder) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-i", input, "-o", output, "-q", "1", "-c", format.ToString() }.Concat(options)) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var logs = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30000)) { process.Kill(true); throw new TimeoutException("JPEG XR fixture encoding timed out"); }
            Task.WaitAll(logs, errors);
            if (process.ExitCode != 0) throw new Exception(logs.Result + errors.Result);
            return output;
        }
        // TIFF files are written directly, independently of the product decoder.
        string Tiff(string name, int bits, int channels, int sampleFormat, Action<BinaryWriter, int, int> pixel,
            int photo = 2, int width = 65, int height = 49)
        {
            var path = Path.Combine(area, name);
            const int tags = 12;
            var data = 8 + 2 + tags * 12 + 4;
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write((ushort)0x4949); writer.Write((ushort)42); writer.Write(8); writer.Write((ushort)tags);
            void Tag(ushort id, ushort type, int count, int value) { writer.Write(id); writer.Write(type); writer.Write(count); writer.Write(value); }
            Tag(256, 4, 1, width); Tag(257, 4, 1, height);
            Tag(258, 3, channels, channels == 1 ? bits : data);
            Tag(259, 3, 1, 1); Tag(262, 3, 1, channels == 1 ? 1 : photo);
            Tag(273, 4, 1, data + (channels == 1 ? 0 : channels * 2));
            Tag(277, 3, 1, channels); Tag(278, 4, 1, height); Tag(279, 4, 1, width * height * channels * bits / 8);
            Tag(284, 3, 1, 1);
            if (photo == 5) Tag(332, 3, 1, 1); // CMYK InkSet, with no extra samples.
            else Tag(338, 3, 1, channels == 4 ? 2 : 0);
            Tag(339, 3, 1, sampleFormat);
            writer.Write(0);
            if (channels != 1) for (var c = 0; c < channels; c++) writer.Write((ushort)bits);
            for (var y = 0; y < height; y++) for (var x = 0; x < (bits == 1 ? (width + 7) / 8 : width); x++) pixel(writer, x, y);
            return path;
        }
        var rgbInput = Tiff("rgb16.tif", 16, 3, 1, (writer, x, y) =>
        {
            writer.Write((ushort)(x < 32 ? 65535 : 0)); writer.Write((ushort)(y < 24 ? 65535 : 0)); writer.Write((ushort)32768);
        });
        var rgb = Encode(rgbInput, "01-rgb.jxr", 10);
        var alphaInput = Tiff("rgba8.tif", 8, 4, 1, (writer, x, _) =>
        { writer.Write((byte)240); writer.Write((byte)80); writer.Write((byte)40); writer.Write((byte)(x < 32 ? 128 : 0)); });
        var alpha = Encode(alphaInput, "02-alpha.jxr", 22, "-a", "2");
        var grayInput = Tiff("gray32.tif", 32, 1, 3, (writer, x, _) => writer.Write(x < 32 ? 0.5f : 1f));
        var gray = Encode(grayInput, "03-float.jxr", 8);
        var cmykInput = Tiff("cmyk8.tif", 8, 4, 1, (writer, x, _) =>
        { writer.Write((byte)0); writer.Write((byte)0); writer.Write((byte)0); writer.Write((byte)(x < 32 ? 0 : 255)); }, 5);
        var cmyk = Encode(cmykInput, "04-cmyk.jxr", 17);
        var cmyk16Input = Tiff("cmyk16.tif", 16, 4, 1, (writer, x, _) =>
        { writer.Write((ushort)0); writer.Write((ushort)0); writer.Write((ushort)0); writer.Write((ushort)(x < 32 ? 0 : 65535)); }, 5);
        var cmyk16 = Encode(cmyk16Input, "05-cmyk16.jxr", 18);
        var gray16Input = Tiff("gray16.tif", 16, 1, 1, (writer, _, y) => writer.Write((ushort)(y < 24 ? 32768 : 65535)));
        var gray16 = Encode(gray16Input, "06-gray16.jxr", 3);
        var alpha16Input = Tiff("rgba16.tif", 16, 4, 1, (writer, x, _) =>
        { writer.Write((ushort)65535); writer.Write((ushort)0); writer.Write((ushort)32768); writer.Write((ushort)(x < 32 ? 32768 : 0)); });
        var alpha16 = Encode(alpha16Input, "07-alpha16.jxr", 23, "-a", "3");
        var sources = new ContentSources(new LocalContentSource(), new ZipContentSource());
        var decoder = new ImagePageDecoder(sources);
        if (OperatingSystem.IsMacOS())
        {
            using var input = File.OpenRead(rgb);
            using var image = MacJpegXrDecoder.Decode(input, false, default, default, out var dimensions);
            Check(dimensions == new ReadingImageSize(65, 49), "The Mac native adapter reads source dimensions directly");
        }
        Bitmap Read(ContentLocation location, PageDecodeSize size = default)
        {
            var request = decoder.DecodeAsync(location, default, size); Pump(request);
            Check(!FilePlaceholderPages.IsPlaceholder(request.Result), "JPEG XR renders actual pixels: " + location.DisplayPath);
            return request.Result;
        }
        byte[] Pixels(Bitmap image)
        {
            var bytes = new byte[image.PixelSize.Width * image.PixelSize.Height * 4];
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try { image.CopyPixels(new PixelRect(image.PixelSize), handle.AddrOfPinnedObject(), bytes.Length, image.PixelSize.Width * 4); }
            finally { handle.Free(); }
            return bytes;
        }
        using (var image = Read(ContentLocation.Local(rgb)))
        {
            Check(image.PixelSize == new PixelSize(65, 49) && DecodedPageInfo.Size(image) == new ReadingImageSize(65, 49),
                "16-bit RGB keeps original pixel dimensions and zoom metadata");
            var colors = Pixels(image);
            Check(colors[0] == 128 && colors[1] == 255 && colors[2] == 255 && colors[3] == 255,
                "16-bit RGB converts to the correct opaque BGRA display colors");
            Check(Enumerable.Range(0, 65 * 49).All(i => colors[i * 4] == 128 && colors[i * 4 + 1] == (i / 65 < 24 ? 255 : 0)
                && colors[i * 4 + 2] == (i % 65 < 32 ? 255 : 0) && colors[i * 4 + 3] == 255),
                "All RGB pixels survive consecutive native bands, including the final partial band");
        }
        foreach (var alias in new[] { ".wdp", ".hdp", ".JXR" })
        {
            var path = Path.Combine(area, "alias" + alias); File.Copy(rgb, path, true);
            using var image = Read(ContentLocation.Local(path));
            Check(image.PixelSize == new PixelSize(65, 49), alias + " uses the JPEG XR decode path");
        }
        using (var image = Read(ContentLocation.Local(alpha)))
        {
            var colors = Pixels(image);
            // CopyPixels preserves the bitmap's premultiplied display format.
            Check(colors[3] == 128 && Math.Abs(colors[2] - 120) <= 1 && Math.Abs(colors[1] - 40) <= 1,
                "Planar alpha survives decode with correct premultiplied RGB");
            Check(colors[64 * 4 + 3] == 0, "Fully transparent pixels do not become opaque");
            Check(Enumerable.Range(0, 65 * 49).All(i => colors[i * 4 + 3] == (i % 65 < 32 ? 128 : 0)),
                "Planar alpha survives every native band");
        }
        using (var image = Read(ContentLocation.Local(gray)))
        {
            var colors = Pixels(image);
            Check(Enumerable.Range(0, 65 * 49).All(i => Math.Abs(colors[i * 4] - (i % 65 < 32 ? 188 : 255)) <= 1
                && colors[i * 4] == colors[i * 4 + 1] && colors[i * 4 + 1] == colors[i * 4 + 2] && colors[i * 4 + 3] == 255),
                "Floating-point linear gray uses the reference SDR transfer rather than truncating to black");
        }
        foreach (var path in new[] { cmyk, cmyk16 })
        {
            using var image = Read(ContentLocation.Local(path));
            var colors = Pixels(image);
            Check(colors[0] > 245 && colors[1] > 245 && colors[2] > 245 && colors[3] == 255
                && colors[64 * 4] < 40 && colors[64 * 4 + 1] < 40 && colors[64 * 4 + 2] < 40,
                "CMYK white and profile-dependent ink black convert through the platform color manager to opaque sRGB");
            Check(Enumerable.Range(0, 65 * 49).All(i => colors[i * 4 + 3] == 255 &&
                (i % 65 < 32 ? colors[i * 4] > 245 : colors[i * 4] < 40)), "CMYK conversion preserves all native bands");
        }
        using (var image = Read(ContentLocation.Local(gray16)))
        {
            var colors = Pixels(image);
            Check(Enumerable.Range(0, 65 * 49).All(i => colors[i * 4] == (i / 65 < 24 ? 128 : 255)),
                "16-bit gray converts all native bands to 8-bit display precision");
        }
        using (var image = Read(ContentLocation.Local(alpha16)))
        {
            var colors = Pixels(image);
            Check(colors[3] == 128 && colors[2] == 128 && Math.Abs(colors[0] - 64) <= 1 && colors[64 * 4 + 3] == 0,
                "16-bit interleaved alpha retains transparent and partially transparent pixels");
            Check(Enumerable.Range(0, 65 * 49).All(i => colors[i * 4 + 3] == (i % 65 < 32 ? 128 : 0)),
                "Interleaved alpha survives every native band");
        }
        var original = File.ReadAllBytes(rgb); var hash = SHA256.HashData(original);
        {
            var bytes = JxrLinearRgbProfile();
            var tagged = Path.Combine(area, "linear-profile.jxr");
            File.WriteAllBytes(tagged, JxrContainerTag(original.Concat(bytes).ToArray(), 0x8773, 7, (uint)bytes.Length, (uint)original.Length));
            using var image = Read(ContentLocation.Local(tagged));
            Check(Math.Abs(Pixels(image)[0] - 188) <= 1, "An embedded linear RGB profile converts into sRGB display colors");
        }
        for (var direction = 0; direction < 8; direction++)
        {
            var oriented = Path.Combine(area, "direction-" + direction + ".jxr");
            File.WriteAllBytes(oriented, JxrContainerTag(original, 0xbc02, 3, 1, (uint)direction));
            using var image = Read(ContentLocation.Local(oriented));
            Check(image.PixelSize == (direction >= 4 ? new PixelSize(49, 65) : new PixelSize(65, 49)),
                "Container orientation " + direction + " preserves the correctly oriented extent");
            var corner = Pixels(image);
            var expected = direction switch { 0 => (255, 255), 1 => (255, 0), 2 => (0, 255), 3 => (0, 0),
                4 => (255, 0), 5 => (0, 0), 6 => (255, 255), _ => (0, 255) };
            Check(corner[2] == expected.Item1 && corner[1] == expected.Item2 && corner[0] == 128,
                "Container orientation " + direction + " places the correct source corner at the top left");
            using var fitted = Read(ContentLocation.Local(oriented), new(20, 20));
            Check(Math.Max(fitted.PixelSize.Width, fitted.PixelSize.Height) == 20 && DecodedPageInfo.Size(fitted) ==
                (direction >= 4 ? new ReadingImageSize(49, 65) : new ReadingImageSize(65, 49)),
                "Fitted orientation " + direction + " retains original dimensions");
        }
        var archive = Path.Combine(area, "book.cbz");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        { zip.CreateEntryFromFile(rgb, "01.jxr"); zip.CreateEntryFromFile(alpha, "02.wdp"); }
        using (var image = Read(new(archive, "01.jxr"), new(32, 32)))
            Check(image.PixelSize == new PixelSize(32, 24), "Archive JPEG XR uses fitted decode with no extracted temporary file");
        if (OperatingSystem.IsMacOS())
        {
            var properties = new FilePropertyReader();
            foreach (var location in new[] { ContentLocation.Local(rgb), new ContentLocation(archive, "01.jxr"), ContentLocation.Local(Path.Combine(area, "direction-4.jxr")) })
            {
                var task = properties.ReadAsync(new(location, Path.GetFileName(location.MemberPath ?? location.FilePath), false, null), default); Pump(task);
                Check(task.Result.Notice is null && task.Result.Values[PropertyField.PixelDimensions] ==
                    (location.FilePath.EndsWith("direction-4.jxr") ? "49 × 65 像素" : "65 × 49 像素")
                    && task.Result.Values[PropertyField.Resolution] == "96 × 96 DPI",
                    "JPEG XR property headers expose oriented size and DPI without full pixel decoding: " + location.DisplayPath);
            }
        }
        var thumbnails = new ThumbnailService(sources);
        foreach (var side in new[] { 1, 3, 6, 12, 24, 48 })
        {
            using var image = Read(ContentLocation.Local(rgb), new(side, side));
            Check(Math.Max(image.PixelSize.Width, image.PixelSize.Height) == side && Pixels(image)[3] == 255,
                "Fitted JPEG XR supports every native downsample factor before final scaling: " + side);
        }
        foreach (var location in new[] { ContentLocation.Local(rgb), ContentLocation.Local(archive), new ContentLocation(archive, "02.wdp") })
        {
            var task = thumbnails.ReadAsync(new(location, Path.GetFileName(location.MemberPath ?? location.FilePath), false, null), default, 12); Pump(task);
            using var image = task.Result;
            Check(image is not null && Math.Max(image.PixelSize.Width, image.PixelSize.Height) == 12,
                "Local/archive thumbnail or archive cover uses bounded JPEG XR decode");
        }
        var coverFolder = Directory.CreateDirectory(Path.Combine(area, "folder-cover")).FullName;
        File.Copy(rgb, Path.Combine(coverFolder, "01.jxr"));
        var folderCover = thumbnails.ReadAsync(new(ContentLocation.Local(coverFolder), "folder-cover", true, null), default, 12); Pump(folderCover);
        using (var image = folderCover.Result)
            Check(image is not null && Math.Max(image.PixelSize.Width, image.PixelSize.Height) == 12, "Directory covers share JPEG XR decoding");
        var bad = Path.Combine(area, "broken.jxr"); File.WriteAllBytes(bad, original[..Math.Min(128, original.Length)]);
        var broken = decoder.DecodeAsync(ContentLocation.Local(bad), default); Pump(broken);
        using (var image = broken.Result) Check(FilePlaceholderPages.IsPlaceholder(image), "Truncated JPEG XR uses the standard failure page");
        if (OperatingSystem.IsMacOS())
        {
            var bigInput = Tiff("oversized.tif", 1, 1, 1, (writer, _, _) => writer.Write((byte)0), width: 12000, height: 9000);
            var oversized = Encode(bigInput, "oversized.jxr", 1);
            using (var input = File.OpenRead(oversized))
            {
                try { using var ignored = MacJpegXrDecoder.Decode(input, true, new(20, 20), default, out _); throw new Exception("Archive pixel limit ignored"); }
                catch (NotSupportedException) { Check(true, "Archive JPEG XR rejects more than 100 million source pixels before allocating display pixels"); }
            }
        }
        if (OperatingSystem.IsMacOS())
        {
            for (var i = 0; i < 20; i++)
            {
                using var cancel = new CancellationTokenSource();
                using var input = new JxrInterruptingStream(original, cancel, null);
                try { using var ignored = MacJpegXrDecoder.Decode(input, false, default, cancel.Token, out _); throw new Exception("Cancelled decode published pixels"); }
                catch (OperationCanceledException) { }
            }
            Check(true, "Repeated cancellation from inside native stream callbacks unwinds safely");
            using var failing = new JxrInterruptingStream(original, null, new UnauthorizedAccessException("fixture access failure"));
            try { using var ignored = MacJpegXrDecoder.Decode(failing, false, default, default, out _); throw new Exception("Stream failure ignored"); }
            catch (UnauthorizedAccessException) { Check(true, "Original stream access errors cross back only after native callbacks return"); }
        }
        Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(rgb))), "Reading, thumbnails, orientation tests and failures never modify the original");
        using (var released = new FileStream(rgb, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(true, "All JPEG XR source handles are released after each operation");
        CheckJpegXrWindow(area, rgb);
    }

    // Independent ICC v2 matrix profile: sRGB D50 primaries, linear transfer curves.
    private static byte[] JxrLinearRgbProfile()
    {
        var bytes = new byte[312];
        void Number(int offset, int value) => System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(offset), value);
        void Text(int offset, string value) => System.Text.Encoding.ASCII.GetBytes(value).CopyTo(bytes, offset);
        void Fixed(int offset, double value) => Number(offset, (int)Math.Round(value * 65536));
        Number(0, bytes.Length); Number(8, 0x02100000); Text(12, "mntr"); Text(16, "RGB "); Text(20, "XYZ "); Text(36, "acsp");
        Fixed(68, 0.9642); Fixed(72, 1); Fixed(76, 0.8249); Number(128, 7);
        var names = new[] { "rXYZ", "gXYZ", "bXYZ", "wtpt", "rTRC", "gTRC", "bTRC" };
        var xyz = new[] { (0.4361, 0.2225, 0.0139), (0.3851, 0.7169, 0.0971), (0.1431, 0.0606, 0.7142), (0.9642, 1.0, 0.8249) };
        for (var i = 0; i < 7; i++)
        {
            var data = i < 4 ? 216 + i * 20 : 296;
            Text(132 + i * 12, names[i]); Number(136 + i * 12, data); Number(140 + i * 12, i < 4 ? 20 : 14);
            if (i >= 4) continue;
            Text(data, "XYZ "); Fixed(data + 8, xyz[i].Item1); Fixed(data + 12, xyz[i].Item2); Fixed(data + 16, xyz[i].Item3);
        }
        Text(296, "curv"); Number(304, 1); bytes[308] = 1; // u8Fixed8 gamma = 1.0
        return bytes;
    }

    private static byte[] JxrContainerTag(byte[] original, ushort id, ushort type, uint count, uint value)
    {
        var offset = BitConverter.ToInt32(original, 4); var tags = BitConverter.ToUInt16(original, offset);
        using var result = new MemoryStream(); result.Write(original);
        var start = checked((uint)result.Position);
        using var writer = new BinaryWriter(result);
        writer.Write((ushort)(tags + 1)); writer.Write(original, offset + 2, tags * 12);
        writer.Write(id); writer.Write(type); writer.Write(count); writer.Write(value); writer.Write(0);
        result.Position = 4; writer.Write(start);
        return result.ToArray();
    }
    private sealed class JxrInterruptingStream(byte[] bytes, CancellationTokenSource? cancel, Exception? error) : MemoryStream(bytes)
    {
        public override int Read(Span<byte> buffer)
        {
            if (error is not null && Position > 64) throw error;
            if (buffer.Length >= 1024) cancel?.Cancel();
            return base.Read(buffer);
        }
    }
    private static void CheckJpegXrWindow(string area, string path)
    {
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(area, "sort.json")), thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumbs.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(area, "theme.json")), playbackSettings: new PlaybackSettingsStore(Path.Combine(area, "playback.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(area, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [path])!);
            WaitUntil(() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible);
            var source = window.FindControl<Image>("PageImage")!.Source as Bitmap;
            Check(source is not null && !FilePlaceholderPages.IsPlaceholder(source)
                && DecodedPageInfo.Size(source) == new ReadingImageSize(65, 49), "The actual reader displays JPEG XR pixels with original zoom dimensions");
        }
        finally { window.Close(); }
    }
}
