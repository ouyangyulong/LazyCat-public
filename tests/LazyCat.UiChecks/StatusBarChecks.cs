using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Core;

internal static partial class Program
{
    private static void CheckMergedStatusBar(string fixture)
    {
        var settings = Directory.CreateDirectory(Path.Combine(fixture, "settings")).FullName;
        var window = new MainWindow(new RecentFilesStore(Path.Combine(settings, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(settings, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(settings, "thumb.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(settings, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(settings, "play.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(settings, "window.json")), locationProvider: () => [])
            { Opacity = 0, ShowInTaskbar = false, Position = new PixelPoint(-20000, -20000) };
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Call(string name, params object?[] values) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, values);
        var bar = window.FindControl<Border>("StatusBar")!;
        var footer = window.FindControl<Border>("ReadingFooter")!;
        var status = window.FindControl<TextBlock>("StatusText")!;
        var navigation = window.FindControl<StackPanel>("PageNavigationControls")!;
        var zoom = (Control)window.FindControl<TextBox>("ZoomPercentInput")!.Parent!;
        void Minimum()
        {
            window.Width = window.MinWidth; window.Height = Math.Max(window.MinHeight, 700);
            Pump(Task.Delay(80)); Layout(window, window.ClientSize.Width, window.ClientSize.Height);
        }
        void Fits(Control control)
        {
            var p = control.TranslatePoint(default, bar)!.Value;
            Check(p.X >= 0 && p.Y >= 0 && p.X + control.Bounds.Width <= bar.Bounds.Width + .5
                && p.Y + control.Bounds.Height <= bar.Bounds.Height + .5, "Merged status bar contains complete " + control.Name);
        }
        void Snapshot(string name)
        {
            window.Opacity = 1;
            using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(window.ClientSize, 1));
            bitmap.Render(window); bitmap.Save(Path.Combine(fixture, name + ".png")); window.Opacity = 0;
        }
        try
        {
            window.Show(); Minimum();
            Check(bar.IsVisible && !footer.IsVisible && Grid.GetColumnSpan(status) == 2,
                "Startup keeps the status bar and gives status text the full width without reading controls");
            var hint = window.FindControl<TextBlock>("ReadingContextHint")!;
            Check(hint.GetVisualAncestors().Contains(window.FindControl<StackPanel>("WelcomePanel")!)
                && !hint.GetVisualAncestors().Contains(bar), "Hold-menu hint belongs only to the startup shortcut panel");
            Snapshot("welcome");
            var image = SchedulingImage(fixture);
            var text = Path.Combine(fixture, "text.txt"); File.WriteAllText(text, "中文阅读测试\n" + new string('a', 3000));
            var sheet = Path.Combine(fixture, "table.csv"); File.WriteAllText(sheet, "A,B\n1,2");
            foreach (var path in new[] { image, text, sheet })
            {
                Pump((Task)Call("OpenFilePath", path)!, 30000); WaitUntil(() => footer.IsVisible);
                foreach (var panels in new[] { (false, false), (true, false), (false, true), (true, true) })
                {
                    typeof(MainWindow).GetField("sidebarVisible", flags)!.SetValue(window, panels.Item1);
                    window.FindControl<LazyCat.Controls.FilePropertiesPanel>("PropertiesPanel")!.IsVisible = panels.Item2;
                    Call("UpdateSidebarLayout"); Minimum();
                    Fits(status); Fits(zoom);
                    Check(footer.GetVisualAncestors().Contains(bar) && bar.IsVisible,
                        "Reading controls share the persistent status bar: " + Path.GetExtension(path) + panels);
                    if (navigation.IsVisible)
                    {
                        Fits(navigation);
                        var end = navigation.TranslatePoint(default, bar)!.Value.X + navigation.Bounds.Width;
                        Check(end <= zoom.TranslatePoint(default, bar)!.Value.X,
                            "Minimum window separates complete navigation and zoom with each sidebar combination");
                        foreach (var control in navigation.Children) Fits(control);
                    }
                    Check(status.TranslatePoint(default, bar)!.Value.X + status.Bounds.Width
                        <= footer.TranslatePoint(default, bar)!.Value.X,
                        "Status messages and reading controls have independent space at minimum width");
                }
                if (path == image)
                {
                    var number = window.FindControl<TextBlock>("PageNumberText")!;
                    var original = number.Text;
                    number.Text = "页码：1999999999–2000000000 / 2000000000";
                    Layout(window, window.ClientSize.Width, window.ClientSize.Height); Minimum();
                    Fits(number); Fits(navigation); Fits(zoom);
                    Check(number.Bounds.Width + number.Margin.Left + number.Margin.Right >= number.DesiredSize.Width - .5
                        && navigation.TranslatePoint(default, bar)!.Value.X + navigation.Bounds.Width <= zoom.TranslatePoint(default, bar)!.Value.X,
                        $"Large page counts expand the window minimum instead of trimming the page text or covering zoom (number {number.Bounds.Width}/{number.DesiredSize.Width}, navigation {navigation.Bounds}, zoom {zoom.Bounds}, min {window.MinWidth})");
                    number.Text = original; Minimum();
                }
                Snapshot(Path.GetExtension(path).TrimStart('.') + "-minimum");
                Call("ShowFolderView"); Minimum();
                Check(bar.IsVisible && !footer.IsVisible && Grid.GetColumnSpan(status) == 2,
                    "Returning to the directory hides reading controls and restores the full-width status message");
            }
        }
        finally { window.Close(); }
    }
}
