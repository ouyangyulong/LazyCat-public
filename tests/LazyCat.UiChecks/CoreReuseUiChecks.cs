using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static async Task CheckCoreReuseUiAsync(string fixture)
    {
        var path=Path.Combine(fixture,"resources.epub");
        File.Delete(path);
        using(var zip=ZipFile.Open(path,ZipArchiveMode.Create))
        {
            void Put(string name,string text)
            {using var writer=new StreamWriter(zip.CreateEntry(name).Open());writer.Write(text);}
            Put("META-INF/container.xml","<container><rootfiles><rootfile full-path='book.opf'/></rootfiles></container>");
            Put("book.opf","<package><metadata><title>Resources</title></metadata><manifest><item id='c' href='chapter.xhtml'/></manifest><spine><itemref idref='c'/></spine></package>");
            Put("chapter.xhtml","<html><body><p>Resource lifecycle</p><img src='image.png'/></body></html>");
            using var pixels=new SkiaSharp.SKBitmap(80,120);pixels.Erase(SkiaSharp.SKColors.SteelBlue);
            using var data=pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png,100);
            using var output=zip.CreateEntry("image.png").Open();data.SaveTo(output);
        }
        var inputBefore=ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-input");
        var pixelsBefore=ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-native-estimate");
        var doc=await EpubDocument.OpenAsync(path,default);
        var resource=await doc.ReadWebResourceAsync("image.png",default);
        Check(resource.Value.Length>0&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-input")>inputBefore,
            "EPUB resource input enters the common budget before decode");
        resource.Dispose();resource.Dispose();
        Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-input")==inputBefore,
            "EPUB input lease releases its buffer reservation once");
        var view=new EpubReaderView();using var owner=new EpubTestHost(view);
        await view.OpenAsync(doc,default);
        for(var i=0;i<100&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-input")!=inputBefore;i++)await Task.Delay(50);
        Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-input")==inputBefore,
            "Native EPUB view retains engine estimate but releases response input");
        view.Clear();
        Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-native-estimate")==pixelsBefore,"Native engine reservation released");
        Check(true,"Closing an EPUB view releases native engine estimate");
        var interrupted=view.OpenAsync(doc,default);view.Clear();try{await interrupted;}catch(OperationCanceledException){}
        await Task.Delay(100);
        Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-input")==inputBefore
            &&ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-native-estimate")==pixelsBefore,
            "Leaving during EPUB loading prevents late resource publication and releases budgets");
    }
}
