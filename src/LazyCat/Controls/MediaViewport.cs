using Avalonia;

namespace LazyCat.Controls;

internal static class MediaViewport
{
    internal static PixelRect FitPixels(Size source, PixelSize available, bool enlarge)
    {
        if (source.Width <= 0 || source.Height <= 0 || available.Width <= 0 || available.Height <= 0) return default;
        var scale = Math.Min(available.Width / source.Width, available.Height / source.Height);
        if (!enlarge) scale = Math.Min(1, scale);
        var width = Math.Clamp((int)Math.Round(source.Width * scale), 1, available.Width);
        var height = Math.Clamp((int)Math.Round(source.Height * scale), 1, available.Height);
        return new((available.Width - width) / 2, (available.Height - height) / 2, width, height);
    }
}
