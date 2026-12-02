using System.Reflection;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task WebSpreadChecks(MainWindow window, EpubReaderView view, string sample)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var backdrop = Color.Parse("#334455");
        view.Background = new SolidColorBrush(backdrop);
        window.Activate();
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [sample])!;
        await view.SetWideAsync(true);
        bool HasTwoLeaves() => view.GetVisualDescendants().OfType<NativeWebView>()
            .Any(web => web.Name == "EpubSecondary" && web.Bounds is { Width: > 0, Height: > 0 });
        await WaitForStripAsync(() => Task.FromResult(HasTwoLeaves()), "two independent leaves");
        var leaves = view.GetVisualDescendants().OfType<NativeWebView>()
            .Where(web => web.Name is "EpubPrimary" or "EpubSecondary").ToArray();
        Program.Check(view.DisplayPages == 2 && leaves.Length == 2 &&
            leaves.All(web => web.Bounds.Width < web.Bounds.Height), "The spread uses two portrait native WebViews");

        var gutter = view.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "EpubPaperGutter");
        Program.Check(gutter.Bounds.Width == 8 && gutter.Background is ISolidColorBrush brush && brush.Color == backdrop,
            "The eight-pixel gap shows the reading backdrop");

        var capture = (Task<ResourceLease<WebPageSnapshot>>)typeof(EpubReaderView)
            .GetMethod("CaptureLeavesAsync", flags)!.Invoke(view, [CancellationToken.None])!;
        using var snapshot = await capture.WaitAsync(TimeSpan.FromSeconds(15));
        using var bytes = new MemoryStream();
        snapshot.Value.Image.Save(bytes);
        using var pixels = SkiaSharp.SKBitmap.Decode(bytes.ToArray());
        var center = pixels.GetPixel(pixels.Width / 2, pixels.Height / 2);
        Program.Check(center.Red == backdrop.R && center.Green == backdrop.G && center.Blue == backdrop.B,
            "The native turn snapshot carries the visible paper gap");

        var overlay = view.GetVisualDescendants().OfType<PageTurnOverlay>().Single();
        var initial = (view.ChapterIndex, view.PageIndex);
        var turn = view.TurnAsync(1);
        await WaitForStripAsync(() => Task.FromResult(overlay.IsVisible && overlay.CurrentRight.HasValue),
            "the animation turns two independent paper regions");
        Program.Check(overlay.PageBackground is ISolidColorBrush turnBrush && turnBrush.Color == backdrop,
            "The shared turn uses the same reading backdrop");
        await turn.WaitAsync(TimeSpan.FromSeconds(18));
        Program.Check(initial != (view.ChapterIndex, view.PageIndex), "The turn advances to the next spread");
    }
}
