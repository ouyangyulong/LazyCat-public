using Avalonia;
using Avalonia.Media;

namespace LazyCat.Services;

// Borrows the decoded image. Display transforms add no pixel copy and never own the source.
public sealed class RotatedPageImage(IImage source, int angle, bool flipHorizontal = false, bool flipVertical = false) : IImage
{
    public Size Size => angle is 90 or 270 ? new(source.Size.Height, source.Size.Width) : source.Size;

    public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
    {
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0) return;
        var rotation = angle switch
        {
            90 => new Matrix(0, 1, -1, 0, source.Size.Height, 0),
            180 => new Matrix(-1, 0, 0, -1, source.Size.Width, source.Size.Height),
            270 => new Matrix(0, -1, 1, 0, 0, source.Size.Width),
            _ => Matrix.Identity
        };
        var scaleX = destRect.Width / sourceRect.Width;
        var scaleY = destRect.Height / sourceRect.Height;
        var reflection = new Matrix(flipHorizontal ? -1 : 1, 0, 0, flipVertical ? -1 : 1,
            flipHorizontal ? Size.Width : 0, flipVertical ? Size.Height : 0);
        var placement = new Matrix(scaleX, 0, 0, scaleY,
            destRect.X - sourceRect.X * scaleX, destRect.Y - sourceRect.Y * scaleY);
        using var clip = context.PushClip(destRect);
        using var transform = context.PushTransform(rotation * reflection * placement);
        context.DrawImage(source, new Rect(source.Size), new Rect(source.Size));
    }
}
