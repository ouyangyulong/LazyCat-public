using LazyCat.Core;
using SkiaSharp;

namespace LazyCat.Services;

internal sealed class SkiaImageInput : IDisposable
{
    private readonly CancellationToken token;
    private readonly BoundedSkiaStream? callbacks;
    private readonly ResourceLease<SKData>? webpData;
    internal SKCodec? Codec { get; }

    internal SkiaImageInput(Stream stream, CancellationToken token)
    {
        this.token = token;
        token.ThrowIfCancellationRequested();
        try
        {
            if (IsWebp(stream))
            {
                // Skia's WebP stream factory expects a complete copy. A short
                // read during cancellation can crash before it returns to us.
                webpData = ReadWebpData(stream, token);
                Codec = SKCodec.Create(webpData.Value);
            }
            else
            {
                callbacks = new BoundedSkiaStream(stream, token);
                Codec = SKCodec.Create(callbacks);
            }
            ThrowIfFailed();
        }
        catch { Dispose(); throw; }
    }

    internal void ThrowIfFailed()
    {
        callbacks?.ThrowIfFailed();
        token.ThrowIfCancellationRequested();
    }

    private static bool IsWebp(Stream stream)
    {
        Span<byte> header = stackalloc byte[12];
        var position = stream.Position;
        try
        {
            return stream.ReadAtLeast(header, header.Length, false) == header.Length
                && header[..4].SequenceEqual("RIFF"u8) && header[8..].SequenceEqual("WEBP"u8);
        }
        finally { stream.Position = position; }
    }

    private static unsafe ResourceLease<SKData> ReadWebpData(Stream stream, CancellationToken token)
    {
        var length = stream.Length - stream.Position;
        if (length <= 0) throw new InvalidDataException("WebP 图片数据无效。");
        token.ThrowIfCancellationRequested();
        var data = ResourceLease<SKData>.Create(() => SKData.Create(length) ?? throw new OutOfMemoryException(),
            input => input.Dispose(), "webp-encoded-image", length);
        try
        {
            var destination = (byte*)data.Value.Data;
            for (long copied = 0; copied < length;)
            {
                token.ThrowIfCancellationRequested();
                var count = (int)Math.Min(64 * 1024, length - copied);
                var read = stream.Read(new Span<byte>(destination + copied, count));
                token.ThrowIfCancellationRequested();
                if (read == 0) throw new EndOfStreamException("WebP 图片数据不完整。");
                copied += read;
            }
            return data;
        }
        catch { data.Dispose(); throw; }
    }

    public void Dispose()
    {
        try { Codec?.Dispose(); }
        finally
        {
            callbacks?.Dispose();
            webpData?.Dispose();
        }
    }
}
