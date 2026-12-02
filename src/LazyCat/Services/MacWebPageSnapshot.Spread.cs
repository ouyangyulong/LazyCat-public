using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LazyCat.Core;

namespace LazyCat.Services;

public static class MacWebSpreadSnapshot
{
    // Animation-only composite. Both live portrait DOM views remain native text.
    public static async Task<ResourceLease<WebPageSnapshot>> CaptureAsync(Size size,IReadOnlyList<(NativeWebView Web,Rect Bounds,Color Paper)> leaves,Color paper,CancellationToken token,
        (Rect Bounds, IBrush Brush)? gutter = null)
    {
        if(leaves.Count==1&&leaves[0].Bounds.Size==size)return await MacWebPageSnapshot.CaptureAsync(leaves[0].Web,token,leaves[0].Paper);
        var scale=Math.Min(2,2040/Math.Max(1,Math.Max(size.Width,size.Height)));
        var pixels=PixelSize.FromSize(size,scale);var frames=new List<ResourceLease<WebPageSnapshot>>();
        try
        {
            foreach(var leaf in leaves)frames.Add(await MacWebPageSnapshot.CaptureAsync(leaf.Web,token,leaf.Paper,scale));
            token.ThrowIfCancellationRequested();
            return ResourceLease<WebPageSnapshot>.Create(()=>
            {
                var bitmap=new RenderTargetBitmap(pixels,new Vector(96,96));
                try
                {
                    using var context=bitmap.CreateDrawingContext();
                    using var transform=context.PushTransform(Matrix.CreateScale(pixels.Width/size.Width,pixels.Height/size.Height));
                    context.DrawRectangle(new SolidColorBrush(paper),null,new Rect(size));
                    if(gutter is { } gap)context.DrawRectangle(gap.Brush,null,gap.Bounds);
                    for(var i=0;i<frames.Count;i++)context.DrawImage(frames[i].Value.Image,new Rect(frames[i].Value.Image.Size),leaves[i].Bounds);
                    return new WebPageSnapshot{Image=bitmap};
                }
                catch{bitmap.Dispose();throw;}
            },frame=>frame.Dispose(),"turn-snapshot",checked((long)pixels.Width*pixels.Height*4+65536));
        }
        finally{foreach(var frame in frames)frame.Dispose();}
    }
}
