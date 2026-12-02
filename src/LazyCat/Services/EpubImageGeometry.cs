using System.Globalization;
using System.Xml.Linq;
using LazyCat.Core;
using SkiaSharp;

namespace LazyCat.Services;

public sealed partial class EpubDocument
{
    // Header inspection only: no pixel allocation, full-image read or whole-book scan.
    internal async Task<byte[]> PrepareWebMarkupAsync(byte[] bytes,string path,CancellationToken token)
    {
        using var slot=await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.WebResource,token).ConfigureAwait(false);
        return await Task.Run(()=>PrepareWebMarkup(bytes,path,token),token).ConfigureAwait(false);
    }
    private byte[] PrepareWebMarkup(byte[] bytes,string path,CancellationToken token)
    {
        var chapter=IndexOf(path);
        var layout=PresentationAt(chapter).Layout;
        using var zip = OpenResourcePackage();
        using var headerBudget=ResourceBudget.Shared.Reserve("epub-image-header",192*1024);
        var header=new byte[64*1024];var inspected=0;
        (int Width,int Height)? Geometry(string href)
        {
            token.ThrowIfCancellationRequested();
            if(++inspected>512)return null;
            try
            {
                var resource=ResolveReadingTarget(Resolve(path,href)).Split('#')[0];
                var entry=zip.GetEntry(resource);if(entry is null)return null;
                using var input=entry.Open();var length=0;
                while(length<header.Length){var read=input.Read(header,length,header.Length-length);if(read==0)break;length+=read;token.ThrowIfCancellationRequested();}
                if(System.IO.Path.GetExtension(resource).Equals(".svg",StringComparison.OrdinalIgnoreCase))
                {
                    if(entry.Length>header.Length)return null;
                    using var xmlBudget=ResourceBudget.Shared.Reserve("epub-image-header-xml",checked(length*12L+32768));
                    var root=ParseWebXml(header[..length]).Root;
                    var viewBox=((string?)root?.Attribute("viewBox")??"").Split(new[]{' ',','},StringSplitOptions.RemoveEmptyEntries);
                    if(viewBox.Length==4&&double.TryParse(viewBox[2],NumberStyles.Float,CultureInfo.InvariantCulture,out var w)&&double.TryParse(viewBox[3],NumberStyles.Float,CultureInfo.InvariantCulture,out var h)&&w>0&&h>0&&w<=100000&&h<=100000)return((int)w,(int)h);
                    if(double.TryParse((string?)root?.Attribute("width"),NumberStyles.Float,CultureInfo.InvariantCulture,out w)&&double.TryParse((string?)root?.Attribute("height"),NumberStyles.Float,CultureInfo.InvariantCulture,out h)&&w>0&&h>0&&w<=100000&&h<=100000)return((int)w,(int)h);
                    return null;
                }
                using var data=SKData.CreateCopy(header.AsSpan(0,length));
                using var codec=SKCodec.Create(data);
                if(codec is not {Info.Width:>0,Info.Height:>0})return null;
                var rotated=codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
                return rotated?(codec.Info.Height,codec.Info.Width):(codec.Info.Width,codec.Info.Height);
            }
            catch(Exception error)when(error is IOException or InvalidDataException or System.Xml.XmlException or UriFormatException){return null;}
        }
        // SVG image subresources have no reader bridge to reveal their root.
        // Only SVG documents used as reading chapters participate in the cloak.
        var result=EpubResourceServer.Sanitize(bytes,ResourceRole(path),layout,Geometry,Spine.Contains(path));
        if(SourceVersion.Capture(Path)!=new SourceVersion(true,SourceLength,SourceModifiedUtc))throw new IOException("EPUB 来源已变化，请刷新后重开。");
        return result;
    }
}
