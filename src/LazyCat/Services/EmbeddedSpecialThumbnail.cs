using System.Buffers.Binary;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;
using SkiaSharp;

namespace LazyCat.Services;

// Read the saved preview ranges, skipping Photoshop layers and CAD entities.
internal static class EmbeddedSpecialThumbnail
{
    internal const int MaxPayload = 16 << 20;
    private const int MaxPixels = 4096 * 4096;
    private static ReadOnlySpan<byte> DwgImageStart =>
        [0x1f, 0x25, 0x6d, 0x07, 0xd4, 0x36, 0x28, 0x28, 0x9d, 0x57, 0xca, 0x3f, 0x9d, 0x44, 0x10, 0x2b];
    private static ReadOnlySpan<byte> PngHeader => [137, 80, 78, 71, 13, 10, 26, 10];
    private enum RasterKind { Jpeg, LegacyJpeg, Png, Dib, Rgb, Bgr }
    private readonly record struct Raster(long Offset, int Length, int Width, int Height, RasterKind Kind, int PixelOffset = 0);

    internal static async Task<Bitmap?> ReadAsync(string path, int side, CancellationToken token)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".psd" or ".psb" or ".dwg")) return null;
        using var input = BackgroundFileRead.Open(path);
        List<Raster> candidates;
        using (await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.PreviewArchive, token).ConfigureAwait(false))
            candidates = extension == ".dwg" ? ReadDrawingDirectory(input, token) : ReadPhotoshopDirectory(input, token);
        foreach (var candidate in candidates.OrderByDescending(raster => (long)raster.Width * raster.Height)
            .ThenByDescending(raster => raster.Kind == RasterKind.Png).Take(4))
        {
            try
            {
                ResourceLease<byte[]> bytes;
                using (await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.PreviewArchive, token).ConfigureAwait(false))
                    bytes = ReadRaster(input, candidate, token);
                using var payload = bytes;
                using var pixels = await ImageReadGate.EnterPreviewAsync(token).ConfigureAwait(false);
                using var image = new MemoryStream(payload.Value, writable: false);
                if (candidate.Kind is RasterKind.Jpeg or RasterKind.LegacyJpeg)
                {
                    using var inputImage = new SkiaImageInput(image, token);
                    var codec = inputImage.Codec;
                    if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Jpeg
                        || codec.Info.Width != candidate.Width || codec.Info.Height != candidate.Height)
                        continue;
                    if (candidate.Kind == RasterKind.LegacyJpeg) return DecodeLegacyJpeg(codec, inputImage, side, token);
                }
                image.Position = 0;
                return StreamImageDecoder.Decode(image, true, default, token, out _, side);
            }
            catch (InvalidDataException) { } // Try any other saved raster, then the system thumbnail.
        }
        return null;
    }

    internal static async Task<Bitmap?> ReadMacPhotoshopCompositeAsync(string path, int side, CancellationToken token)
    {
        using var input = BackgroundFileRead.Open(path);
        if (input.Length > PreviewWorkPolicy.LargeSourceBytes || !HasBoundedPhotoshopCanvas(input)) return null;
        using var pixels = await ImageReadGate.EnterPreviewAsync(token).ConfigureAwait(false);
        // ImageIO can read the saved composite of some PSD/PSB files for
        // which Quick Look has no thumbnail generator.
        return MacImageSourceDecoder.TryDecode(input, true, default, side, token, out var result, out _) ? result : null;
    }

    private static bool HasBoundedPhotoshopCanvas(Stream input)
    {
        Span<byte> header = stackalloc byte[26];
        return ReadAt(input, 0, header, input.Length) && header[..4].SequenceEqual("8BPS"u8)
            && BinaryPrimitives.ReadUInt16BigEndian(header[4..]) is 1 or 2
            && ValidSize(U32BE(header[18..]), U32BE(header[14..]));
    }

    // Adobe Photoshop File Formats Specification: both PSD and PSB use
    // 32-bit lengths here, including in their image resource blocks.
    private static List<Raster> ReadPhotoshopDirectory(Stream input, CancellationToken token)
    {
        List<Raster> candidates = [];
        Span<byte> header = stackalloc byte[30];
        if (!ReadAt(input, 0, header, input.Length) || !header[..4].SequenceEqual("8BPS"u8)
            || BinaryPrimitives.ReadUInt16BigEndian(header[4..]) is not (1 or 2)) return candidates;
        var directory = header.Length + (long)U32BE(header[26..]);
        if (!ReadAt(input, directory, header[..4], input.Length)) return candidates;
        var position = directory + 4;
        var end = position + U32BE(header);
        if (end > input.Length) return candidates;
        for (var entries = 0; position < end && entries < 4096; entries++)
        {
            token.ThrowIfCancellationRequested();
            if (!ReadAt(input, position, header[..7], end) || !header[..4].SequenceEqual("8BIM"u8)) break;
            var id = BinaryPrimitives.ReadUInt16BigEndian(header[4..]);
            var lengthOffset = position + 6 + ((header[6] + 2) & ~1); // Pascal name, including pad.
            if (!ReadAt(input, lengthOffset, header[..4], end)) break;
            var length = U32BE(header);
            var data = lengthOffset + 4;
            position = data + ((length + 1L) & ~1L);
            if (position > end) break;
            if (id is not (1036 or 1033) || length < 28 || !ReadAt(input, data, header[..28], end)) continue;
            var format = U32BE(header);
            var width = U32BE(header[4..]);
            var height = U32BE(header[8..]);
            var size = U32BE(header[20..]);
            if (!ValidSize(width, height) || size is 0 or > MaxPayload || size > length - 28
                || U32BE(header[24..]) != 0x00180001) continue;
            var pitch = (width * 3 + 3) & ~3u;
            if (format == 1)
                candidates.Add(new(data + 28, (int)size, (int)width, (int)height, id == 1036 ? RasterKind.Jpeg : RasterKind.LegacyJpeg));
            else if (format == 0 && U32BE(header[12..]) == pitch && size == pitch * height)
                candidates.Add(new(data + 28, (int)size, (int)width, (int)height, id == 1036 ? RasterKind.Rgb : RasterKind.Bgr));
        }
        return candidates;
    }

    // ODA DWG image seeker and preview directory. The PNG and DIB entries
    // contain absolute byte ranges; the other entry types need a system handler.
    private static List<Raster> ReadDrawingDirectory(Stream input, CancellationToken token)
    {
        List<Raster> candidates = [];
        Span<byte> header = stackalloc byte[40];
        if (!ReadAt(input, 0, header[..17], input.Length) || !header[..4].SequenceEqual("AC10"u8)
            || !char.IsAsciiDigit((char)header[4]) || !char.IsAsciiDigit((char)header[5])) return candidates;
        var start = U32LE(header[13..]);
        if (start < 17 || !ReadAt(input, start, header[..21], input.Length)
            || !header[..16].SequenceEqual(DwgImageStart)) return candidates;
        var count = header[20];
        var firstRaster = start + 21L + count * 9;
        var end = start + 20L + U32LE(header[16..]);
        if (end < firstRaster || end > input.Length) return candidates;
        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (!ReadAt(input, start + 21L + index * 9, header[..9], end)) break;
            var type = header[0];
            var data = U32LE(header[1..]);
            var length = U32LE(header[5..]);
            if (data < firstRaster || length is 0 or > MaxPayload || data + (long)length > end) continue;
            if (type == 6 && length >= 24 && ReadAt(input, data, header[..24], end)
                && header[..8].SequenceEqual(PngHeader) && header[12..16].SequenceEqual("IHDR"u8))
            {
                var width = U32BE(header[16..]);
                var height = U32BE(header[20..]);
                if (ValidSize(width, height)) candidates.Add(new(data, (int)length, (int)width, (int)height, RasterKind.Png));
            }
            else if (type == 2 && length >= 40 && ReadAt(input, data, header, end)
                && ReadDibHeader(header, data, (int)length) is { } dib) candidates.Add(dib);
        }
        return candidates;
    }

    private static Raster? ReadDibHeader(ReadOnlySpan<byte> header, long offset, int length)
    {
        var headerSize = U32LE(header);
        var width = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        var height = Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(header[8..]));
        var planes = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
        var compression = U32LE(header[16..]);
        var colors = U32LE(header[32..]);
        if (headerSize is not (40 or 52 or 56 or 108 or 124) || width < 1 || !ValidSize((uint)width, (uint)height)
            || planes != 1 || bits is not (1 or 4 or 8 or 16 or 24 or 32)
            || compression != 0 && !(compression == 3 && bits is 16 or 32)) return null;
        var palette = colors == 0 && bits <= 8 ? 1u << bits : colors;
        var masks = compression == 3 && headerSize == 40 ? 12 : 0;
        var pixels = headerSize + (long)palette * 4 + masks;
        var pitch = ((width * bits + 31) / 32) * 4;
        return pixels + pitch * height <= length ? new(offset, length, width, (int)height, RasterKind.Dib, (int)pixels) : null;
    }

    private static ResourceLease<byte[]> ReadRaster(Stream input, Raster raster, CancellationToken token)
    {
        var prefix = raster.Kind switch { RasterKind.Dib => 14, RasterKind.Rgb or RasterKind.Bgr => 54, _ => 0 };
        var length = prefix + raster.Length;
        var lease = ResourceLease<byte[]>.Create(() => new byte[length], static _ => { }, "embedded-preview-input", length);
        try
        {
            var buffer = lease.Value.AsSpan();
            input.Position = raster.Offset;
            for (var offset = prefix; offset < buffer.Length; offset += 65536)
            {
                token.ThrowIfCancellationRequested();
                input.ReadExactly(buffer.Slice(offset, Math.Min(65536, buffer.Length - offset)));
            }
            if (prefix != 0)
            {
                "BM"u8.CopyTo(buffer);
                BinaryPrimitives.WriteInt32LittleEndian(buffer[2..], length);
                BinaryPrimitives.WriteInt32LittleEndian(buffer[10..], prefix + raster.PixelOffset);
            }
            if (prefix == 54)
            {
                BinaryPrimitives.WriteInt32LittleEndian(buffer[14..], 40);
                BinaryPrimitives.WriteInt32LittleEndian(buffer[18..], raster.Width);
                BinaryPrimitives.WriteInt32LittleEndian(buffer[22..], -raster.Height);
                BinaryPrimitives.WriteInt16LittleEndian(buffer[26..], 1);
                BinaryPrimitives.WriteInt16LittleEndian(buffer[28..], 24);
                if (raster.Kind == RasterKind.Rgb)
                {
                    var pitch = (raster.Width * 3 + 3) & ~3;
                    for (var y = 0; y < raster.Height; y++)
                    {
                        token.ThrowIfCancellationRequested();
                        var row = buffer.Slice(prefix + y * pitch, raster.Width * 3);
                        for (var x = 0; x < row.Length; x += 3) (row[x], row[x + 2]) = (row[x + 2], row[x]);
                    }
                }
            }
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }

    private static Bitmap DecodeLegacyJpeg(SKCodec codec, SkiaImageInput input, int side, CancellationToken token)
    {
        var target = AnimationPixels.Target(new(codec.Info.Width, codec.Info.Height), default, side);
        using var budget = ResourceBudget.Shared.Reserve("image-decode", (long)codec.Info.Width * codec.Info.Height * 4
            + (long)target.Width * target.Height * 8);
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var decoded = new SKBitmap(info);
        if (decoded.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException();
        var status = codec.GetPixels(info, decoded.GetPixels());
        input.ThrowIfFailed();
        if (status != SKCodecResult.Success)
            throw new InvalidDataException("无法解码 Photoshop 缩略图。");
        token.ThrowIfCancellationRequested();
        using var resized = target.Width == info.Width && target.Height == info.Height ? null
            : decoded.Resize(new SKImageInfo(target.Width, target.Height, info.ColorType, info.AlphaType), SKFilterQuality.High)
                ?? throw new InvalidDataException("无法缩放 Photoshop 缩略图。");
        var image = resized ?? decoded;
        // Photoshop 4 stores blue and red in reverse order in the JPEG.
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, image.GetPixels(),
            new PixelSize(image.Width, image.Height), new Vector(96, 96), image.RowBytes);
    }

    private static bool ReadAt(Stream input, long offset, Span<byte> bytes, long end)
    {
        if (offset < 0 || offset > end - bytes.Length) return false;
        input.Position = offset;
        input.ReadExactly(bytes);
        return true;
    }

    private static uint U32BE(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);
    private static uint U32LE(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    internal static bool ValidSize(uint width, uint height) =>
        width is > 0 and <= 8192 && height is > 0 and <= 8192 && (long)width * height <= MaxPixels;

    internal static Bitmap? DecodeDib(Stream input, long offset, int length, int side, CancellationToken token)
    {
        Span<byte> header = stackalloc byte[40];
        if (length is < 40 or > MaxPayload || !ReadAt(input, offset, header, input.Length)
            || ReadDibHeader(header, offset, length) is not { } raster) return null;
        using var payload = ReadRaster(input, raster, token);
        using var image = new MemoryStream(payload.Value, writable: false);
        return StreamImageDecoder.Decode(image, true, default, token, out _, side, "preview.bmp");
    }
}
