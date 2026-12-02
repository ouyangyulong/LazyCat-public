using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckSpreadProperties(string fixture, PageTurnStyle style)
    {
        var pages = Directory.CreateDirectory(Path.Combine(fixture, $"spread-{style}")).FullName;
        for (var i = 1; i <= 3; i++)
        {
            var path = Path.Combine(pages, $"{i}.bmp");
            File.Copy(Path.Combine(fixture, "dimensions.bmp"), path);
            File.SetLastWriteTimeUtc(path, new DateTime(2025, 1, 4 - i, 0, 0, 0, DateTimeKind.Utc));
        }

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var preferences = new PageTurnStyleStore(null);
        preferences.Save(new(Style: style, HorizontalLeft: false), default);
        var window = new MainWindow(new RecentFilesStore(Path.Combine(pages, "recent.json")), locationProvider: () => [],
            pageTurnStyles: preferences, windowSettings: new WindowSettingsStore(Path.Combine(pages, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenFilePath", flags)!;
            var panel = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
            var first = panel.FindControl<ItemsControl>("PropertyRows")!;
            var second = panel.FindControl<ItemsControl>("SecondPropertyRows")!;
            string? Name(ItemsControl rows) => rows.Items.OfType<PropertyRow>()
                .FirstOrDefault(row => row.Field == PropertyField.Name)?.Value;
            void Menu(string name) => window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump((Task)open.Invoke(window, [Path.Combine(pages, "1.bmp")])!);
            WaitUntil(() => Name(first) == "1.bmp" && window.FindControl<Image>("PageImage")!.Source is not null);
            Menu("PageLayoutMenu");
            WaitUntil(() => Name(first) == "1.bmp" && Name(second) == "2.bmp");
            Check(true, $"{style}: the paginated inspector shows both files in left-to-right order");

            Menu("ReadingDirectionMenu");
            WaitUntil(() => Name(first) == "2.bmp" && Name(second) == "1.bmp");
            Check(true, $"{style}: changing reading direction swaps the property sections with the visible pages");

            Menu("NextPageMenu");
            WaitUntil(() => Name(first) == "3.bmp" && Name(second) is null);
            Check(!panel.FindControl<StackPanel>("RightPageProperties")!.IsVisible,
                $"{style}: a final unpaired image clears the partner's property section");

            if (style == PageTurnStyle.Direct)
            {
                Pump((Task)typeof(MainWindow).GetMethod("ReturnFromReading", flags)!.Invoke(window, null)!);
                window.FindControl<MenuItem>("SortMenu")!.Items.OfType<MenuItem>()
                    .Single(item => item.Header as string == "修改时间").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                var list = window.FindControl<FileGrid>("FileList")!;
                var expected = new[] { "3.bmp", "2.bmp", "1.bmp" };
                WaitUntil(() => ((IEnumerable<FileEntry>)typeof(MainWindow).GetField("currentEntries", flags)!.GetValue(window)!)
                    .Where(entry => entry.Name.EndsWith(".bmp", StringComparison.Ordinal)).Select(entry => entry.Name).SequenceEqual(expected));
                Check(list.IsVisible && first.Items.OfType<PropertyRow>().All(row => row.Label != "修改日期"),
                    "The normal modification-time sort still reorders the grid while the inspector omits the date");
            }
        }
        finally { window.Close(); }
    }

    private sealed class ExifFocusProbeApp : App
    {
        internal static string Fixture = "";

        protected override MainWindow CreateMainWindow() => new(new RecentFilesStore(Path.Combine(Fixture, "recent.json")),
            locationProvider: () => [], windowSettings: new WindowSettingsStore(Path.Combine(Fixture, "window.json")));

        public override void OnFrameworkInitializationCompleted()
        {
            base.OnFrameworkInitializationCompleted();
            var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var window = (MainWindow)desktop.MainWindow!;
            window.Opened += async (_, _) =>
            {
                try { await CheckExifFocusAsync(window, Fixture); desktop.Shutdown(0); }
                catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); }
            };
        }
    }

    private static async Task CheckExifFocusAsync(MainWindow window, string fixture)
    {
        var pages = Directory.CreateDirectory(Path.Combine(fixture, "pages")).FullName;
        for (var i = 1; i <= 3; i++)
        {
            using var pixels = new SkiaSharp.SKBitmap(12, 16);
            using var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(pages, $"{i}.png"), data.ToArray());
        }
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var panel = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
        var button = panel.FindControl<Button>("ExifButton")!;
        var rows = panel.FindControl<ItemsControl>("PropertyRows")!;
        var readerArea = window.FindControl<Grid>("ReaderArea")!;
        typeof(FilePropertiesPanel).GetField("reader", flags)!.SetValue(panel, new FilePropertyReader(
            new FixedSystemProperties(new Dictionary<PropertyField, string>(), [new("相机型号", "测试相机")])));
        window.Activate();
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [Path.Combine(pages, "1.png")])!;

        for (var i = 1; i <= 2; i++)
        {
            await WaitFor(() => window.IsActive && button.IsEffectivelyVisible && button.IsVisible && ShowsPage(i),
                "The reader is active and the EXIF button is visible");
            button.Focus();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => window.OwnedWindows.OfType<ExifDetailsWindow>().Any(dialog => dialog.IsActive),
                "The EXIF dialog is the active native window");
            var details = window.OwnedWindows.OfType<ExifDetailsWindow>().Single();
            if (i == 1) details.Close();
            else details.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await WaitFor(() => !details.IsVisible, i == 1 ? "The close control dismisses EXIF" : "Escape dismisses EXIF");
            await WaitFor(() => window.IsActive && readerArea.IsKeyboardFocusWithin,
                "Closing EXIF restores focus to the active reader");
            ((InputElement)window.FocusManager!.GetFocusedElement()!).RaiseEvent(new KeyEventArgs
                { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            await WaitFor(() => ShowsPage(i + 1), "The first arrow key after closing EXIF turns the page");
        }

        bool ShowsPage(int page) => rows.Items.OfType<PropertyRow>().Any(row => row.Field == PropertyField.Name && row.Value == $"{page}.png")
            && !window.FindControl<Control>("ReadingLoadingIndicator")!.IsVisible;
        static async Task WaitFor(Func<bool> condition, string description)
        {
            for (var attempt = 0; attempt < 200 && !condition(); attempt++) await Task.Delay(25);
            Check(condition(), description);
        }
    }
}
