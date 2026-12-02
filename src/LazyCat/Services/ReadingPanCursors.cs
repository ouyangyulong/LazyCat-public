using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace LazyCat.Services;

// Code-drawn grab/grabbing cursors; StandardCursorType.Hand is a pointing finger.
public sealed class ReadingPanCursors : IDisposable
{
    public Bitmap OpenImage { get; } = Draw(false);
    public Bitmap ClosedImage { get; } = Draw(true);
    public Cursor Open { get; }
    public Cursor Closed { get; }
    public ReadingPanCursors()
    {
        Open = new Cursor(OpenImage, new PixelPoint(16, 18));
        Closed = new Cursor(ClosedImage, new PixelPoint(16, 18));
    }
    private static Bitmap Draw(bool closed)
    {
        using var pixels = new SKBitmap(new SKImageInfo(32, 32, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(pixels); canvas.Clear(SKColors.Transparent);
        using var outline = SKPath.ParseSvgPathData(closed
            ? "M9 28 L6 23 L4 16 C3 13 5 12 7 14 L9 17 L9 10 C9 7 13 7 13 10 L13 8 C13 5 17 5 17 8 L17 9 C18 6 21 7 21 10 L21 11 C22 9 25 10 25 13 L25 21 C25 25 23 27 22 29 L10 29 Z"
            : "M10 28 C8 26 7 23 5 21 L2 17 C1 15 3 13 5 15 L9 18 L7 8 C6.5 5 10 4 11 7 L13 14 L12 4 C12 1 15 1 16 4 L17 13 L18 4 C18 1 21 2 21 5 L21 14 L23 8 C24 5 27 6 26 9 L25 21 C25 25 23 27 22 29 L10 29 Z");
        using var fill = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var stroke = new SKPaint { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.2f, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
        canvas.DrawPath(outline, fill); canvas.DrawPath(outline, stroke);
        if (closed)
        {
            canvas.DrawLine(13, 11, 13, 16, stroke); canvas.DrawLine(17, 10, 17, 15, stroke);
            canvas.DrawLine(21, 12, 21, 16, stroke); canvas.DrawLine(9, 18, 14, 20, stroke);
        }
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels.GetPixels(), new PixelSize(32, 32), new Vector(96, 96), pixels.RowBytes);
    }
    public void Dispose() { Open.Dispose(); Closed.Dispose(); OpenImage.Dispose(); ClosedImage.Dispose(); }
}
