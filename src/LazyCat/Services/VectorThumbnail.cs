using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Avalonia.Media.Imaging;
using LazyCat.Core;

namespace LazyCat.Services;

internal static partial class VectorThumbnail
{
    private const int MaxPayload = EmbeddedSpecialThumbnail.MaxPayload;
    private const int TextWindow = 4 << 20;

    internal static async Task<Bitmap?> ReadAsync(string path, int side, CancellationToken token)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        switch (extension)
        {
            case ".ai":
                if (!HasPdfHeader(path)) return null;
                await using (var pdf = await OfficeDocumentPages.OpenPdfAsync(path, null, token, coverOnly: true).ConfigureAwait(false))
                    return await pdf.RenderAsync(0, new(side, side), token, preview: true).ConfigureAwait(false);
            case ".svg":
            case ".svgz":
                return await RenderSvgAsync(path, side, token).ConfigureAwait(false);
            case ".cdr":
            case ".eps":
            case ".epsf":
            case ".epsi":
            case ".dxf":
                using (await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.PreviewArchive, token).ConfigureAwait(false))
                using (var input = BackgroundFileRead.Open(path))
                using (await ImageReadGate.EnterPreviewAsync(token).ConfigureAwait(false))
                {
                    return extension switch
                    {
                        ".cdr" => ReadCorel(input, side, token),
                        ".dxf" => ReadDxf(input, side, token),
                        _ => ReadEps(input, side, token)
                    };
                }
            default: return null;
        }
    }

    private static bool HasPdfHeader(string path)
    {
        using var input = BackgroundFileRead.Open(path);
        Span<byte> signature = stackalloc byte[5];
        return ReadAt(input, 0, signature) && signature.SequenceEqual("%PDF-"u8);
    }

    private static Bitmap? ReadCorel(Stream input, int side, CancellationToken token)
    {
        Span<byte> header = stackalloc byte[12];
        if (!ReadAt(input, 0, header)) return null;
        if (header.StartsWith("PK\u0003\u0004"u8))
            return ReadCorelZip(input, side, token);
        if (!header[..4].SequenceEqual("RIFF"u8) || !header[8..11].SequenceEqual("CDR"u8)) return null;
        var end = 8L + ReadUInt32(header[4..]);
        if (end > input.Length) return null;
        long position = 12;
        for (var chunk = 0; chunk < 4096 && position <= end - 8; chunk++)
        {
            token.ThrowIfCancellationRequested();
            if (!ReadAt(input, position, header[..8])) break;
            var length = ReadUInt32(header[4..]);
            var data = position + 8;
            position = data + ((length + 1L) & ~1L);
            if (position > end) break;
            if (!header[..4].SequenceEqual("DISP"u8) || length is < 44 or > MaxPayload) continue;
            if (ReadAt(input, data, header[..4]) && ReadUInt32(header) == 8)
                return EmbeddedSpecialThumbnail.DecodeDib(input, data + 4, (int)length - 4, side, token);
        }
        return null;
    }

    private static Bitmap? ReadCorelZip(Stream input, int side, CancellationToken token)
    {
        // Bound the central directory before ZipArchive allocates its index. Only saved
        // first-page previews are read; the nested document is never opened.
        var tail = new byte[(int)Math.Min(input.Length, 65557)];
        if (!ReadAt(input, input.Length - tail.Length, tail)) return null;
        var footer = FindZipEnd(tail);
        if (footer < 0) return null;
        var end = tail.AsSpan(footer);
        if (ReadUInt32(end[4..]) != 0 || ReadUInt16(end[8..]) != ReadUInt16(end[10..])
            || ReadUInt16(end[10..]) > 8192 || ReadUInt32(end[12..]) > 4 << 20
            || (long)ReadUInt32(end[16..]) + ReadUInt32(end[12..]) != input.Length - tail.Length + footer)
            return null;
        using var budget = ResourceBudget.Shared.Reserve("embedded-preview-directory", ReadUInt32(end[12..]) + ReadUInt16(end[10..]) * 512L);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.GetEntry("content/riffData.cdr") is null && zip.GetEntry("content/root.dat") is null) return null;
        Bitmap? best = null;
        try
        {
            foreach (var name in new[] { "previews/page1.png", "metadata/thumbnails/page1.bmp", "previews/thumbnail.png" })
            {
                token.ThrowIfCancellationRequested();
                if (zip.GetEntry(name) is not { Length: > 0 and <= MaxPayload } item) continue;
                try
                {
                    using var lease = Allocate((int)item.Length);
                    using var source = item.Open();
                    ReadInChunks(source, lease.Value, token);
                    using var raster = new MemoryStream(lease.Value, writable: false);
                    var image = DecodePreview(raster, side, token);
                    if (image is null) continue;
                    if (best is null || (long)image.PixelSize.Width * image.PixelSize.Height > (long)best.PixelSize.Width * best.PixelSize.Height)
                    { best?.Dispose(); best = image; }
                    else image.Dispose();
                    if (Math.Max(best.PixelSize.Width, best.PixelSize.Height) >= side) break;
                }
                catch (InvalidDataException) { } // A different saved preview may still be valid.
            }
            var result = best;
            best = null;
            return result;
        }
        finally { best?.Dispose(); }
    }

    private static int FindZipEnd(ReadOnlySpan<byte> tail)
    {
        for (var offset = tail.Length - 22; offset >= 0; offset--)
            if (tail[offset..].StartsWith("PK\u0005\u0006"u8)
                && offset + 22 + ReadUInt16(tail[(offset + 20)..]) == tail.Length)
                return offset;
        return -1;
    }

    private static Bitmap? ReadDxf(Stream input, int side, CancellationToken token)
    {
        // The optional ASCII THUMBNAILIMAGE section is near the end. Never
        // traverse the drawing's entities or binary object sections to find it.
        using var window = Allocate((int)Math.Min(TextWindow, input.Length));
        input.Position = input.Length - window.Value.Length;
        ReadInChunks(input, window.Value, token);
        var text = Encoding.ASCII.GetString(window.Value);
        var marker = text.LastIndexOf("THUMBNAILIMAGE", StringComparison.Ordinal);
        if (marker < 1) return null;
        var lineStart = text.LastIndexOf('\n', marker - 1) + 1;
        if (!text.AsSpan(lineStart, marker - lineStart).Trim().IsEmpty) return null;
        var groupHeader = text[Math.Max(0, marker - 64)..marker].TrimEnd().Split('\n');
        if (groupHeader.Length < 3 || groupHeader[^1].Trim() != "2"
            || groupHeader[^2].Trim() != "SECTION" || groupHeader[^3].Trim() != "0") return null;
        using var lines = new StringReader(text[marker..]);
        if (lines.ReadLine()?.Trim() != "THUMBNAILIMAGE" || lines.ReadLine()?.Trim() != "90"
            || !int.TryParse(lines.ReadLine(), out var length) || length is < 24 or > TextWindow / 2)
            return null;
        using var payload = Allocate(length);
        var cursor = 0;
        while (cursor < length)
        {
            token.ThrowIfCancellationRequested();
            if (lines.ReadLine()?.Trim() != "310" || lines.ReadLine()?.Trim() is not { Length: > 0 and <= 256 } hex
                || !AppendHex(hex, payload.Value, ref cursor)) return null;
        }
        if (lines.ReadLine()?.Trim() != "0" || lines.ReadLine()?.Trim() != "ENDSEC") return null;
        using var preview = new MemoryStream(payload.Value, writable: false);
        return DecodePreview(preview, side, token) ?? EmbeddedSpecialThumbnail.DecodeDib(preview, 0, length, side, token);
    }

    private static Bitmap? ReadEps(Stream input, int side, CancellationToken token)
    {
        Span<byte> header = stackalloc byte[30];
        if (!ReadAt(input, 0, header)) return null;
        if (ReadUInt32(header) == 0xc6d3d0c5)
        {
            var offset = ReadUInt32(header[20..]);
            var length = ReadUInt32(header[24..]);
            if (offset < header.Length || length is < 8 or > MaxPayload || (long)offset + length > input.Length)
                return null;
            using var payload = Allocate((int)length);
            input.Position = offset;
            ReadInChunks(input, payload.Value, token);
            if (!payload.Value.AsSpan().StartsWith("II\u002a\0"u8)
                && !payload.Value.AsSpan().StartsWith("MM\0\u002a"u8)) return null;
            using var tiff = new MemoryStream(payload.Value, writable: false);
            return StreamImageDecoder.Decode(tiff, true, default, token, out _, side, "preview.tiff");
        }
        if (!header.StartsWith("%!PS-Adobe-"u8)) return null;
        using var window = Allocate((int)Math.Min(TextWindow, input.Length));
        input.Position = 0;
        ReadInChunks(input, window.Value, token);
        var text = Encoding.ASCII.GetString(window.Value);
        var marker = text.IndexOf("\n%%BeginPreview:", StringComparison.Ordinal);
        if (marker < 0) return null;
        using var lines = new StringReader(text[(marker + 1 + "%%BeginPreview:".Length)..]);
        var fields = lines.ReadLine()?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields is not { Length: 4 } || !uint.TryParse(fields[0], out var width) || !uint.TryParse(fields[1], out var height)
            || !int.TryParse(fields[2], out var depth) || depth is not (1 or 2 or 4 or 8)
            || !int.TryParse(fields[3], out var lineCount) || lineCount is <= 0 or > 65536
            || !EmbeddedSpecialThumbnail.ValidSize(width, height)) return null;
        var pitch = ((int)width * depth + 7) / 8;
        var lengthEpsi = pitch * (int)height;
        if (lengthEpsi > TextWindow / 2) return null;
        using var pixels = Allocate(lengthEpsi);
        var cursor = 0;
        for (var line = 0; line < lineCount; line++)
        {
            token.ThrowIfCancellationRequested();
            if (lines.ReadLine()?.TrimStart() is not { Length: > 1 } row || row[0] != '%'
                || !AppendHex(row.AsSpan(1), pixels.Value, ref cursor)) return null;
        }
        return cursor == lengthEpsi && lines.ReadLine()?.Trim() == "%%EndPreview"
            ? DecodeEpsi(pixels.Value, (int)width, (int)height, pitch, depth, side, token) : null;
    }

    private static Bitmap? DecodePreview(Stream preview, int side, CancellationToken token)
    {
        Span<byte> header = stackalloc byte[26];
        if (!ReadAt(preview, 0, header)) return null;
        if (header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            if (!EmbeddedSpecialThumbnail.ValidSize(BinaryPrimitives.ReadUInt32BigEndian(header[16..]),
                    BinaryPrimitives.ReadUInt32BigEndian(header[20..]))) return null;
        }
        else if (header.StartsWith("BM"u8))
        {
            var width = BinaryPrimitives.ReadInt32LittleEndian(header[18..]);
            var height = Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(header[22..]));
            if (!EmbeddedSpecialThumbnail.ValidSize((uint)width, (uint)height)) return null;
        }
        else return null;
        preview.Position = 0;
        return StreamImageDecoder.Decode(preview, true, default, token, out _, side);
    }

    private static bool AppendHex(ReadOnlySpan<char> text, Span<byte> bytes, ref int cursor)
    {
        var first = -1;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch)) continue;
            var value = ch switch
            {
                >= '0' and <= '9' => ch - '0',
                >= 'a' and <= 'f' => ch - 'a' + 10,
                >= 'A' and <= 'F' => ch - 'A' + 10,
                _ => -1
            };
            if (value < 0 || cursor >= bytes.Length) return false;
            if (first < 0) first = value;
            else { bytes[cursor++] = (byte)((first << 4) | value); first = -1; }
        }
        return first == -1;
    }

    private static ResourceLease<byte[]> Allocate(int size) =>
        ResourceLease<byte[]>.Create(() => new byte[size], static _ => { }, "embedded-preview-input", size);
    private static bool ReadAt(Stream input, long offset, Span<byte> bytes)
    {
        if (offset < 0 || offset > input.Length - bytes.Length) return false;
        input.Position = offset;
        input.ReadExactly(bytes);
        return true;
    }
    private static void ReadInChunks(Stream source, Span<byte> bytes, CancellationToken token)
    {
        while (!bytes.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            var size = Math.Min(bytes.Length, 65536);
            source.ReadExactly(bytes[..size]);
            bytes = bytes[size..];
        }
    }
    private static ushort ReadUInt16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    private static uint ReadUInt32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
}
