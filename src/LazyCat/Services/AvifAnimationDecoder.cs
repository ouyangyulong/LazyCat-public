using System.Buffers.Binary;
using Avalonia;
using Avalonia.Media.Imaging;
using LazyCat.Core;
using ImageMagick;

namespace LazyCat.Services;

// AVIF tracks contain full frames. Keep timing metadata, decode one requested frame.
internal sealed class AvifAnimationDecoder : IAnimationDecoder
{
    private readonly Stream stream;
    private readonly TimeSpan[] delays;
    public int FrameCount => delays.Length;
    public long Plays { get; }
    public ReadingImageSize OriginalSize { get; }
    public static bool IsAvif(Stream stream)
    {
        var position = stream.Position;
        try
        {
            Span<byte> header = stackalloc byte[16];
            if (stream.ReadAtLeast(header, 16, false) != 16 || !header.Slice(4, 4).SequenceEqual("ftyp"u8)) return false;
            var length = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (length < 16 || length > stream.Length) return false;
            if (header.Slice(8, 4).SequenceEqual("avif"u8) || header.Slice(8, 4).SequenceEqual("avis"u8)) return true;
            Span<byte> brand = stackalloc byte[4];
            while (stream.Position + 4 <= position + length)
            {
                stream.ReadExactly(brand);
                if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8)) return true;
            }
            return false;
        }
        finally { stream.Position = position; }
    }
    public AvifAnimationDecoder(Stream stream, bool archiveMember, CancellationToken token)
    {
        this.stream = stream;
        using var metadata = new MagickImageCollection();
        metadata.Ping(stream, new MagickReadSettings { Format = MagickFormat.Avif });
        token.ThrowIfCancellationRequested();
        if (metadata.Count == 0) throw new InvalidDataException("动图数据无法解析。");
        var first = metadata[0];
        if (first.Width == 0 || first.Height == 0 || first.Width > int.MaxValue || first.Height > int.MaxValue) throw new InvalidDataException("图片尺寸无效。");
        OriginalSize = new((int)first.Width, (int)first.Height);
        if (archiveMember && metadata.Any(frame => (long)frame.Width * frame.Height > 100000000))
            throw new NotSupportedException("包内图片超过一亿像素。");
        Plays = first.AnimationIterations;
        delays = metadata.Select(frame => TimeSpan.FromMilliseconds(frame.AnimationDelay == 0 ? 100
            : Math.Max(10, 1000d * frame.AnimationDelay / Math.Max(1, frame.AnimationTicksPerSecond)))).ToArray();
    }
    public TimeSpan Duration(int index) => delays[index];
    public Bitmap DecodeFrame(int index, PixelSize target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        stream.Position = 0;
        using var frame = new MagickImage();
        using var reservation = LazyCat.Core.ResourceBudget.Shared.Reserve("avif-frame", checked((long)OriginalSize.Width * OriginalSize.Height * 12));
        frame.Progress += (_, args) => args.Cancel = token.IsCancellationRequested;
        try
        {
            frame.Read(stream, new MagickReadSettings { Format = MagickFormat.Avif, FrameIndex = (uint)index, FrameCount = 1 });
            token.ThrowIfCancellationRequested();
            frame.AutoOrient();
            return ExtendedImageDecoder.Copy(frame, target, token);
        }
        catch (MagickResourceLimitErrorException error)
        { token.ThrowIfCancellationRequested(); throw new OutOfMemoryException("图片解码内存不足。", error); }
        catch (MagickException error)
        { token.ThrowIfCancellationRequested(); throw new InvalidDataException("动图帧无法解析。", error); }
    }
    public void Dispose() { }
}
