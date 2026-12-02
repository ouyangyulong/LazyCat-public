using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;
using ImageMagick;

namespace LazyCat.Services;

internal static class ExtendedImageDecoder
{
    // Fixed formats prevent a renamed document from invoking unrelated ImageMagick readers/delegates.
    private static MagickFormat Format(string? name) => Path.GetExtension(name)?.ToLowerInvariant() switch
    {
        ".avif" or ".avifs" => MagickFormat.Avif,
        ".heic" or ".heif" => MagickFormat.Heic,
        ".tif" or ".tiff" => MagickFormat.Tiff,
        ".ico" => MagickFormat.Ico,
        _ => MagickFormat.Unknown
    };
    public static bool CanDecode(string? name) => Format(name) != MagickFormat.Unknown;

    static ExtendedImageDecoder()
    {
        // Pixel caches stay in memory; don't create disk caches for local/archive content.
        ResourceLimits.Disk = 0;
        ResourceLimits.Thread = 1;
    }

    public static unsafe Bitmap Decode(Stream stream, string name, bool archiveMember, PageDecodeSize size,
        CancellationToken token, out ReadingImageSize originalSize, int thumbnailSide)
    {
        token.ThrowIfCancellationRequested();
        var settings = new MagickReadSettings { Format = Format(name), FrameIndex = 0, FrameCount = 1 };
        using var image = new MagickImage();
        image.Progress += (_, args) => args.Cancel = token.IsCancellationRequested;
        try
        {
            image.Ping(stream, settings);
            token.ThrowIfCancellationRequested();
            if (image.Width == 0 || image.Height == 0 || image.Width > int.MaxValue || image.Height > int.MaxValue)
                throw new InvalidDataException("图片尺寸无效。");
            if (archiveMember && (long)image.Width * image.Height > 100000000)
                throw new NotSupportedException($"图片尺寸 {image.Width} × {image.Height}，超过当前包内图片一亿像素的读取限制。");
            stream.Position = 0;
            using var nativeBudget = ResourceBudget.Shared.Reserve("native-image", checked((long)image.Width * image.Height * 12));
            image.Read(stream, settings);
            token.ThrowIfCancellationRequested();
            image.AutoOrient();
            originalSize = new((int)image.Width, (int)image.Height);
            var animated = false;
            if (thumbnailSide == 0 && Format(name) == MagickFormat.Avif)
            {
                stream.Position = 0;
                using var metadata = new MagickImageCollection();
                metadata.Ping(stream, new MagickReadSettings { Format = MagickFormat.Avif });
                animated = metadata.Count > 1 && metadata.Any(frame => frame.AnimationDelay > 0);
            }
            var bitmap = Copy(image, AnimationPixels.Target(originalSize, size, thumbnailSide), token);
            if (animated) AnimatedImageInfo.Register(bitmap);
            return bitmap;
        }
        catch (MagickResourceLimitErrorException error)
        { token.ThrowIfCancellationRequested(); throw new OutOfMemoryException("图片解码内存不足。", error); }
        catch (MagickException error)
        { token.ThrowIfCancellationRequested(); throw new InvalidDataException("图片数据无法解码。", error); }
    }

    internal static unsafe Bitmap Copy(MagickImage image, PixelSize target, CancellationToken token)
    {
        if (image.Width != target.Width || image.Height != target.Height)
            image.Resize((uint)target.Width, (uint)target.Height);
        token.ThrowIfCancellationRequested();
        image.ColorSpace = ColorSpace.sRGB;
        using var pixels = image.GetPixels();
        var bytes = pixels.ToByteArray(PixelMapping.BGRA) ?? throw new InvalidDataException("图片数据无法解码。");
        fixed (byte* pointer = bytes)
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Unpremul, (nint)pointer,
                new PixelSize((int)image.Width, (int)image.Height), new Vector(96, 96), checked((int)image.Width * 4));
    }
}
