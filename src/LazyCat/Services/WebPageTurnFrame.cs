using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LazyCat.Core;

namespace LazyCat.Services;

// Own the native leaf leases; the drawing image only borrows their pixels.
// PageTurnSurface and the static underlay consume the existing IImage contract.
internal sealed class WebPageTurnFrame(IImage image,IReadOnlyList<IDisposable> owners,
    IReadOnlyList<(IImage Image,Rect Bounds)>? leaves=null,Size? logicalSize=null):IDisposable
{
    public IImage Image {get;}=image;
    public void Dispose(){foreach(var owner in owners)owner.Dispose();}
    public (IImage Image,Rect Region) Region(Rect bounds)
    {
        if(leaves is not null)
            foreach(var leaf in leaves)
                if(leaf.Bounds.Contains(bounds))return(leaf.Image,new(
                    (bounds.X-leaf.Bounds.X)/leaf.Bounds.Width*leaf.Image.Size.Width,
                    (bounds.Y-leaf.Bounds.Y)/leaf.Bounds.Height*leaf.Image.Size.Height,
                    bounds.Width/leaf.Bounds.Width*leaf.Image.Size.Width,bounds.Height/leaf.Bounds.Height*leaf.Image.Size.Height));
        var size=logicalSize??Image.Size;
        return(Image,new(bounds.X/size.Width*Image.Size.Width,bounds.Y/size.Height*Image.Size.Height,
            bounds.Width/size.Width*Image.Size.Width,bounds.Height/size.Height*Image.Size.Height));
    }

    public static async Task<ResourceLease<WebPageTurnFrame>> CaptureAsync(Size size,IReadOnlyList<(NativeWebView Web,Rect Bounds,Color Paper)> leaves,Color paper,CancellationToken token,
        (Rect Bounds, IBrush Brush)? gutter = null, Func<NativeWebView,bool>? fixedArtwork = null)
    {
        // Preserve the Mac capture/composite path in this Windows-only change.
        if(!OperatingSystem.IsWindows())
        {
            var frame=await MacWebSpreadSnapshot.CaptureAsync(size,leaves,paper,token,gutter);
            try{return ResourceLease<WebPageTurnFrame>.Create(()=>new(frame.Value.Image,[frame],logicalSize:size),value=>value.Dispose(),"turn-frame-layout",0);}
            catch{frame.Dispose();throw;}
        }
        var scale=Math.Min(2,2040/Math.Max(1,Math.Max(size.Width,size.Height)));
        var frames=new List<ResourceLease<WebPageSnapshot>>();
        try
        {
            // Parallel native capture is admitted only after reserving both input
            // buffers, with headroom for decoded leaves. Pressure keeps it serial.
            var reservations=new List<ResourceBudget.Reservation>();
            if(leaves.Count==2&&!ResourceBudget.Shared.UnderPressure)
            {
                var inputs=leaves.Select(leaf=>WindowsWebPageSnapshot.InputBytes(leaf.Web)).ToArray();
                var output=leaves.Sum(leaf=>(long)Math.Ceiling(leaf.Bounds.Width*scale)*
                    (long)Math.Ceiling(leaf.Bounds.Height*scale)*4+65536);
                if(ResourceBudget.Shared.Limit-ResourceBudget.Shared.Used>=inputs.Sum()+output+65536)
                    try{foreach(var bytes in inputs)reservations.Add(ResourceBudget.Shared.Reserve("webview2-capture-input",bytes));}
                    catch(ResourceLimitException){foreach(var input in reservations)input.Dispose();reservations.Clear();}
            }
            try
            {
                if(reservations.Count==leaves.Count&&leaves.Count==2)
                {
                    var pending=leaves.Select((leaf,i)=>WindowsWebPageSnapshot.CaptureTurnLeafAsync(leaf.Web,token,scale,
                        fixedArtwork?.Invoke(leaf.Web)==true,reservations[i])).ToArray();
                    try{frames.AddRange(await Task.WhenAll(pending));}
                    catch
                    {
                        // WhenAll waits for the real native producers, including
                        // callbacks that outlive cancellation. Reclaim successes.
                        foreach(var task in pending)if(task.IsCompletedSuccessfully)task.Result.Dispose();
                        throw;
                    }
                }
                else foreach(var leaf in leaves)frames.Add(await WindowsWebPageSnapshot.CaptureTurnLeafAsync(leaf.Web,token,scale,
                    fixedArtwork?.Invoke(leaf.Web)==true));
            }
            finally{foreach(var input in reservations)input.Dispose();}
            token.ThrowIfCancellationRequested();
            var result=WrapWindowsLeaves(size,paper,gutter,frames.Select((frame,i)=>
                ((IImage)frame.Value.Image,leaves[i].Bounds,(IDisposable)frame)).ToArray());
            frames.Clear();return result;
        }
        finally{foreach(var frame in frames)frame.Dispose();}
    }

    internal static ResourceLease<WebPageTurnFrame> WrapWindowsLeaves(Size size,Color paper,(Rect Bounds,IBrush Brush)? gutter,
        IReadOnlyList<(IImage Image,Rect Bounds,IDisposable Owner)> leaves)
    {
        var drawing=new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing{Brush=new SolidColorBrush(paper),Geometry=new RectangleGeometry(new Rect(size))});
        if(gutter is { } gap)drawing.Children.Add(new GeometryDrawing{Brush=gap.Brush,Geometry=new RectangleGeometry(gap.Bounds)});
        foreach(var leaf in leaves)drawing.Children.Add(new ImageDrawing{ImageSource=leaf.Image,Rect=leaf.Bounds});
        var regions=leaves.Select(leaf=>(leaf.Image,leaf.Bounds)).ToArray();
        var owners=leaves.Select(leaf=>leaf.Owner).ToArray();
        return ResourceLease<WebPageTurnFrame>.Create(()=>new(new DrawingImage(drawing),owners,regions,size),
            value=>value.Dispose(),"turn-frame-layout",65536);
    }
}
