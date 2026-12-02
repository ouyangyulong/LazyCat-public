using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckBreadcrumbNavigation(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "路径 空格_(_F)")).FullName;
        var parent = Directory.CreateDirectory(Path.Combine(area, "父级")).FullName;
        var leaf = Directory.CreateDirectory(Path.Combine(parent, "当前目录")).FullName;
        var image = Path.Combine(leaf, "page.png");
        using (var pixels = new SkiaSharp.SKBitmap(20, 30))
        using (var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
        using (var output = File.Create(image)) data.SaveTo(output);
        var archive = Path.Combine(area, "漫画.cbz");
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create))
            zip.CreateEntryFromFile(image, "第一章/分节/page.png");
        var errors = new RecordingAccessErrors();
        var searches = new ControlledSearch();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")),
            new SortSettingsStore(Path.Combine(fixture, "sort.json")), errors,
            new ContentSources(new ZipContentSource(), new DenyingSource(parent)), searches,
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumbs.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "playback.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var settings = Path.Combine(parent, "desktop.ini");
        const string displayedParent = "应用文件夹";
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(settings, $"[.ShellClassInfo]\r\nLocalizedResourceName={displayedParent}\r\n", System.Text.Encoding.Unicode);
            File.SetAttributes(settings, FileAttributes.Hidden | FileAttributes.System);
            File.SetAttributes(parent, FileAttributes.Directory | FileAttributes.ReadOnly);
        }
        window.Show();
        try
        {
            Layout(window, 1100, 800);
            var bar = window.FindControl<BreadcrumbBar>("CurrentPath")!;
            var grid = window.FindControl<FileGrid>("FileList")!;
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, null,
                new[] { typeof(ContentLocation), typeof(ContentLocation), typeof(bool), typeof(int?), typeof(bool), typeof(bool) }, null)!;
            void Open(ContentLocation location) => Pump((Task)open.Invoke(window, new object?[] { location, null, false, null, false, true })!);
            Button[] Buttons() => bar.GetVisualDescendants().OfType<Button>().Where(button => button.Tag is ContentLocation).ToArray();
            void Click(ContentLocation location) => Buttons().Single(button => ((ContentLocation)button.Tag!).Matches(location))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(bar.Text == "" && Buttons().Length == 0, "Breadcrumb starts empty without restoring a previous location");
            Open(ContentLocation.Local(leaf));
            Layout(window, 1100, 800);
            var chain = Buttons().Select(button => (ContentLocation)button.Tag!).ToArray();
            Check(chain[0].Matches(ContentLocation.Local(Path.GetPathRoot(area)!)) && chain[^1].FilePath == leaf,
                "Breadcrumb includes the platform root and every local ancestor in order");
            Check(!Buttons()[^1].IsEnabled && AutomationProperties.GetName(Buttons()[^1]) == leaf,
                "Current segment has a full accessible name and does not reset the current view");
            Check(Buttons().Select(button => button.Content).OfType<TextBlock>().Any(text => text.Text == "路径 空格_(_F)"),
                "Chinese, spaces and menu-like characters are displayed literally");
            if (OperatingSystem.IsWindows())
            {
                Check(((TextBlock)Buttons()[^2].Content!).Text == displayedParent && chain[^2].FilePath == parent,
                    "Breadcrumb displays the Shell folder name and retains the filesystem target");
                var source = new LocalContentSource();
                var node = new FolderNode("Root", ContentLocation.Local(area), new ContentSources(source));
                var children = node.LoadChildrenAsync();
                Pump(children);
                Check(node.Children.Single(child => child.Location.FilePath == parent).Name == displayedParent,
                    "Folder tree uses the same Shell folder name");
                foreach (var query in new[] { displayedParent, Path.GetFileName(parent) })
                {
                    var search = new ContentSearchService().SearchAsync(ContentLocation.Local(area), query, default);
                    Pump(search);
                    var result = search.Result.Items.Single(item => item.Location.FilePath == parent);
                    Check(result.DisplayName == displayedParent && result.Name == Path.GetFileName(parent),
                        "Search resolves either folder name to the physical location");
                }
            }
            var pathButtons = Buttons();
            var wrappers = pathButtons.Select(button => (Grid)button.Parent!).ToArray();
            var labels = pathButtons.Select(button => (TextBlock)button.Content!).ToArray();
            var normalColors = labels.Select(label => label.Foreground).ToArray();
            var hovered = wrappers[^2];
            var current = wrappers[^1];
            var separators = ((StackPanel)hovered.Parent!).Children.OfType<TextBlock>().ToArray();
            using (var pointer = new Avalonia.Input.Pointer(813, PointerType.Mouse, true))
            {
                void Hover(Grid segment, RoutedEvent<PointerEventArgs> action) => segment.RaiseEvent(new PointerEventArgs(
                    action, segment, pointer, window, default, 1,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None));
                bool Highlighted(TextBlock label) => label.Classes.Contains("breadcrumb-highlight");
                Check(labels.All(label => !Highlighted(label)) && separators.All(arrow => arrow.RenderTransform is null),
                    "Breadcrumb levels start with their regular labels and arrows");
                var before = pathButtons.Select(button => button.TranslatePoint(default, bar)).ToArray();
                Hover(hovered, InputElement.PointerEnteredEvent);
                Layout(window, 1100, 800);
                Check(labels.Count(Highlighted) == 1 && Highlighted(labels[^2])
                    && labels[^2].Foreground != normalColors[^2]
                    && separators[^1].RenderTransform is Avalonia.Media.ScaleTransform { ScaleY: > 1 }
                    && separators[..^1].All(arrow => arrow.RenderTransform is null)
                    && before.SequenceEqual(pathButtons.Select(button => button.TranslatePoint(default, bar))),
                    "Hover emphasizes only the target label and arrow without moving any breadcrumb");
                Hover(hovered, InputElement.PointerExitedEvent);
                Hover(current, InputElement.PointerEnteredEvent);
                Check(!pathButtons[^1].IsEnabled && Highlighted(labels[^1]) && !Highlighted(labels[^2])
                    && separators.All(arrow => arrow.RenderTransform is null),
                    "The current directory emphasizes only its label and remains non-interactive");
                Hover(current, InputElement.PointerExitedEvent);
                Check(labels.Select(label => label.Foreground).SequenceEqual(normalColors)
                    && labels.All(label => !Highlighted(label)) && separators.All(arrow => arrow.RenderTransform is null),
                    "Pointer exit restores the regular colors and arrow size");
            }
            var errorsBeforeClick = errors.Locations.Count;
            Click(ContentLocation.Local(parent));
            WaitUntil(() => errors.Locations.Count > errorsBeforeClick);
            Check(bar.Text == leaf && grid.IsVisible, "Failed ancestor navigation preserves the current breadcrumb and directory");
            var input = window.FindControl<TextBox>("SearchInput")!;
            input.Text = "pending";
            WaitUntil(() => searches.Tokens.ContainsKey("pending"));
            Click(ContentLocation.Local(area));
            WaitUntil(() => bar.Text == area && grid.SelectedEntry?.Location.FilePath == parent);
            Check(searches.Tokens["pending"].IsCancellationRequested && input.Text == "",
                "Ancestor navigation cancels search, clears its query and highlights the child left behind");
            if (OperatingSystem.IsWindows())
                Check(grid.SelectedEntry is { } entry && entry.DisplayName == displayedParent && entry.Name == Path.GetFileName(parent),
                    "File grid shows the Shell name and retains the original name for file operations");
            searches.Complete("pending", image);
            Layout(window, 1100, 800);
            Check(bar.Text == area && grid.SelectedEntry?.Location.FilePath == parent,
                "Late search results do not overwrite breadcrumb navigation");
            Pump((Task)typeof(MainWindow).GetMethod("NavigateHistory", flags)!.Invoke(window, new object[] { -1 })!);
            Check(bar.Text == leaf, "Back restores the directory left through the breadcrumb");
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, new object[] { image })!);
            WaitUntil(() => window.FindControl<Image>("PageImage")!.Source is not null);
            Click(ContentLocation.Local(area));
            WaitUntil(() => bar.Text == area && grid.IsVisible);
            Check(!window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,
                "Clicking an ancestor during reading returns to directory browsing");
            var member = new ContentLocation(archive, "第一章/分节");
            Open(member);
            Layout(window, 1100, 800);
            Check(((ContentLocation)Buttons()[^1].Tag!).Matches(ZipContentSource.Root(archive))
                && Buttons().All(button => ((ContentLocation)button.Tag!).IsLocal || ((ContentLocation)button.Tag!).MemberPath == "")
                && !Buttons()[^1].IsEnabled && bar.Text == archive,
                "ZIP breadcrumb stops at the physical archive and never exposes virtual directories");
            Open(ZipContentSource.Root(archive));
            Layout(window, 1100, 800);
            Check(bar.Text == archive && ((ContentLocation)Buttons()[^1].Tag!).MemberPath == "",
                "Archive root and deep reading folders share the same terminal breadcrumb");
            Click(ContentLocation.Local(area));
            WaitUntil(() => bar.Text == area && grid.SelectedEntry?.Location.FilePath == archive);
            Check(grid.SelectedEntry!.Location.IsLocal, "Leaving a ZIP through breadcrumbs selects the physical archive");
            // Force a narrow path independently of the window's minimum reader width.
            var narrow = new Window { Width = 200, Height = 60, ShowInTaskbar = false, Opacity = 0,
                Position = new PixelPoint(-20000, -20000) };
            var narrowBar = new BreadcrumbBar();
            narrow.Content = narrowBar;
            narrow.Show();
            try
            {
                narrowBar.SetLocation(member, new ContentSources(new ZipContentSource(), new LocalContentSource()));
                Layout(narrow, 200, 60);
                var overflow = narrowBar.GetVisualDescendants().OfType<Button>().Single(button => button.Tag is null);
                var scroll = narrowBar.GetVisualDescendants().OfType<ScrollViewer>().First();
                Check(overflow.IsVisible && scroll.Offset.X > 0,
                    "Narrow breadcrumbs expose an ancestor menu and keep the current segment visible");
                Check(overflow.ContextMenu!.Items.OfType<MenuItem>().Count() == chain.Length - 1
                    && overflow.ContextMenu.Items.OfType<MenuItem>().All(item => ((ContentLocation)item.Tag!).MemberPath is null or ""),
                    "Overflow menu retains physical ancestors and excludes archive-internal folders");
                ContentLocation? chosen = null;
                narrowBar.Navigate += location => chosen = location;
                overflow.ContextMenu.Items.OfType<MenuItem>().Single(item => ((ContentLocation)item.Tag!).Matches(ContentLocation.Local(area)))
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Check(chosen?.Matches(ContentLocation.Local(area)) == true, "Overflow menu resolves the same structured navigation target");
                var longArchive = ZipContentSource.Root(Path.Combine(area, new string('W', 80) + ".cbz"));
                narrowBar.SetLocation(longArchive, new ContentSources(new ZipContentSource(), new LocalContentSource()));
                Layout(narrow, 200, 60);
                var longLabel = (TextBlock)narrowBar.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Tag is ContentLocation { IsLocal: false }).Content!;
                Check(double.IsPositiveInfinity(longLabel.MaxWidth) && longLabel.TextTrimming == Avalonia.Media.TextTrimming.None
                    && longLabel.Bounds.Width > 220 && longLabel.Text == Path.GetFileName(longArchive.FilePath),
                    "Archive filename has its full width without the old 220-pixel cap or ellipsis");
                narrowBar.SetLocation(ContentLocation.Local(Path.GetPathRoot(area)!), new ContentSources(new LocalContentSource()));
                Layout(narrow, 200, 60);
                Check(!overflow.IsVisible, "Returning to a short root path removes overflow controls");
            }
            finally { narrow.Close(); }
            Open(member);
            Layout(window, 1100, 800);
            using var preview = new RenderTargetBitmap(new PixelSize(1100, 800));
            preview.Render((Control)window.Content!);
            preview.Save(Path.Combine(fixture, "breadcrumb-preview.png"));
        }
        finally
        {
            window.Close();
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(settings, FileAttributes.Normal);
                File.SetAttributes(parent, FileAttributes.Directory);
            }
        }
    }
}
