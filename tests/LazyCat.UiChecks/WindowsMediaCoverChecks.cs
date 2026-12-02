using Avalonia;
using Avalonia.Threading;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;
using SkiaSharp;

internal static partial class Program
{
    private static void CheckWindowsMediaCovers(string folder)
    {
        AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();AvaloniaSynchronizationContext.InstallIfNeeded();
        using var pixels=new SKBitmap(120,80);pixels.Erase(SKColors.CornflowerBlue);
        using var jpeg=pixels.Encode(SKEncodedImageFormat.Jpeg,95);
        var path=Path.Combine(folder,"封面 video.mov");File.WriteAllBytes(path,MakeThumbnailMovie(jpeg.ToArray()));
        var broken=Path.Combine(folder,"broken.mp3");File.WriteAllText(broken,"not audio");
        var provider=new WindowsMediaThumbnailProvider();
        var location=ContentLocation.Local(path);
        Check(provider.Supports(location)&&provider.Supports(ContentLocation.Local(broken))&&!provider.Supports(ContentLocation.Local(Path.Combine(folder,"book.epub"))),"Windows thumbnail routing accepts video and audio without taking over EPUB");
        var hash=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
        var service=new ThumbnailService(new ContentSources(),provider);
        var read=service.ReadAsync(new(location,Path.GetFileName(path),false,null),default,192);
        WaitUntil(()=>read.IsCompleted,30000);
        using(var cover=read.GetAwaiter().GetResult())Check(cover is not null&&Math.Max(cover.PixelSize.Width,cover.PixelSize.Height)<=192,"Native Shell video cover reaches the shared thumbnail pipeline at bounded size");
        var failure=service.ReadAsync(new(ContentLocation.Local(broken),"broken.mp3",false,null),default);
        WaitUntil(()=>failure.IsCompleted,30000);
        using(var cover=failure.GetAwaiter().GetResult())Check(cover is null,"Unsupported media returns no cover and permits the existing icon fallback");
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        try{provider.ReadAsync(location,192,cancelled.Token).GetAwaiter().GetResult();Check(false,"Cancellation expected");}
        catch(OperationCanceledException){Check(true,"Cancelled thumbnail work is not published");}
        Check(new FileEntry(new(location,"video.mov",false,null)).ShowMediaIndicator==false,"Unprobed media does not advertise playability merely from its extension");
        Check(hash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))),"System cover extraction leaves the source unchanged");
        Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("windows-media-thumbnail-input")==0,"Native thumbnail conversion releases its temporary budget");
    }
}
