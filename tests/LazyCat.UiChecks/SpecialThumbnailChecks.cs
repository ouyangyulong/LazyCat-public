using System.Buffers.Binary;
using Avalonia;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;
using SkiaSharp;

internal static partial class Program
{
    private static void CheckSpecialThumbnails(string folder, string[] samples)
    {
        static ContentItem Item(string path) => new(ContentLocation.Local(path), Path.GetFileName(path), false, new FileInfo(path).Length);
        static Bitmap? Read(ThumbnailService thumbnails, ContentItem item, int side)
        {
            var pending = thumbnails.ReadAsync(item, default, side);
            Pump(pending, 20000);
            return pending.Result;
        }
        static bool IsColor(Bitmap bitmap, Func<SKColor, bool> check)
        {
            using var buffer = new MemoryStream();
            bitmap.Save(buffer);
            buffer.Position = 0;
            using var pixels = SKBitmap.Decode(buffer);
            return check(pixels.GetPixel(0, 0));
        }

        using var art = new SKBitmap(640, 360);
        art.Erase(SKColors.Red);
        using var jpeg = art.Encode(SKEncodedImageFormat.Jpeg, 100);
        using var png = art.Encode(SKEncodedImageFormat.Png, 100);
        var psd = Path.Combine(folder, "preview.psd");
        var psb = Path.Combine(folder, "preview.psb");
        var legacy = Path.Combine(folder, "legacy.psd");
        var raw = Path.Combine(folder, "raw.psd");
        var drawing = Path.Combine(folder, "preview.dwg");
        var truncated = Path.Combine(folder, "truncated.dwg");
        var broken = Path.Combine(folder, "broken.psd");
        var dxf = Path.Combine(folder, "without-platform-preview.dxf");
        WritePhotoshopPreview(psd, 1, 1036, jpeg.ToArray());
        WritePhotoshopPreview(psb, 2, 1036, jpeg.ToArray());
        WritePhotoshopPreview(legacy, 1, 1033, jpeg.ToArray());
        var rgb = new byte[640 * 360 * 3];
        for (var channel = 0; channel < rgb.Length; channel += 3) rgb[channel] = 255;
        WritePhotoshopPreview(raw, 1, 1036, rgb, format: 0);
        WriteDrawingPreview(drawing, png.ToArray());
        File.WriteAllBytes(truncated, File.ReadAllBytes(drawing)[..105]);
        WritePhotoshopPreview(broken, 1, 1036, [0xff, 0xd8, 0, 0]);
        File.WriteAllText(dxf, "0\nEOF\n");

        var thumbnails = new ThumbnailService(new ContentSources());
        foreach (var file in new[] { psd, psb, drawing, raw })
        {
            using var full = Read(thumbnails, Item(file), 1024);
            using var small = Read(thumbnails, Item(file), 320);
            Check(full?.PixelSize == new PixelSize(640, 360) && small?.PixelSize == new PixelSize(320, 180),
                Path.GetFileName(file) + " preserves original pixels up to the requested physical size");
            Check(IsColor(full!, color => color.Red > 240 && color.Blue < 20), Path.GetFileName(file) + " preserves RGB channels");
        }
        using (var old = Read(thumbnails, Item(legacy), 320))
            Check(old is not null && IsColor(old, color => color.Blue > 240 && color.Red < 20), "Legacy Photoshop thumbnail corrects BGR channels");
        using (var missing = Read(thumbnails, Item(broken), 256))
            Check(missing is null, "Corrupt embedded JPEG permits the system icon fallback");
        using (var missing = Read(thumbnails, Item(truncated), 256))
            Check(missing is null, "A DWG preview range outside the file is skipped");
        using (var missing = Read(thumbnails, Item(dxf), 256))
            Check(missing is null && !FileFormats.CanReadInternally(dxf), "DXF with no system thumbnail stays outside the internal reader");

        var provider = new SpecialPreviewProvider(900, 506);
        using (var upgraded = Read(new(new ContentSources(), provider), Item(psd), 1024))
            Check(upgraded?.PixelSize == new PixelSize(900, 506) && provider.Calls == 1, "A larger system thumbnail improves an undersized embedded raster");
        using (var sufficient = Read(new(new ContentSources(), provider), Item(drawing), 320))
            Check(sufficient?.PixelSize == new PixelSize(320, 180) && provider.Calls == 1, "A sufficient embedded preview skips the system request");
        using (var native = Read(new(new ContentSources(), provider), Item(dxf), 1024))
            Check(native?.PixelSize == new PixelSize(900, 506) && provider.Calls == 2, "DXF can display an installed system thumbnail");
        using (var retained = Read(new(new ContentSources(), new SpecialPreviewProvider(200, 100)), Item(psd), 1024))
            Check(retained?.PixelSize == new PixelSize(640, 360), "A smaller system raster leaves the saved thumbnail in place");
        var slow = new SpecialPreviewProvider(900, 506, waitForCancellation: true);
        using (var retained = Read(new(new ContentSources(), slow), Item(psd), 1024))
            Check(retained?.PixelSize == new PixelSize(640, 360) && slow.Cancelled, "A slow optional upgrade is cancelled and the embedded preview is returned");
        using (var native = Read(new(new ContentSources(), provider), Item(broken), 1024))
            Check(native?.PixelSize == new PixelSize(900, 506), "A corrupt saved thumbnail still permits a system preview");

        var cacheDirectory = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        var disk = new ThumbnailDiskCache(cacheDirectory, 4 << 20);
        using (var cache = new ThumbnailMemoryCache(thumbnails, disk: disk))
        {
            var pending = cache.ReadAsync(Item(drawing), 1024, default);
            Pump(pending);
            using var cover = pending.Result;
            Check(cover?.Bitmap.PixelSize == new PixelSize(640, 360) && disk.Writes == 1, "Special thumbnails use the existing lossless PNG cache");
        }
        using (var cache = new ThumbnailMemoryCache(thumbnails, disk: new ThumbnailDiskCache(cacheDirectory, 4 << 20)))
        {
            var pending = cache.ReadAsync(Item(drawing), 1024, default);
            Pump(pending);
            using var cover = pending.Result;
            Check(cover?.Bitmap.PixelSize == new PixelSize(640, 360) && IsColor(cover.Bitmap, color => color == SKColors.Red),
                "Disk cache round-trip retains the DWG preview pixels and colors");
        }
        using (var entry = new FileEntry(Item(drawing)))
        using (var loader = new VisibleThumbnailLoader(thumbnails))
        {
            loader.SetVisible([entry]);
            WaitUntil(() => entry.HasThumbnail);
            Check(entry.Thumbnail is not null && !entry.HasSystemIcon && !FileFormats.CanReadInternally(drawing),
                "The browsing tile receives the prepared special thumbnail without entering the reader");
        }
        var local = OperatingSystem.IsMacOS() ? new ThumbnailService(new ContentSources(), new MacSystemThumbnailProvider()) : thumbnails;
        foreach (var path in samples)
        {
            var item = Item(path);
            using var embedded = Read(thumbnails, item, 1024);
            using var thumbnail = Read(local, item, 1024);
            Check(thumbnail is not null && thumbnail.PixelSize.Width is > 0 and <= 1024 && thumbnail.PixelSize.Height is > 0 and <= 1024,
                $"{item.Name}: embedded {embedded?.PixelSize.ToString() ?? "none"}; browser {thumbnail?.PixelSize}");
        }
        Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("embedded-preview-input") == 0,
            "Reading and fallback release embedded thumbnail buffers");
    }

    private static void WritePhotoshopPreview(string path, ushort version, ushort id, byte[] raster, uint format = 1)
    {
        Span<byte> header = stackalloc byte[34];
        header.Clear();
        "8BPS"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], version);
        BinaryPrimitives.WriteUInt16BigEndian(header[12..], 3);
        BinaryPrimitives.WriteInt32BigEndian(header[14..], 360);
        BinaryPrimitives.WriteInt32BigEndian(header[18..], 640);
        BinaryPrimitives.WriteUInt16BigEndian(header[22..], 8);
        BinaryPrimitives.WriteUInt16BigEndian(header[24..], 3);
        BinaryPrimitives.WriteInt32BigEndian(header[30..], 12 + 28 + ((raster.Length + 1) & ~1));
        using var file = File.Create(path);
        file.Write(header);
        Span<byte> resource = stackalloc byte[40];
        resource.Clear();
        "8BIM"u8.CopyTo(resource);
        BinaryPrimitives.WriteUInt16BigEndian(resource[4..], id);
        BinaryPrimitives.WriteInt32BigEndian(resource[8..], 28 + raster.Length);
        BinaryPrimitives.WriteUInt32BigEndian(resource[12..], format);
        BinaryPrimitives.WriteInt32BigEndian(resource[16..], 640);
        BinaryPrimitives.WriteInt32BigEndian(resource[20..], 360);
        BinaryPrimitives.WriteInt32BigEndian(resource[24..], 1920);
        BinaryPrimitives.WriteInt32BigEndian(resource[28..], 1920 * 360);
        BinaryPrimitives.WriteInt32BigEndian(resource[32..], raster.Length);
        BinaryPrimitives.WriteInt32BigEndian(resource[36..], 0x00180001);
        file.Write(resource);
        file.Write(raster);
        if (raster.Length % 2 != 0) file.WriteByte(0);
    }

    private static void WriteDrawingPreview(string path, byte[] png)
    {
        var header = new byte[94];
        "AC1027"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(13), 64);
        Convert.FromHexString("1F256D07D43628289D57CA3F9D44102B").CopyTo(header, 64);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(80), 10 + png.Length);
        header[84] = 1;
        header[85] = 6;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(86), header.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(90), png.Length);
        using var file = File.Create(path);
        file.Write(header);
        file.Write(png);
        file.Write(Convert.FromHexString("E0DA92F82BC9D7D762A835C062BBEFD4"));
    }

    private sealed class SpecialPreviewProvider(int width, int height, bool waitForCancellation = false) : ISystemThumbnailProvider
    {
        public bool PreferAllFiles => true;
        public int Calls { get; private set; }
        public bool Cancelled { get; private set; }
        public async Task<Bitmap?> ReadAsync(ContentLocation location, int side, CancellationToken token)
        {
            Calls++;
            if (waitForCancellation)
            {
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { Cancelled = true; throw; }
            }
            using var pixels = new SKBitmap(width, height);
            pixels.Erase(SKColors.Blue);
            using var data = pixels.Encode(SKEncodedImageFormat.Png, 100);
            using var image = data.AsStream();
            return new Bitmap(image);
        }
    }
}
