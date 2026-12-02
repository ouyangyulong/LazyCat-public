using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;
using SkiaSharp;

namespace LazyCat.Services;

internal static class AnimatedImageInfo
{
    private sealed class Marker { public SourceVersion? SourceVersion { get; set; } }
    private static readonly ConditionalWeakTable<Bitmap, Marker> images = new();
    public static void Register(Bitmap image) => images.GetValue(image, _ => new());
    public static bool IsAnimated(Bitmap? image) => image is not null && images.TryGetValue(image, out _);
    public static void BindSource(Bitmap image, SourceVersion version)
    { if (images.TryGetValue(image, out var marker)) marker.SourceVersion = version; }
    public static SourceVersion? SourceVersion(Bitmap image) => images.TryGetValue(image, out var marker) ? marker.SourceVersion : null;
}

internal interface IAnimationDecoder : IDisposable
{
    int FrameCount { get; }
    long Plays { get; } // Zero means infinite; otherwise total plays, not repeats.
    ReadingImageSize OriginalSize { get; }
    TimeSpan Duration(int index);
    Bitmap DecodeFrame(int index, PixelSize target, CancellationToken token);
}

internal sealed class SkiaAnimationDecoder : IAnimationDecoder
{
    private readonly SkiaImageInput input;
    private readonly SKCodec codec;
    private readonly SKCodecFrameInfo[] frames;
    private SKBitmap? canvas;
    private IDisposable? canvasBudget;
    private int priorFrame = -1;
    public int FrameCount => frames.Length;
    public long Plays => codec.RepetitionCount < 0 ? 0 : (long)codec.RepetitionCount + 1;
    public ReadingImageSize OriginalSize => new(codec.Info.Width, codec.Info.Height);
    public SkiaAnimationDecoder(Stream stream, bool archiveMember, CancellationToken token)
    {
        input = new SkiaImageInput(stream, token);
        try
        {
            codec = input.Codec ?? throw new InvalidDataException("图片无法识别。");
            if (archiveMember && (long)codec.Info.Width * codec.Info.Height > 100000000)
                throw new NotSupportedException("包内图片超过一亿像素。");
            frames = codec.FrameInfo;
            input.ThrowIfFailed();
        }
        catch { input.Dispose(); throw; }
    }
    public TimeSpan Duration(int index) => TimeSpan.FromMilliseconds(frames[index].Duration <= 0 ? 100 : Math.Max(10, frames[index].Duration));
    public Bitmap DecodeFrame(int index, PixelSize target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Retain one compositing canvas. Passing -1 on every call replays all dependent
        // frames and makes an ordinary animation quadratic in its frame count.
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        canvasBudget ??= LazyCat.Core.ResourceBudget.Shared.Reserve("animation-canvas", checked((long)info.Width * info.Height * 4));
        canvas ??= new SKBitmap(info);
        if (canvas.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException();
        var required = frames[index].RequiredFrame;
        var previous = required >= 0 && priorFrame >= required && priorFrame < index ? priorFrame : -1;
        var result = codec.GetPixels(info, canvas.GetPixels(), canvas.RowBytes, new SKCodecOptions(index, previous));
        input.ThrowIfFailed();
        if (result != SKCodecResult.Success) throw new InvalidDataException("动图帧无法解析。");
        // A restore-previous frame cannot be used as a composited predecessor.
        // Skia reconstructs its dependency when necessary; loop/restart also resets.
        priorFrame = frames[index].DisposalMethod == SKCodecAnimationDisposalMethod.RestorePrevious ? -1 : index;
        token.ThrowIfCancellationRequested();
        return AnimationPixels.Copy(canvas, target);
    }
    public void Dispose() { canvas?.Dispose(); canvasBudget?.Dispose(); canvasBudget = null; input.Dispose(); }
}

internal static class AnimationPixels
{
    public static PixelSize Target(ReadingImageSize original, PageDecodeSize size, int thumbnailSide)
    {
        var scale = thumbnailSide > 0 ? Math.Min(1, (double)thumbnailSide / Math.Max(original.Width, original.Height))
            : size.Original ? 1 : Math.Min(1, Math.Min((double)size.Width / original.Width, (double)size.Height / original.Height));
        return new(Math.Max(1, (int)(original.Width * scale)), Math.Max(1, (int)(original.Height * scale)));
    }
    public static Bitmap Copy(SKBitmap source, PixelSize target)
    {
        using var scaled = source.Width == target.Width && source.Height == target.Height ? null
            : source.Resize(new SKImageInfo(target.Width, target.Height, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.High)
                ?? throw new InvalidDataException("动图缩放失败。");
        var pixels = scaled ?? source;
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels.GetPixels(), target, new Vector(96, 96), pixels.RowBytes);
    }
}
