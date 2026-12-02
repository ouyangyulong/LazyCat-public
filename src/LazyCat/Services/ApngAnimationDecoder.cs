using System.Buffers.Binary;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using LazyCat.Core;
using ICSharpCode.SharpZipLib.Checksum;
using SkiaSharp;

namespace LazyCat.Services;

// APNG chunk index only: compressed frame bytes remain in the caller-owned stream.
// Compositing keeps a display-sized canvas and, for PREVIOUS, one saved canvas.
internal sealed class ApngAnimationDecoder : IAnimationDecoder
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
    private sealed record Chunk(long Offset, int Length, string Type);
    private sealed record Frame(int Width, int Height, int X, int Y, TimeSpan Delay, byte Dispose, byte Blend)
    {
        public List<Chunk> Data { get; } = new();
    }
    private readonly Stream stream;
    private readonly byte[] header;
    private readonly List<Chunk> shared = new();
    private readonly List<Frame> frames = new();
    private SKBitmap? canvas;
    private SKBitmap? previous;
    private IDisposable? canvasBudget;
    private int lastFrame = -1;
    public int FrameCount => frames.Count;
    public long Plays { get; }
    public ReadingImageSize OriginalSize { get; }

    public static bool IsAnimated(Stream stream, CancellationToken token)
    {
        var position = stream.Position;
        try
        {
            Span<byte> signature = stackalloc byte[8];
            if (stream.ReadAtLeast(signature, 8, false) != 8 || !signature.SequenceEqual(Signature)) return false;
            var chunk = new byte[8];
            while (stream.Position < stream.Length)
            {
                token.ThrowIfCancellationRequested();
                stream.ReadExactly(chunk);
                var length = BinaryPrimitives.ReadUInt32BigEndian(chunk);
                var type = Encoding.ASCII.GetString(chunk, 4, 4);
                if (type == "acTL") return true;
                if (type is "IDAT" or "IEND") return false;
                var next = checked(stream.Position + length + 4);
                if (next > stream.Length) return false;
                stream.Position = next;
            }
            return false;
        }
        finally { stream.Position = position; }
    }

    public ApngAnimationDecoder(Stream stream, bool archiveMember, CancellationToken token)
    {
        this.stream = stream;
        stream.Position = 0;
        var signature = new byte[8]; stream.ReadExactly(signature);
        if (!signature.SequenceEqual(Signature)) throw Invalid();
        byte[]? imageHeader = null;
        uint declaredFrames = 0;
        long plays = 0;
        long sequence = 0;
        Frame? frame = null;
        var imageDataSeen = false;
        var ended = false;
        var buffer = new byte[65536];
        var chunkHeader = new byte[8];
        var crcBytes = new byte[4];
        while (stream.Position < stream.Length)
        {
            token.ThrowIfCancellationRequested();
            var offset = stream.Position;
            stream.ReadExactly(chunkHeader);
            var unsignedLength = BinaryPrimitives.ReadUInt32BigEndian(chunkHeader);
            if (unsignedLength > int.MaxValue || stream.Length - stream.Position < (long)unsignedLength + 4) throw Invalid();
            var length = (int)unsignedLength;
            var type = Encoding.ASCII.GetString(chunkHeader, 4, 4);
            var chunk = new Chunk(offset, length, type);
            var crc = new Crc32(); crc.Update(new ArraySegment<byte>(chunkHeader, 4, 4));
            var control = type is "IHDR" or "acTL" or "fcTL" ? new byte[Math.Min(length, 26)] : Array.Empty<byte>();
            var copied = 0;
            for (var remaining = length; remaining > 0;)
            {
                token.ThrowIfCancellationRequested();
                var take = Math.Min(buffer.Length, remaining); stream.ReadExactly(buffer.AsSpan(0, take));
                crc.Update(new ArraySegment<byte>(buffer, 0, take));
                var count = Math.Min(control.Length - copied, take);
                if (count > 0) { buffer.AsSpan(0, count).CopyTo(control.AsSpan(copied)); copied += count; }
                remaining -= take;
            }
            stream.ReadExactly(crcBytes);
            if ((uint)crc.Value != BinaryPrimitives.ReadUInt32BigEndian(crcBytes)) throw Invalid();
            if (imageHeader is null && type != "IHDR") throw Invalid();
            switch (type)
            {
                case "IHDR":
                    if (imageHeader is not null || length != 13) throw Invalid();
                    imageHeader = control;
                    var width = ReadInt(control, 0); var height = ReadInt(control, 4);
                    if (width <= 0 || height <= 0) throw Invalid();
                    OriginalSize = new(width, height);
                    if (archiveMember && (long)width * height > 100000000)
                        throw new NotSupportedException($"图片尺寸 {width} × {height}，超过当前包内图片一亿像素的读取限制。");
                    break;
                case "acTL":
                    if (declaredFrames != 0 || imageDataSeen || length != 8) throw Invalid();
                    declaredFrames = BinaryPrimitives.ReadUInt32BigEndian(control);
                    if (declaredFrames == 0) throw Invalid();
                    plays = BinaryPrimitives.ReadUInt32BigEndian(control.AsSpan(4));
                    break;
                case "fcTL":
                    if (declaredFrames == 0 || length != 26 || BinaryPrimitives.ReadUInt32BigEndian(control) != sequence++) throw Invalid();
                    if (frame is not null && frame.Data.Count == 0) throw Invalid();
                    var w = ReadInt(control, 4); var h = ReadInt(control, 8);
                    var x = ReadInt(control, 12); var y = ReadInt(control, 16);
                    if (w <= 0 || h <= 0 || x < 0 || y < 0 || (long)x + w > OriginalSize.Width || (long)y + h > OriginalSize.Height
                        || control[24] > 2 || control[25] > 1) throw Invalid();
                    if (!imageDataSeen && (w != OriginalSize.Width || h != OriginalSize.Height || x != 0 || y != 0)) throw Invalid();
                    var numerator = BinaryPrimitives.ReadUInt16BigEndian(control.AsSpan(20));
                    var denominator = BinaryPrimitives.ReadUInt16BigEndian(control.AsSpan(22));
                    var milliseconds = numerator == 0 ? 100 : 1000d * numerator / (denominator == 0 ? 100 : denominator);
                    frame = new(w, h, x, y, TimeSpan.FromMilliseconds(Math.Max(10, milliseconds)), control[24], control[25]);
                    frames.Add(frame);
                    break;
                case "IDAT":
                    imageDataSeen = true;
                    // A default PNG image before the first fcTL is not an animation frame.
                    if (frame is not null)
                    {
                        if (frames.Count != 1 || frame.Data.Any(data => data.Type != "IDAT")) throw Invalid();
                        frame.Data.Add(chunk);
                    }
                    break;
                case "fdAT":
                    if (frame is null || !imageDataSeen || length < 4) throw Invalid();
                    var resume = stream.Position; stream.Position = offset + 8; stream.ReadExactly(crcBytes); stream.Position = resume;
                    if (BinaryPrimitives.ReadUInt32BigEndian(crcBytes) != sequence++ || frame.Data.Any(data => data.Type == "IDAT")) throw Invalid();
                    frame.Data.Add(chunk);
                    break;
                case "IEND":
                    if (length != 0) throw Invalid();
                    ended = true;
                    break;
                default:
                    if (!imageDataSeen && type is "PLTE" or "tRNS" or "cHRM" or "gAMA" or "sRGB" or "iCCP" or "sBIT") shared.Add(chunk);
                    // Unknown critical chunks change pixel interpretation and cannot be ignored.
                    else if ((chunkHeader[4] & 32) == 0) throw Invalid();
                    break;
            }
            if (ended) break;
        }
        if (!ended || imageHeader is null || frames.Count != declaredFrames || frame is null || frame.Data.Count == 0) throw Invalid();
        header = imageHeader; Plays = plays;
    }

    public TimeSpan Duration(int index) => frames[index].Delay;
    public Bitmap DecodeFrame(int index, PixelSize target, CancellationToken token)
    {
        if (canvas is null || canvas.Width != target.Width || canvas.Height != target.Height || index <= lastFrame)
        {
            canvas?.Dispose(); previous?.Dispose(); previous = null;
            canvas = null;
            canvasBudget?.Dispose(); canvasBudget = null;
            canvasBudget = LazyCat.Core.ResourceBudget.Shared.Reserve("apng-canvas", checked((long)target.Width * target.Height * 12));
            canvas = new(new SKImageInfo(target.Width, target.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            if (canvas.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException();
            canvas.Erase(SKColors.Transparent); lastFrame = -1;
        }
        for (var next = lastFrame + 1; next <= index; next++)
        {
            token.ThrowIfCancellationRequested();
            using var drawing = new SKCanvas(canvas);
            SKRect Bounds(Frame item) => new((float)((double)item.X * target.Width / OriginalSize.Width),
                (float)((double)item.Y * target.Height / OriginalSize.Height),
                (float)((double)(item.X + item.Width) * target.Width / OriginalSize.Width),
                (float)((double)(item.Y + item.Height) * target.Height / OriginalSize.Height));
            if (lastFrame >= 0)
            {
                var prior = frames[lastFrame];
                if (prior.Dispose == 1 || lastFrame == 0 && prior.Dispose == 2)
                {
                    using var clear = new SKPaint { BlendMode = SKBlendMode.Src, Color = SKColors.Transparent };
                    drawing.DrawRect(Bounds(prior), clear);
                }
                else if (prior.Dispose == 2 && previous is not null)
                {
                    using var restore = new SKPaint { BlendMode = SKBlendMode.Src };
                    drawing.DrawBitmap(previous, 0, 0, restore);
                }
            }
            previous?.Dispose(); previous = null;
            var current = frames[next];
            if (current.Dispose == 2) previous = canvas.Copy();
            using var encoded = FramePng(current, token);
            using var input = new BoundedSkiaStream(encoded, token);
            using var codec = SKCodec.Create(input) ?? throw Invalid();
            input.ThrowIfFailed();
            var info = new SKImageInfo(current.Width, current.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var patchBudget = LazyCat.Core.ResourceBudget.Shared.Reserve("apng-patch", checked((long)current.Width * current.Height * 4));
            using var patch = new SKBitmap(info);
            if (patch.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException();
            var result = codec.GetPixels(info, patch.GetPixels(), patch.RowBytes, SKCodecOptions.Default);
            input.ThrowIfFailed();
            if (result != SKCodecResult.Success) throw Invalid();
            using var paint = new SKPaint { BlendMode = current.Blend == 0 ? SKBlendMode.Src : SKBlendMode.SrcOver, FilterQuality = SKFilterQuality.High };
            drawing.DrawBitmap(patch, Bounds(current), paint);
            drawing.Flush(); lastFrame = next;
        }
        token.ThrowIfCancellationRequested();
        return AnimationPixels.Copy(canvas, target);
    }

    private Stream FramePng(Frame frame, CancellationToken token)
    {
        var output = new SegmentedMemoryStream();
        try
        {
            output.Write(Signature);
            var ihdr = header.ToArray(); BinaryPrimitives.WriteInt32BigEndian(ihdr, frame.Width); BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), frame.Height);
            WriteChunk(output, "IHDR", ihdr);
            var buffer = new byte[65536];
            foreach (var chunk in shared)
            {
                stream.Position = chunk.Offset;
                Copy(stream, output, (long)chunk.Length + 12, buffer, null, token);
            }
            foreach (var data in frame.Data)
            {
                var skip = data.Type == "fdAT" ? 4 : 0;
                var count = data.Length - skip;
                var length = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(length, count); output.Write(length);
                var type = Encoding.ASCII.GetBytes("IDAT"); output.Write(type);
                var crc = new Crc32(); crc.Update(type);
                stream.Position = data.Offset + 8 + skip;
                Copy(stream, output, count, buffer, crc, token);
                BinaryPrimitives.WriteUInt32BigEndian(length, (uint)crc.Value); output.Write(length);
            }
            WriteChunk(output, "IEND", Array.Empty<byte>());
            output.Position = 0; return output;
        }
        catch { output.Dispose(); throw; }
    }
    private static void Copy(Stream source, Stream destination, long count, byte[] buffer, Crc32? crc, CancellationToken token)
    {
        while (count > 0)
        {
            token.ThrowIfCancellationRequested();
            var take = (int)Math.Min(count, buffer.Length); source.ReadExactly(buffer.AsSpan(0, take));
            destination.Write(buffer, 0, take); crc?.Update(new ArraySegment<byte>(buffer, 0, take)); count -= take;
        }
    }
    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        var bytes = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(bytes, data.Length); output.Write(bytes);
        var kind = Encoding.ASCII.GetBytes(type); output.Write(kind); output.Write(data);
        var crc = new Crc32(); crc.Update(kind); crc.Update(data);
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)crc.Value); output.Write(bytes);
    }
    private static int ReadInt(byte[] bytes, int offset) => BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset, 4));
    private static InvalidDataException Invalid() => new("动图数据无法解析。");
    public void Dispose() { canvas?.Dispose(); previous?.Dispose(); canvasBudget?.Dispose(); canvasBudget = null; }
}
