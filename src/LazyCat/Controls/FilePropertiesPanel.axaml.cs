using Avalonia.Controls;
using Avalonia.Interactivity;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public partial class FilePropertiesPanel : UserControl, IDisposable
{
    private readonly IFilePropertyReader reader;
    private CancellationTokenSource? cancellation;
    private ContentItem? selected;
    private ContentItem? secondSelected;
    private FilePropertySnapshot? snapshot;
    private FilePropertySnapshot? secondSnapshot;
    private int request;
    private bool disposed;
    private bool paused;
    private bool readingContext;
    private bool nativePreviewSupported;
    private SourceVersion nativePreviewStamp;
    private bool folderSizeVisible = true;
    private readonly Dictionary<Task, ContentItem> reads = new();
    private string? pageNotice;
    private string? secondPageNotice;
    private ContentLocation? constraintSource;
    private string? constraintNotice;
    internal Func<Window, Task>? ShowDetailsDialogAsync { private get; set; }
    public void SetReadingConstraint(ContentLocation? source,string? notice)
    {
        if(constraintSource==source&&constraintNotice==notice)return;
        constraintSource=source;constraintNotice=notice;RefreshReadingConstraint();
    }
    private void RefreshReadingConstraint()
    {
        var visible=selected is not null&&constraintSource?.Matches(selected.Location)==true&&!string.IsNullOrEmpty(constraintNotice);
        ReadingConstraintNotice.IsVisible=visible;ReadingConstraintText.Text=visible?constraintNotice:"";
    }
    public void SetPageNotice(ContentLocation location, string notice)
    {
        if (selected?.Location.Matches(location) == true)
        {
            pageNotice = notice;
            SetHint(PropertyHint, notice);
        }
        else if (secondSelected?.Location.Matches(location) == true)
        {
            secondPageNotice = notice;
            SetHint(SecondPropertyHint, notice);
        }
    }
    public void SetNativePreviewSupported(ContentLocation location)
    {
        if (selected?.Location != location) return;
        nativePreviewSupported = true;
        nativePreviewStamp = ContentDisplayIssues.Capture(location);
        if (snapshot is not null) Render(snapshot, second: false);
    }
    public FilePropertiesPanel() : this(new FilePropertyReader()) { }
    public FilePropertiesPanel(IFilePropertyReader reader)
    {
        InitializeComponent();
        this.reader = reader;
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (IsVisible) _ = SelectCoreAsync(selected, secondSelected, readingContext);
            else CancelRead();
        };
        ContentDisplayIssues.Changed += DisplayIssueChanged;
    }
    private void DisplayIssueChanged(ContentLocation location) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (disposed) return;
        Refresh(selected, snapshot, second: false);
        Refresh(secondSelected, secondSnapshot, second: true);

        void Refresh(ContentItem? item, FilePropertySnapshot? current, bool second)
        {
            if (item is null || (!item.Location.Matches(location) && !(item.Location.MemberPath == "" && location.IsLocal
                && FileOrdering.PathComparer.Equals(item.Location.FilePath, location.FilePath)))) return;
            if (current is not null) Render(current, second);
            else if (ContentDisplayIssues.Get(item.Location, DisplayScope) is { } notice)
                SetHint(second ? SecondPropertyHint : PropertyHint, notice);
        }
    });

    public Task SelectAsync(ContentItem? item, bool reading = false) => SelectCoreAsync(item, null, reading);

    internal Task SelectSpreadAsync(ContentItem left, ContentItem right) => SelectCoreAsync(left, right, reading: true);

    private async Task SelectCoreAsync(ContentItem? item, ContentItem? second, bool reading)
    {
        if (disposed) return;
        CancelRead();
        pageNotice = secondPageNotice = null;
        nativePreviewSupported = nativePreviewSupported && reading && selected?.Location == item?.Location
            && item is not null && nativePreviewStamp == ContentDisplayIssues.Capture(item.Location);
        readingContext = reading;
        selected = item;
        secondSelected = second;
        RefreshReadingConstraint();
        snapshot = secondSnapshot = null;
        LeftPageHeading.IsVisible = RightPageProperties.IsVisible = second is not null;
        ExifButton.IsVisible = SecondExifButton.IsVisible = false;
        PropertyRows.ItemsSource = Array.Empty<PropertyRow>();
        SecondPropertyRows.ItemsSource = Array.Empty<PropertyRow>();
        SetHint(PropertyHint, item is null ? "选择文件以查看属性" : $"正在读取：{item.Name}");
        SetHint(SecondPropertyHint, second is null ? null : $"正在读取：{second.Name}");
        if (item is null || !IsVisible || paused) return;
        var expectedRequest = request;
        cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var firstRead = ReadSelectionAsync(item, second: false, expectedRequest, token);
        if (second is null) await firstRead;
        else await Task.WhenAll(firstRead, ReadSelectionAsync(second, second: true, expectedRequest, token));
    }

    private async Task ReadSelectionAsync(ContentItem item, bool second, int expectedRequest, CancellationToken token)
    {
        Task? work = null;
        try
        {
            var read = reader.ReadAsync(item, token);
            work = read;
            reads.Add(read, item);
            var result = await read;
            if (disposed || token.IsCancellationRequested || expectedRequest != request) return;
            if (second) secondSnapshot = result;
            else snapshot = result;
            Render(result, second);
            if (!folderSizeVisible || !CanShowFolderSize(item, readingContext) || !result.Values.ContainsKey(PropertyField.Type)) return;

            reads.Remove(read);
            var sizeRead = FolderSizeReader.ReadAsync(item.Location.FilePath, token);
            work = sizeRead;
            reads.Add(sizeRead, item);
            var size = await sizeRead;
            if (size is null || disposed || token.IsCancellationRequested || expectedRequest != request) return;
            var values = new Dictionary<PropertyField, string>(result.Values) { [PropertyField.Size] = size };
            snapshot = result with { Values = values };
            Render(snapshot, second: false);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        { if (!disposed && expectedRequest == request) SetHint(second ? SecondPropertyHint : PropertyHint, "属性读取失败。"); }
        finally { if (work is not null) reads.Remove(work); }
    }

    internal void SetFolderSizeVisibility(bool visible)
    {
        if (folderSizeVisible == visible) return;
        folderSizeVisible = visible;
        if (!CanShowFolderSize(selected, readingContext)) return;
        if (visible && IsVisible && !paused) _ = SelectCoreAsync(selected, secondSelected, readingContext);
        else CancelRead();
    }

    private static bool CanShowFolderSize(ContentItem? item, bool reading) =>
        !reading && item is { Location.IsLocal: true, IsDirectory: true, IsPackage: false };

    // A document's pages share one physical file. Keep its metadata and pending
    // read stable across page turns; explicit refresh/show/resume still uses SelectAsync.
    public Task SelectDocumentAsync(ContentItem item) => readingContext && selected?.Location.Matches(item.Location) == true
        ? Task.CompletedTask : SelectAsync(item, reading: true);
    private ContentDisplayScope DisplayScope => readingContext ? ContentDisplayScope.Reading : ContentDisplayScope.Preview;

    private void Render(FilePropertySnapshot current, bool second)
    {
        var item = current.Item;
        (second ? SecondPropertyRows : PropertyRows).ItemsSource = PropertyFields.Rows(current);
        (second ? SecondExifButton : ExifButton).IsVisible = current.Exif is { Count: > 0 };
        var member = FileFormats.IsReadableArchive(item.Location.FilePath) ? ArchiveHealth.DamagedMember(item.Location.FilePath) : null;
        var healthNotice = member is null ? null : "当前压缩包已损坏";
        var displayNotice = ContentDisplayIssues.Get(item.Location, DisplayScope);
        if (displayNotice is null && (second || !nativePreviewSupported) && readingContext && !item.IsDirectory
            && FilePlaceholderPages.IsUnsupported(item.Location)
            && !(OperatingSystem.IsWindows() && item.Location.IsLocal && FileFormats.IsMedia(item.Name))
            && !(item.Location.IsLocal && FileFormats.IsDocumentReadable(item.Name))) displayNotice = ContentDisplayIssues.Unsupported(item.Location);
        SetHint(second ? SecondPropertyHint : PropertyHint, displayNotice ?? (second ? secondPageNotice : pageNotice)
            ?? healthNotice ?? current.Notice);
    }

    private static void SetHint(TextBlock hint, string? text)
    {
        hint.Text = text ?? "";
        hint.IsVisible = !string.IsNullOrEmpty(text);
    }

    private async void ShowExif(object? sender, RoutedEventArgs e)
    {
        var current = ReferenceEquals(sender, SecondExifButton) ? secondSnapshot : snapshot;
        if (disposed || current is null || current.Exif is not { Count: > 0 } entries) return;
        if (ShowDetailsDialogAsync is { } show)
            await show(new ExifDetailsWindow(current.Item.Name, entries));
        else if (TopLevel.GetTopLevel(this) is Window owner)
            await new ExifDetailsWindow(current.Item.Name, entries).ShowDialog(owner);
    }
    private void CancelRead()
    {
        request++;
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
    }
    public void PauseRead() => CancelRead();
    public async Task PauseReadAsync(IReadOnlyList<string>? targetPaths = null, CancellationToken token = default)
    {
        paused = true;
        CancelRead();
        // Include older cancelled selections that can hold this target or a containing
        // directory open; unrelated native handlers may continue their own cleanup.
        bool Affects(ContentItem item) => targetPaths is null || targetPaths.Any(path =>
            FilePathChanges.Rewrite(item.Location.FilePath, path, null, true) is null
            || (item.IsDirectory || item.IsPackage) && FilePathChanges.Rewrite(path, item.Location.FilePath, null, true) is null);
        try { await Task.WhenAll(reads.Where(pair => Affects(pair.Value)).Select(pair => pair.Key).ToArray()).WaitAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { /* SelectAsync owns read failures; only completion matters here. */ }
    }
    public void ResumeRead() { paused = false; if (!disposed) _ = SelectCoreAsync(selected, secondSelected, readingContext); }
    public void Dispose() { disposed = true; ContentDisplayIssues.Changed -= DisplayIssueChanged; CancelRead(); }
}
