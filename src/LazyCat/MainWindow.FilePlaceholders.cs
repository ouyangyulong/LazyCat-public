using Avalonia.Media.Imaging;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private static ReadingZoomLayout LayoutReadingPages(Bitmap? first, Bitmap? second, ReadingZoomMode mode,
        double width, double height, double scale, double gap, double factor = 1, int rotation = 0, bool vacantLeaf = false)
    {
        var firstFixed = FilePlaceholderPages.IsPlaceholder(first);
        var secondFixed = FilePlaceholderPages.IsPlaceholder(second);
        var firstSize = firstFixed ? default : DecodedPageInfo.Size(first);
        var secondSize = secondFixed ? default : DecodedPageInfo.Size(second);
        if (rotation is 90 or 270) firstSize = new(firstSize.Height, firstSize.Width);
        if (vacantLeaf) secondSize = firstSize;
        var reserved = (firstFixed ? FilePlaceholderPages.Width : 0) + (secondFixed ? FilePlaceholderPages.Width : 0);
        var fittingWidth = Math.Max(1, width - reserved);
        if (firstSize.Aspect > 0 && secondSize.Aspect > 0)
        {
            // Equal-width page slots bind at the viewport center. The wider page
            // limits the common height; narrower pages keep their own aspect ratio.
            fittingWidth = gap + Math.Max(1, fittingWidth - gap)
                * (firstSize.Aspect + secondSize.Aspect) / (2 * Math.Max(firstSize.Aspect, secondSize.Aspect));
        }
        var layout = ReadingZoom.Calculate(mode, firstSize, secondSize, fittingWidth, height, scale, gap, factor);
        return new(firstFixed ? FilePlaceholderPages.Width : layout.FirstWidth, firstFixed ? FilePlaceholderPages.Height : layout.FirstHeight,
            secondFixed ? FilePlaceholderPages.Width : layout.SecondWidth, secondFixed ? FilePlaceholderPages.Height : layout.SecondHeight);
    }

    private static double ReadingSpreadWidth(ReadingZoomLayout layout, double gap, bool twoLeaves) =>
        (twoLeaves ? 2 * Math.Max(layout.FirstWidth, layout.SecondWidth) : layout.TotalWidth) + gap;
}
