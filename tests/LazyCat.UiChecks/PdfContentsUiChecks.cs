using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckPdfContentsUi(string fixture, string source, string reference)
    {
        var before = SHA256.HashData(File.ReadAllBytes(source));
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumb.json")),
            locationProvider: () => [new BrowserLocation("独立测试", fixture)]) { Width = 1200, Height = 850 };
        window.Show();
        try
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            object? Get(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
            object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
            Pump((Task)Call("OpenFilePath", source)!, 60000); Layout(window);
            void Loaded() => WaitUntil(() => Get("displayedPageNumbers") is ValueTuple<int, int, int, int> shown
                && Get("reading") is ReadingSession state && shown == (state.Index, state.SpreadStart, state.SpreadEnd, state.Pages.Count)
                && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
                && !window.FindControl<Control>("PageTurnEffect")!.IsVisible, 30000);
            Loaded();
            var pages = (OfficeDocumentPages)Get("officePages")!;
            var tabs = window.FindControl<TabControl>("SidebarTabs")!;
            Check(tabs.SelectedIndex == 0 && Get("contentsDocument") is null, "Opening a PDF does not change the selected sidebar tab or read its outline early");
            tabs.SelectedIndex = 1; Pump((Task)Call("EnsureDocumentContentsAsync")!, 60000); Layout(window);
            var tree = window.FindControl<TreeView>("DocumentContentsTree")!;
            var roots = (IReadOnlyList<MainWindow.DocumentContentsItem>)tree.ItemsSource!;
            IEnumerable<MainWindow.DocumentContentsItem> Flatten(IEnumerable<MainWindow.DocumentContentsItem> items)
            { foreach (var item in items) { yield return item; foreach (var child in Flatten(item.Children)) yield return child; } }
            var flat = Flatten(roots).ToArray();
            Check(tree.IsVisible && flat.Length > 0 && !window.FindControl<TextBlock>("DocumentContentsNotice")!.IsVisible,
                "The Contents tab displays a document hierarchy using its embedded outline");
            Check(flat.All(item => item.IsExpanded), "All source outline branches are initially expanded without a preset display depth");
            var longTitle = flat.MaxBy(item => item.Title.Length)!;
            var titleControl = tree.GetVisualDescendants().OfType<TextBlock>().First(item => item.Text == longTitle.Title);
            var narrowWidth = titleControl.Bounds.Width;
            var narrowHeight = titleControl.Bounds.Height;
            Check(titleControl.TextWrapping == Avalonia.Media.TextWrapping.NoWrap
                && titleControl.TextTrimming == Avalonia.Media.TextTrimming.CharacterEllipsis && titleControl.TextLayout.TextLines.Count == 1,
                "Long outline titles stay on one line and use an ellipsis in a narrow sidebar");
            var grid = window.FindControl<Grid>("ContentGrid")!;
            grid.ColumnDefinitions[0].Width = new GridLength(500); Pump(Task.Delay(350)); Loaded(); Layout(window);
            Console.WriteLine($"TITLE RESIZE: narrow={narrowWidth}x{narrowHeight}, wide={titleControl.Bounds}, sidebar={grid.ColumnDefinitions[0].ActualWidth}");
            Check(titleControl.Bounds.Width > narrowWidth + 150 && titleControl.TextLayout.TextLines.Count == 1,
                "Widening the sidebar reveals more of the title while retaining a single text line");
            grid.ColumnDefinitions[0].Width = new GridLength(300); Pump(Task.Delay(350)); Loaded(); Layout(window);
            if (reference.Length > 0)
            {
                using var expected = JsonDocument.Parse(File.ReadAllText(reference));
                var rows = expected.RootElement.GetProperty("outline").EnumerateArray().ToArray();
                Check(pages.Sizes.Count == expected.RootElement.GetProperty("pages").GetInt32() && flat.Length == rows.Length,
                    $"Native reader agrees with independent PDF analysis: {pages.Sizes.Count} pages and {flat.Length} outline entries");
                for (var i = 0; i < rows.Length; i++)
                {
                    var title = string.Join(" ", rows[i].GetProperty("title").GetString()!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    var page = rows[i].GetProperty("pdf_page");
                    var target = page.ValueKind == JsonValueKind.Null ? (int?)null : page.GetInt32() - 1;
                    if (flat[i].Title != title || flat[i].PageIndex != target)
                        throw new IOException($"Outline mismatch at {i}: {flat[i].Title}; native={flat[i].PageIndex}, expected={target}");
                }
                Check(true, "Every native outline title and destination agrees with the independently parsed source");
                IEnumerable<int> Levels(IEnumerable<MainWindow.DocumentContentsItem> items, int level = 0)
                { foreach (var item in items) { yield return level; foreach (var childLevel in Levels(item.Children, level + 1)) yield return childLevel; } }
                Check(Levels(roots).SequenceEqual(rows.Select(row => row.GetProperty("level").GetInt32())),
                    "The UI preserves every source parent-child relationship instead of assuming a book structure");
            }
            var current = (ReadingSession)Get("reading")!;
            var targets = flat.Where(item => item.PageIndex is not null).ToArray();
            foreach (var item in new[] { targets[0], targets[targets.Length / 2], targets[^1] })
            {
                tree.SelectedItem = item;
                Loaded();
                Check(current.Current?.Location.DocumentPageIndex == item.PageIndex,
                    "Selecting an outline entry reaches the actual PDF page: " + item.Title);
            }
            Call("GoToReadingPage", targets[0].PageIndex!.Value); Loaded();
            Call("NavigateToContentsItem", targets[^1]); Loaded();
            Check(current.Index == targets[^1].PageIndex,
                "An already-selected outline row can jump back after the reader moves elsewhere");
            var beforeExternal = current.Index;
            Call("NavigateToContentsItem", new MainWindow.DocumentContentsItem(new("No local destination", null, [])));
            Check(current.Index == beforeExternal, "Outline groups without local page destinations cannot trigger external navigation");
            var sourceRows = tree.ItemsSource;
            tabs.SelectedIndex = 0; tabs.SelectedIndex = 1; Layout(window);
            Check(ReferenceEquals(sourceRows, tree.ItemsSource), "Switching sidebar tabs reuses this document's loaded outline");
            var branch = tree.GetVisualDescendants().OfType<TreeViewItem>()
                .First(item => item.DataContext is MainWindow.DocumentContentsItem { Children.Count: > 0 });
            var branchData = (MainWindow.DocumentContentsItem)branch.DataContext!;
            branch.IsExpanded = false; Layout(window);
            tabs.SelectedIndex = 0; tabs.SelectedIndex = 1; Layout(window);
            Check(!branchData.IsExpanded && !branch.IsExpanded, "Collapsing a branch survives sidebar tab switches");
            branch.IsExpanded = true; Layout(window);
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                // Display the main content branch in the example, keeping source hierarchy intact.
                var chapter = flat.FirstOrDefault(item => item.Title.StartsWith("第1章", StringComparison.Ordinal)) ?? targets[0];
                tree.SelectedItem = chapter; Loaded(); Layout(window); Pump(System.Threading.Tasks.Task.Delay(100));
                var row = tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item => ReferenceEquals(item.DataContext, chapter));
                row?.BringIntoView(); Layout(window); Pump(System.Threading.Tasks.Task.Delay(250));
                using var shot = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height));
                shot.Render((Control)window.Content!); shot.Save(Path.Combine(fixture, theme == ThemeVariant.Light ? "contents-light.png" : "contents-dark.png"));
            }
            Call("ShowFolderView"); Layout(window);
            Check(tree.ItemsSource is null && !tree.IsVisible, "Leaving the PDF clears its outline rather than showing it for another file");
            Pump((Task)Call("OpenFilePath", SchedulingPdf(fixture))!, 30000);
            Pump((Task)Call("EnsureDocumentContentsAsync")!, 30000); Layout(window);
            Check(!tree.IsVisible && window.FindControl<TextBlock>("DocumentContentsNotice")!.Text == "此 PDF 没有目录",
                "A PDF without an outline gets an explicit empty state instead of stale chapters");
        }
        finally { window.Close(); }
        Check(SHA256.HashData(File.ReadAllBytes(source)).SequenceEqual(before), "Outline analysis and navigation never modify the source PDF");
    }
}
