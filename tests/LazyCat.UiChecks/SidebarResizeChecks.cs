using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckSidebarReadingResize(string fixture)
    {
        var image = Path.Combine(fixture, "wide.png");
        using (var pixels = new SkiaSharp.SKBitmap(1600, 900))
        {
            using var canvas = new SkiaSharp.SKCanvas(pixels); canvas.Clear(SkiaSharp.SKColors.Wheat);
            using var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100); File.WriteAllBytes(image, encoded.ToArray());
        }
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumb.json")), locationProvider: () => [])
            { Width = 1200, Height = 850,ShowInTaskbar=false,Opacity=0,Position=new PixelPoint(-20000,-20000) };
        window.Show();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Get(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        void Ready() => WaitUntil(() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
            && Get("displayedPageNumbers") is ValueTuple<int, int, int, int>, 30000);
        void Drag(GridSplitter splitter, string phase, Vector vector) => typeof(GridSplitter)
            .GetMethod("OnDrag" + phase, flags)!.Invoke(splitter, [new VectorEventArgs { Vector = vector }]);
        try
        {
            foreach (var path in new[] { image, SchedulingPdf(fixture) })
            {
                Pump((Task)Call("OpenFilePath", path)!, 30000); Ready();
                // Dragging needs space beyond the enlarged reading minimum.
                window.Width=window.MinWidth+220;
                Pump(Task.Delay(350));
                var grid = window.FindControl<Grid>("ContentGrid")!;
                var splitter = window.FindControl<GridSplitter>("SidebarSplitter")!;
                var initial = grid.ColumnDefinitions[0].ActualWidth;
                Check(splitter.Focus(), "The sidebar divider accepts focus before a reading resize: " + Path.GetExtension(path));
                Drag(splitter, "Started", default);
                Drag(splitter, "Delta", new Vector(80, 0)); Pump(Task.Delay(600)); Ready();
                Console.WriteLine($"RESIZE {Path.GetExtension(path)}: before={initial}, after={grid.ColumnDefinitions[0].ActualWidth}, focused={splitter.IsFocused}");
                Check(splitter.IsFocused && Math.Abs(grid.ColumnDefinitions[0].ActualWidth - initial - 80) < 1,
                    "A page resolution refresh keeps divider focus and the dragged width: " + Path.GetExtension(path));
                Drag(splitter, "Delta", new Vector(40, 0)); Pump(Task.Delay(600)); Ready();
                Drag(splitter, "Completed", default); Pump(Task.Delay(350));
                Check(Math.Abs(grid.ColumnDefinitions[0].ActualWidth - initial - 120) < 1,
                    "A continuous drag can continue after a redraw and retains its final width: " + Path.GetExtension(path));
                splitter.Focus(); Drag(splitter, "Started", default);
                Drag(splitter, "Delta", new Vector(2000, 0)); Pump(Task.Delay(600)); Ready();
                Drag(splitter, "Completed", default); Pump(Task.Delay(350));
                Check(grid.ColumnDefinitions[2].ActualWidth >= 1280
                    && grid.ColumnDefinitions[0].ActualWidth >= initial + 120 - 1,
                    "Dragging to the reading minimum stops at the limit without jumping back: " + Path.GetExtension(path));
                splitter.Focus(); Drag(splitter, "Started", default);
                Drag(splitter, "Delta", new Vector(-2000, 0)); Pump(Task.Delay(600)); Ready();
                Drag(splitter, "Completed", default); Pump(Task.Delay(350));
                Check(Math.Abs(grid.ColumnDefinitions[0].ActualWidth - 352) < 1,
                    "Dragging inward stops at the sidebar minimum rather than collapsing property content: " + Path.GetExtension(path));
                var card = window.FindControl<Border>("PropertiesCard")!;
                var values = card.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
                Check(values.Length > 0 && values.All(value => value.Bounds.Width >= 180
                    && value.TranslatePoint(default, card)!.Value.X + value.Bounds.Width <= card.Bounds.Width),
                    "The narrowest sidebar still gives property values readable space within its bounds: " + Path.GetExtension(path));
                var host = window.FindControl<Grid>("SidebarHost")!;
                Check(Math.Abs(card.Bounds.Height - 320) < 1 && host.RowDefinitions[0].ActualHeight == host.Bounds.Height,
                    "Properties cover the bottom at a fixed height without reducing navigation height: " + Path.GetExtension(path));
                grid.ColumnDefinitions[0].Width = new GridLength(352); Pump(Task.Delay(350)); Ready();
            }
        }
        finally { window.Close(); }
    }
}
