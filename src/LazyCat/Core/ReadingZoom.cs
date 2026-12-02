namespace LazyCat.Core;

public enum ReadingZoomMode { FitHeight, FitWidth, FitWindow, ActualSize, Custom }
public readonly record struct ReadingImageSize(int Width, int Height)
{
    public double Aspect => Width > 0 && Height > 0 ? (double)Width / Height : 0;
}
public readonly record struct ReadingZoomLayout(double FirstWidth, double FirstHeight, double SecondWidth, double SecondHeight)
{
    public double TotalWidth => FirstWidth + SecondWidth;
    public double Height => Math.Max(FirstHeight, SecondHeight);
}

public static class ReadingZoom
{
    public static ReadingZoomLayout Calculate(ReadingZoomMode mode, ReadingImageSize first, ReadingImageSize second,
        double viewportWidth, double viewportHeight, double pixelScale = 1, double gap = 0, double factor = 1)
    {
        if (mode is ReadingZoomMode.ActualSize or ReadingZoomMode.Custom)
        {
            var dpi = double.IsFinite(pixelScale) && pixelScale > 0 ? pixelScale : 1;
            var scale = mode == ReadingZoomMode.Custom && double.IsFinite(factor) && factor > 0 ? factor : 1;
            return new(first.Width * scale / dpi, first.Height * scale / dpi, second.Width * scale / dpi, second.Height * scale / dpi);
        }
        var ratio = first.Aspect + second.Aspect;
        if (ratio == 0) return default;
        var widthHeight = Math.Max(1, viewportWidth - gap) / ratio;
        var height = mode switch
        {
            ReadingZoomMode.FitHeight => Math.Max(1, viewportHeight),
            ReadingZoomMode.FitWidth => widthHeight,
            _ => Math.Min(Math.Max(1, viewportHeight), widthHeight)
        };
        return new(first.Aspect * height, first.Aspect == 0 ? 0 : height,
            second.Aspect * height, second.Aspect == 0 ? 0 : height);
    }
}
