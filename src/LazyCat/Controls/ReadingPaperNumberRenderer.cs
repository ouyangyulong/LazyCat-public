using Avalonia;
using Avalonia.Media;
using LazyCat.Core;
using System.Globalization;

namespace LazyCat.Controls;

// Native text consumers share the same labels and reserved area as web readers.
internal static class ReadingPaperNumberRenderer
{
    private static readonly IBrush lightInk=Brush.Parse(ReadingPageChrome.LightInk);
    private static readonly IBrush darkInk=Brush.Parse(ReadingPageChrome.DarkInk);
    public static void Draw(DrawingContext context,string label,Rect paper,double margin,bool outerLeft,bool dark)
    {
        var text=new FormattedText(label,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,Typeface.Default,
            ReadingPageChrome.FontSize,dark?darkInk:lightInk);
        var area=new Rect(paper.Left,paper.Bottom-margin,paper.Width,margin);
        if(text.Height>area.Height-2*ReadingPageChrome.Clearance||text.Width>paper.Width-2*margin)return;
        using var clip=context.PushClip(area);
        context.DrawText(text,new Point(outerLeft?paper.Left+margin:paper.Right-margin-text.Width,area.Top+(area.Height-text.Height)/2));
    }
}
