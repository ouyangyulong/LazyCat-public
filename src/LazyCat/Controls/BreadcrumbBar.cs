using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LazyCat.Core;

namespace LazyCat.Controls;

// Locations remain structured: archive members never become filesystem paths.
public sealed class BreadcrumbBar : UserControl
{
    private readonly StackPanel segments = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer scroll;
    private readonly Button overflow = new() { Content = "…", IsVisible = false };
    private readonly TextBlock placeholder = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
    private readonly ContextMenu ancestors = new();
    private IReadOnlyList<ContentLocation> locations = Array.Empty<ContentLocation>();
    public string Text { get; private set; } = "";
    public bool IsMenuOpen => ancestors.IsOpen;
    public string Watermark { get => placeholder.Text ?? ""; set => placeholder.Text = value; }
    public event Action<ContentLocation>? Navigate;

    public BreadcrumbBar()
    {
        Height = 28;
        VerticalAlignment = VerticalAlignment.Center;
        ClipToBounds = true;
        Watermark = "从左侧选择磁盘或打开文件夹";
        placeholder.Classes.Add("breadcrumb-placeholder");
        overflow.Classes.Add("breadcrumb");
        AutomationProperties.SetName(overflow, "上层路径");
        overflow.ContextMenu = ancestors;
        overflow.Click += (_, _) => ancestors.Open(overflow);
        scroll = new ScrollViewer
        {
            Content = segments,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        scroll.ScrollChanged += (_, _) => UpdateOverflow();
        scroll.PointerWheelChanged += (_, e) =>
        {
            if (scroll.Extent.Width <= scroll.Viewport.Width) return;
            scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X - (e.Delta.X + e.Delta.Y) * 48,
                0, scroll.Extent.Width - scroll.Viewport.Width), 0);
            e.Handled = true;
        };
        SizeChanged += (_, _) => Dispatcher.UIThread.Post(ShowCurrentSegment, DispatcherPriority.Loaded);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(scroll, 1);
        Grid.SetColumn(placeholder, 1);
        row.Children.Add(overflow);
        row.Children.Add(scroll);
        row.Children.Add(placeholder);
        Content = row;
    }

    internal static Task<Dictionary<string, string>> ReadWindowsFolderNamesAsync(ContentLocation location, CancellationToken token) =>
        Task.Run(() =>
        {
            var names = new Dictionary<string, string>(FileOrdering.PathComparer);
            var path = location.IsLocal ? location.FilePath : Path.GetDirectoryName(location.FilePath);
            for (; path is not null; path = Path.GetDirectoryName(path))
            {
                token.ThrowIfCancellationRequested();
                var directory = new DirectoryInfo(path);
                if (WindowsShellFileInfo.ReadFolderDisplayName(directory) is { } name) names[directory.FullName] = name;
            }
            return names;
        }, token);

    public void SetLocation(ContentLocation? location, ContentSources sources, IReadOnlyDictionary<string, string>? folderNames = null)
    {
        ancestors.Close();
        // A physical archive is the final breadcrumb, regardless of its reading folder.
        if (location is { IsLocal: false }) location = new ContentLocation(location.FilePath, "");
        Text = location is { IsLocal: false } ? location.FilePath : location?.DisplayPath ?? "";
        var chain = new List<ContentLocation>();
        for (var cursor = location; cursor is not null; cursor = sources.Resolve(cursor).GetParent(cursor))
            chain.Add(cursor);
        chain.Reverse();
        locations = chain;
        placeholder.IsVisible = location is null;
        segments.Children.Clear();
        var menu = new List<MenuItem>();
        for (var i = 0; i < chain.Count; i++)
        {
            var target = chain[i];
            var current = i == chain.Count - 1;
            var label = target.IsLocal
                ? folderNames?.GetValueOrDefault(target.FilePath) ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(target.FilePath))
                : ZipContentSource.Name(target);
            if (string.IsNullOrEmpty(label)) label = target.FilePath;
            var caption = new TextBlock { Text = label };
            var button = new Button
            {
                Content = caption,
                Tag = target,
                // The current directory is a label; clicking it must not reset reading/search.
                IsEnabled = !current
            };
            button.Classes.Add("breadcrumb");
            button.Classes.Add("breadcrumb-segment");
            AutomationProperties.SetName(button, target.DisplayPath);
            button.Click += (_, _) => Navigate?.Invoke(target);
            var separator = current ? null : new TextBlock
            {
                Text = "›", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0)
            };
            separator?.Classes.Add("breadcrumb-arrow");
            var segment = new Grid { Background = Brushes.Transparent, Children = { button } };
            void Highlight(bool active)
            {
                caption.Classes.Set("breadcrumb-highlight", active);
                separator?.Classes.Set("breadcrumb-highlight", active);
            }
            segment.PointerEntered += (_, e) =>
            {
                if (e.Pointer.Type == PointerType.Mouse) Highlight(true);
            };
            segment.PointerExited += (_, _) => Highlight(false);
            segments.Children.Add(segment);
            if (separator is not null) segments.Children.Add(separator);
            var item = new MenuItem { Header = new TextBlock { Text = target.DisplayPath }, Tag = target, IsEnabled = !current };
            item.Click += (_, _) => Navigate?.Invoke(target);
            menu.Add(item);
        }
        ancestors.ItemsSource = menu;
        Dispatcher.UIThread.Post(ShowCurrentSegment, DispatcherPriority.Loaded);
    }

    private void UpdateOverflow()
    {
        // Compare against the full bar width to avoid a visibility/layout feedback loop.
        overflow.IsVisible = locations.Count > 1 && scroll.Extent.Width > Bounds.Width + 1;
    }

    private void ShowCurrentSegment()
    {
        UpdateOverflow();
        scroll.Offset = new Vector(Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width), 0);
    }
}
