using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;
using SkiaSharp;

namespace LazyCat.Services;

internal static class StreamImageDecoder
{
    public static Bitmap Decode(Stream stream, bool archiveMember, PageDecodeSize size, CancellationToken token,
        out ReadingImageSize originalSize, int thumbnailSide = 0, string? name = null)
    {
        try { return DecodeCore(stream, archiveMember, size, token, out originalSize, thumbnailSide, name); }
        catch (Exception error) when (error is OutOfMemoryException or ResourceLimitException && thumbnailSide == 0 && stream.CanSeek
            && (size.Original || size.Width > 1024 || size.Height > 1024))
        {
            // Retry one smaller display raster, without weakening source validation or making a retry loop.
            token.ThrowIfCancellationRequested();
            stream.Position = 0;
            return DecodeCore(stream, archiveMember, new(1024, 1024), token, out originalSize, thumbnailSide, name);
        }
    }

    private static Bitmap DecodeCore(Stream stream, bool archiveMember, PageDecodeSize size, CancellationToken token,
        out ReadingImageSize originalSize, int thumbnailSide, string? name)
    {
        if (ApngAnimationDecoder.IsAnimated(stream, token))
        {
            using var animation = new ApngAnimationDecoder(stream, archiveMember, token);
            originalSize = animation.OriginalSize;
            var first = animation.DecodeFrame(0, AnimationPixels.Target(originalSize, size, thumbnailSide), token);
            if (thumbnailSide == 0 && animation.FrameCount > 1) AnimatedImageInfo.Register(first);
            return first;
        }
        if (MacImageSourceDecoder.TryDecode(stream, archiveMember, size, thumbnailSide, token, out var native, out originalSize))
            return native!;
        using var input = new SkiaImageInput(stream, token);
        var codec = input.Codec;
        if (codec is null)
        {
            input.Dispose();
            stream.Position = 0;
            if (ExtendedImageDecoder.CanDecode(name))
                return ExtendedImageDecoder.Decode(stream, name!, archiveMember, size, token, out originalSize, thumbnailSide);
            if (Path.GetExtension(name)?.ToLowerInvariant() is ".jxr" or ".wdp" or ".hdp")
            {
                if (OperatingSystem.IsWindows())
                    return WindowsImageDecoder.Decode(stream, archiveMember, size, token, out originalSize, thumbnailSide);
                if (OperatingSystem.IsMacOS())
                    return MacJpegXrDecoder.Decode(stream, archiveMember, size, token, out originalSize, thumbnailSide);
                throw new NotSupportedException("当前平台尚未提供 JPEG XR 解码组件。");
            }
            throw new InvalidDataException("图片无法识别。");
        }
        var info = codec.Info;
        var origin = codec.EncodedOrigin;
        var swapAxes = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        originalSize = swapAxes ? new(info.Height, info.Width) : new(info.Width, info.Height);
        if (archiveMember && (long)info.Width * info.Height > 100000000 && codec.EncodedFormat != SKEncodedImageFormat.Jpeg)
            throw new ContentReadLimitException($"图片尺寸 {info.Width} × {info.Height}，超过当前包内图片一亿像素的读取限制。");
        var scale = thumbnailSide > 0 ? Math.Min(1, (double)thumbnailSide / Math.Max(info.Width, info.Height))
            : size.Original ? 1 : Math.Min(1, Math.Min((double)size.Width / originalSize.Width, (double)size.Height / originalSize.Height));
        var width = Math.Max(1, (int)(info.Width * scale));
        var height = Math.Max(1, (int)(info.Height * scale));
        // Preview only needs frame zero; animation discovery belongs to reading.
        var animated = thumbnailSide == 0 && codec.EncodedFormat is SKEncodedImageFormat.Gif or SKEncodedImageFormat.Webp && codec.FrameCount > 1;
        input.ThrowIfFailed();
        // For tiny encoded sources the public raw-pixel handoff can cost much more
        // than the original encoded handoff. Bound that exception to 2 MiB so a
        // multi-megabyte image can never recreate the old full-file pool pressure.
        if (codec.EncodedFormat != SKEncodedImageFormat.Webp
            && (codec.EncodedFormat != SKEncodedImageFormat.Jpeg || (long)info.Width * info.Height <= 100000000) && origin == SKEncodedOrigin.TopLeft && stream.CanSeek && stream.Length <= 2L * 1024 * 1024
            && (long)width * height * 4 > stream.Length * 4)
        {
            input.Dispose();
            stream.Position = 0;
            using var guarded = new GuardedEncodedStream(stream, token);
            using var allocation = ResourceBudget.Shared.Reserve("image-decode", checked((long)width * height * 8));
            Bitmap? result = null;
            try
            {
                result = scale == 1 ? new Bitmap(guarded) : Bitmap.DecodeToWidth(guarded, width);
                guarded.ThrowIfFailed();
                if (animated) AnimatedImageInfo.Register(result);
                return result;
            }
            catch (ArgumentException ex)
            { result?.Dispose(); guarded.ThrowIfFailed(); throw new InvalidDataException("图片数据无法解码。", ex); }
            catch { result?.Dispose(); guarded.ThrowIfFailed(); throw; }
        }
        var desired = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        // JPEG supports native fractional decoding. Round upward so a larger
        // requested display is never manufactured by enlarging a smaller raster.
        var decodeScale = codec.EncodedFormat == SKEncodedImageFormat.Jpeg ? Math.Ceiling(scale * 8) / 8 : scale;
        var supported = codec.GetScaledDimensions((float)decodeScale);
        var nearest = new SKImageInfo(supported.Width, supported.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        token.ThrowIfCancellationRequested();
        using var decodeBudget = ResourceBudget.Shared.Reserve("image-decode",
            checked((long)supported.Width * supported.Height * 4 + (long)width * height * 12));
        using var decoded = new SKBitmap(nearest);
        if (decoded.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException();
        Check(codec.GetPixels(nearest, decoded.GetPixels(), decoded.RowBytes, SKCodecOptions.Default), input);
        token.ThrowIfCancellationRequested();
        using var resized = supported.Width == width && supported.Height == height
            ? null : decoded.Resize(desired, SKFilterQuality.High)
                ?? throw new InvalidDataException("图片缩放失败。");
        using var oriented = origin == SKEncodedOrigin.TopLeft ? null : Orient(resized ?? decoded, origin, swapAxes);
        var pixels = oriented ?? resized ?? decoded;
        // Return the same immutable Avalonia bitmap type as before. A mutable bitmap can
        // retain additional rendering snapshots even though we never change it again.
        if (resized is not null) decoded.Dispose();
        var bitmap = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels.GetPixels(),
            new PixelSize(pixels.Width, pixels.Height), new Vector(96, 96), pixels.RowBytes);
        try
        {
            input.ThrowIfFailed();
            if (animated) AnimatedImageInfo.Register(bitmap);
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    internal static SKBitmap Orient(SKBitmap pixels, SKEncodedOrigin origin, bool swapAxes)
    {
        var w = pixels.Width; var h = pixels.Height;
        var result = new SKBitmap(swapAxes ? h : w, swapAxes ? w : h, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            if (result.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException();
            using var canvas = new SKCanvas(result);
            var matrix = origin switch
            {
                SKEncodedOrigin.TopRight => new SKMatrix { ScaleX = -1, ScaleY = 1, TransX = w, Persp2 = 1 },
                SKEncodedOrigin.BottomRight => new SKMatrix { ScaleX = -1, ScaleY = -1, TransX = w, TransY = h, Persp2 = 1 },
                SKEncodedOrigin.BottomLeft => new SKMatrix { ScaleX = 1, ScaleY = -1, TransY = h, Persp2 = 1 },
                SKEncodedOrigin.LeftTop => new SKMatrix { SkewX = 1, SkewY = 1, Persp2 = 1 },
                SKEncodedOrigin.RightTop => new SKMatrix { SkewX = -1, SkewY = 1, TransX = h, Persp2 = 1 },
                SKEncodedOrigin.RightBottom => new SKMatrix { SkewX = -1, SkewY = -1, TransX = h, TransY = w, Persp2 = 1 },
                SKEncodedOrigin.LeftBottom => new SKMatrix { SkewX = 1, SkewY = -1, TransY = w, Persp2 = 1 },
                _ => SKMatrix.CreateIdentity()
            };
            canvas.SetMatrix(matrix);
            canvas.DrawBitmap(pixels, 0, 0);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private static void Check(SKCodecResult result, SkiaImageInput input)
    {
        input.ThrowIfFailed();
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            throw new InvalidDataException("图片数据无法解码。");
    }

    // The small-source compatibility path still crosses native callbacks; capture
    // I/O/cancellation here and rethrow only after the native operation returns.
    private sealed class GuardedEncodedStream(Stream source, CancellationToken token) : Stream
    {
        private readonly long length = Math.Min(source.Length, 2L * 1024 * 1024);
        private System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure;
        public void ThrowIfFailed() { failure?.Throw(); token.ThrowIfCancellationRequested(); }
        private T Guard<T>(Func<T> action, T fallback)
        {
            if (failure is not null) return fallback;
            try { token.ThrowIfCancellationRequested(); return action(); }
            catch (Exception ex) { failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); return fallback; }
        }
        public override bool CanRead => true;
        public override bool CanSeek => source.CanSeek;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position
        {
            get => Guard(() => source.Position, 0L);
            set => Guard(() => { source.Position = value; return true; }, false);
        }
        public override int Read(byte[] buffer, int offset, int count) => Guard(() =>
            source.Read(buffer, offset, (int)Math.Min(count, Math.Max(0, length - source.Position))), 0);
        public override long Seek(long offset, SeekOrigin origin) => Guard(() => source.Seek(offset, origin), 0L);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
