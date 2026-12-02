namespace LazyCat.Core;

public readonly record struct ReadingPaperGeometry(double Width,double Height,double LeafWidth,double Gap);

// Logical reading area and pixel conversion only. Does not own controls, page
// counters, image transforms or text size; adapters choose their own insets/gaps.
public readonly record struct ReadingViewportGeometry(double Width,double Height,double PixelScale=1)
{
    private static double Extent(double value)=>double.IsFinite(value)?Math.Max(1,value):1;
    public double LogicalWidth=>Extent(Width);
    public double LogicalHeight=>Extent(Height);
    public double Scale=>double.IsFinite(PixelScale)&&PixelScale>0?PixelScale:1;
    public ReadingViewportGeometry Inset(double horizontal,double vertical)=>
        new(Extent(LogicalWidth-horizontal),Extent(LogicalHeight-vertical),Scale);
    public ReadingPaperGeometry FitPaper(ReadingImageSize paper,bool wide,double gap=0,bool snap=false)
    {
        gap=wide&&double.IsFinite(gap)?Math.Max(0,gap):0;
        var layout=ReadingZoom.Calculate(ReadingZoomMode.FitWindow,paper,wide?paper:default,LogicalWidth,LogicalHeight,gap:gap);
        var height=snap?Math.Floor(layout.Height):Math.Max(1,layout.Height);
        var leaf=snap?Math.Floor(layout.FirstWidth):height*paper.Aspect;
        // Keep the text adapter's original whole-spread arithmetic: a subpixel
        // rounding change at a line-break boundary can alter a byte anchor.
        var width=snap?leaf*(wide?2:1):paper.Aspect==0?0:height*((double)paper.Width*(wide?2:1)/paper.Height);
        return new(width+gap,height,leaf,gap);
    }
    public int PixelWidth=>BucketPixels(LogicalWidth*Scale);
    public int PixelHeight=>BucketPixels(LogicalHeight*Scale);
    public static int BucketPixels(double pixels)=>double.IsNaN(pixels)||pixels<=0?64:pixels>=8192?8192:
        Math.Clamp((int)Math.Ceiling(Math.Max(1,pixels)/64)*64,64,8192);
}
