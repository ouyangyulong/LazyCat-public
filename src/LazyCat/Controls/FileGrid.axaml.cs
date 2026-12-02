using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls.Primitives;
using LazyCat.Core;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace LazyCat.Controls;

public sealed record FileGridRow(FileEntry[] Entries, string GroupTitle = "", bool IsCollapsed = false)
{
    public bool HasGroupTitle => GroupTitle.Length > 0;
    public string Chevron => IsCollapsed ? "M 1,0 L 6,5 L 1,10" : "M 0,2 L 5,7 L 10,2";
}

// Virtualize rows, retaining the familiar grid while creating only viewport controls.
public partial class FileGrid : UserControl
{
    private IReadOnlyList<FileEntry> entries = Array.Empty<FileEntry>();
    private IReadOnlyList<FileGridRow> rows = Array.Empty<FileGridRow>();
    private IReadOnlyList<FileEntry> layoutSource = Array.Empty<FileEntry>();
    private CancellationTokenSource? layoutCancellation;
    private int layoutVersion;
    private int entriesVersion;
    private readonly HashSet<(ContentGroupField Field, string Title)> collapsedGroups = new();
    private int requestedColumns = 1;
    public Task LayoutCompletion { get; private set; } = Task.CompletedTask;
    private Dictionary<FileEntry, (int Index, int Row, int Column)> positions = new();
    private double[] rowBottoms = Array.Empty<double>();
    private Rect? lastDragRectangle;
    private int columns = 1;
    private bool updateQueued;
    private int scrollRequest;
    private Action? returnedSelectionReveal;
    private bool returnedRevealQueued;
    private Dictionary<FileEntry, double> nameHeights = new();
    private double[] rowHeights = Array.Empty<double>();
    private int layoutSide = 190;
    public ContentGroupField GroupField { get; private set; }
    public bool GroupDescending { get; private set; }
    public ThumbnailSize ThumbnailSize { get; private set; } = ThumbnailSize.Small;
    public int ThumbnailWidth { get; private set; } = 190;
    public int ThumbnailHeight { get; private set; } = 190;
    public int ThumbnailSide => ThumbnailWidth; // Legacy width-based geometry consumers.
    private bool suppressDoubleTap;
    private FileEntry? lastPressedEntry;
    private FileEntry? selectedEntry;
    public FileEntry? SelectedEntry
    {
        get => selectedEntry;
        private set
        {
            if (ReferenceEquals(selectedEntry, value)) return;
            selectedEntry?.SetCurrent(false);
            selectedEntry = value;
            selectedEntry?.SetCurrent(true);
        }
    }
    private Window? selectionWindow;
    private void SelectionWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // Activated is raised before IsActive becomes true in Avalonia 11.3.
        // Observe the committed state so returning to the app restores the fill.
        if (e.Property == WindowBase.IsActiveProperty) UpdateSelectionActivity();
    }
    private void UpdateSelectionActivity() =>
        Classes.Set("selection-active", IsKeyboardFocusWithin && selectionWindow?.IsActive == true);
    private void AttachSelectionWindow()
    {
        selectionWindow = TopLevel.GetTopLevel(this) as Window;
        if (selectionWindow is not null)
        {
            selectionWindow.PropertyChanged += SelectionWindowPropertyChanged;
        }
        UpdateSelectionActivity();
    }
    private void DetachSelectionWindow()
    {
        if (selectionWindow is not null)
        {
            selectionWindow.PropertyChanged -= SelectionWindowPropertyChanged;
        }
        selectionWindow = null;
        UpdateSelectionActivity();
    }
    private readonly HashSet<FileEntry> selectedEntries = new();
    private FileEntry? selectionAnchor;
    private Point? dragStart;
    private Point dragPoint;
    private Point contentOrigin;
    private ScrollViewer? dragScroll;
    private IPointer? dragPointer;
    private HashSet<FileEntry> dragOriginal = new();
    private bool dragAdditive;
    private bool dragging;
    private readonly DispatcherTimer dragTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    public IReadOnlyCollection<FileEntry> SelectedEntries => selectedEntries;
    public bool IsSelectingRectangle => dragStart is not null;
    public event EventHandler? EntrySelectionChanged;
    public event EventHandler? EntryActivated;
    public event Action<IReadOnlyList<FileEntry>>? VisibleEntriesChanged;

    public FileGrid()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => AttachSelectionWindow();
        DetachedFromVisualTree += (_, _) => DetachSelectionWindow();
        PropertyChanged += (_, e) => { if (e.Property == IsKeyboardFocusWithinProperty) UpdateSelectionActivity(); };
        SizeChanged += (_, _) => { Reflow(); QueueVisibleUpdate(); };
        RowsList.ContainerPrepared += (_, _) => {QueueVisibleUpdate();QueueReturnedSelectionReveal();};
        RowsList.ContainerClearing += (_, _) => QueueVisibleUpdate();
        RowsList.AddHandler(ScrollViewer.ScrollChangedEvent, (_, e) =>
        {
            QueueVisibleUpdate();
            if(e.ExtentDelta!=default||e.ViewportDelta!=default)QueueReturnedSelectionReveal();
        }, RoutingStrategies.Bubble);
        AddHandler(PointerWheelChangedEvent,(_,_)=>returnedSelectionReveal=null,RoutingStrategies.Tunnel);
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) { if (!IsVisible) {EndDrag();returnedSelectionReveal=null;} QueueVisibleUpdate(); } };
        KeyDown += HandleGridKeys;
        AddHandler(PointerPressedEvent, BeginDrag, RoutingStrategies.Tunnel);
        PointerMoved += DragMoved;
        PointerReleased += DragReleased;
        PointerCaptureLost += (_, _) => EndDrag();
        DoubleTapped += (_, e) =>
        {
            if (e.Handled || suppressDoubleTap) return;
            if (e.Source is Visual editorVisual && editorVisual.GetVisualAncestors().Prepend(editorVisual).OfType<TextBox>().Any()) return;
            var hit = this.InputHitTest(e.GetPosition(this)) as Visual;
            var entry = lastPressedEntry is not null && entries.Contains(lastPressedEntry) ? lastPressedEntry
                : hit?.GetVisualAncestors().Prepend(hit).OfType<Control>().Select(control => control.DataContext).OfType<FileEntry>().FirstOrDefault();
            if (entry is not null) { Select(entry); EntryActivated?.Invoke(this, EventArgs.Empty); e.Handled = true; }
        };
        DetachedFromVisualTree += (_, _) => { returnedSelectionReveal=null;EndDrag(); layoutCancellation?.Cancel(); };
        dragTimer.Tick += (_, _) => UpdateDrag(autoScroll: true);
    }

    public sealed class PreparedNames
    {
        internal PreparedNames(int side, Dictionary<FileEntry, double> heights) { Side = side; Heights = heights; }
        internal int Side { get; }
        internal Dictionary<FileEntry, double> Heights { get; }
    }

    // Text shaping stays on the UI thread, but large directories yield between bounded batches.
    // The resulting heights replace the existing layout metadata; they are not a second cache.
    public async Task<PreparedNames> PrepareNamesAsync(IReadOnlyList<FileEntry> value, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var side = ThumbnailSide;
            var heights = new Dictionary<FileEntry, double>(value.Count);
            var batch = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < value.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (side != ThumbnailSide) break;
                heights.Add(value[i], MeasureName(value[i], side));
                if ((i + 1) % 64 == 0 || batch.ElapsedMilliseconds >= 4)
                {
                    await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background, token);
                    batch.Restart();
                }
            }
            token.ThrowIfCancellationRequested();
            if (side == ThumbnailSide) return new(side, heights);
        }
    }

    public void SetEntries(IReadOnlyList<FileEntry> value, PreparedNames? prepared = null)
    {
        returnedSelectionReveal=null;entriesVersion++;
        EndDrag();
        Select(null);
        layoutSource = value;
        collapsedGroups.Clear();
        lastPressedEntry = null;
        nameHeights = prepared is not null && prepared.Side == ThumbnailSide
            ? prepared.Heights : new();
        Reflow(force: true);
        // ScrollIntoView can retain the old offset while the grid/panel is hidden.
        if (RowsList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
            scroll.Offset = default;
        QueueScroll(default);
    }

    private void Reflow(bool force = false)
    {
        var next = GridLayout.Columns(Bounds.Width, ThumbnailSide);
        if (!force && next == requestedColumns) return;
        EndDrag();
        requestedColumns = next;
        layoutCancellation?.Cancel();
        layoutCancellation?.Dispose();
        layoutCancellation = new();
        LayoutCompletion = ReflowAsync(layoutSource, next, ++layoutVersion, layoutCancellation.Token);
    }

    public void CancelPendingLayout()
    {
        layoutCancellation?.Cancel();
        layoutVersion++;
        requestedColumns = columns;
    }

    public async Task WaitForLayoutAsync()
    {
        Task pending;
        do { pending = LayoutCompletion; await pending; }
        while (!ReferenceEquals(pending, LayoutCompletion));
    }

    private async Task ReflowAsync(IReadOnlyList<FileEntry> source, int nextColumns, int version, CancellationToken token)
    {
        try
        {
            // Snapshot the reference order on the UI thread before yielding; file
            // operations may mutate the caller's list while preparation is pending.
            source = source as FileEntry[] ?? source.ToArray();
            var side = ThumbnailSide;
            var previewHeight = ThumbnailHeight;
            var field = GroupField;
            var descending = GroupDescending;
            var collapsed = collapsedGroups.ToHashSet();
            var large = source.Count > 128;
            if (large) await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background, token);
            token.ThrowIfCancellationRequested();
            var groups = large ? await Task.Run(() => ContentGrouping.Groups(
                source, entry => entry.Item, field, descending: descending), token)
                : ContentGrouping.Groups(source, entry => entry.Item, field, descending: descending);
            token.ThrowIfCancellationRequested();
            var result = new List<FileGridRow>();
            var nextPositions = new Dictionary<FileEntry, (int Index, int Row, int Column)>(source.Count);
            var bottoms = new List<double>();
            var ordered = new List<FileEntry>(source.Count);
            var heights = nameHeights;
            var ordinal = 0;
            var nextHeights = new List<double>();
            var batch = System.Diagnostics.Stopwatch.StartNew();
            var y = 0d;
            foreach (var group in groups)
            {
                if (field != ContentGroupField.None && collapsed.Contains((field, group.Title)))
                {
                    result.Add(new FileGridRow(Array.Empty<FileEntry>(), group.Title, true));
                    y += 32;
                    bottoms.Add(y);
                    nextHeights.Add(0);
                    continue;
                }
                var firstRow = true;
                foreach (var chunk in group.Items.Chunk(nextColumns))
                {
                    token.ThrowIfCancellationRequested();
                    var rowEntries = chunk;
                    var title = firstRow ? group.Title : "";
                    if (title.Length > 0) y += 32;
                    var nameHeight = 0d;
                    foreach (var entry in rowEntries)
                    {
                        if (!heights.TryGetValue(entry, out var measured)) { measured = MeasureName(entry, side); heights.Add(entry, measured); }
                        nameHeight = Math.Max(nameHeight, measured);
                    }
                    var height = Math.Max(previewHeight + 64, nameHeight + previewHeight + 22);
                    for (var col = 0; col < rowEntries.Length; col++)
                    {
                        // The checkbox has a dedicated 32-pixel column outside the selected tile.
                        nextPositions[rowEntries[col]] = (ordinal++, result.Count, col);
                        ordered.Add(rowEntries[col]);
                    }
                    result.Add(new FileGridRow(rowEntries, title));
                    bottoms.Add(y + 8 + height);
                    nextHeights.Add(height);
                    y += height + 16;
                    firstRow = false;
                    if (large && (result.Count % 32 == 0 || batch.ElapsedMilliseconds >= 4))
                    {
                        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background, token);
                        batch.Restart();
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            if (version != layoutVersion) return;
            // Publish one complete layout. Preparation never changes the visible tiles.
            IReadOnlyList<FileEntry> nextEntries = ordered;
            foreach (var entry in nextEntries)
            {
                entry.SetThumbnailDimensions(side, previewHeight);
                entry.SetTileHeight(nextHeights[nextPositions[entry].Row]);
            }
            columns = nextColumns;
            foreach (var removed in heights.Keys.Where(entry => !nextPositions.ContainsKey(entry)).ToArray()) heights.Remove(removed);
            nameHeights = heights;
            rowHeights = nextHeights.ToArray(); layoutSide = side;
            positions = nextPositions;
            rowBottoms = bottoms.ToArray();
            rows = result;
            entries = nextEntries;
            var hiddenSelection = selectedEntries.Where(entry => !nextPositions.ContainsKey(entry)).ToArray();
            foreach (var entry in hiddenSelection) { selectedEntries.Remove(entry); entry.SetSelected(false); }
            if (SelectedEntry is { } current && !nextPositions.ContainsKey(current))
                SelectedEntry = entries.FirstOrDefault(selectedEntries.Contains);
            if (selectionAnchor is { } anchor && !nextPositions.ContainsKey(anchor)) selectionAnchor = SelectedEntry;
            if (hiddenSelection.Length > 0) EntrySelectionChanged?.Invoke(this, EventArgs.Empty);
            // Discard the old panel's retained/scroll-anchor containers when rows are replaced.
            // Merely replacing ItemsSource can leave a previous row visible beside the new rows.
            RowsList.GetVisualDescendants().OfType<FileGridRowsPanel>().FirstOrDefault()?.RetireContainers();
            RowsList.ItemsPanel = new FuncTemplate<Panel?>(() => new FileGridRowsPanel());
            RowsList.ItemsSource = rows;
            RevealReturnedSelection();
            QueueVisibleUpdate();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private bool TryGetTileBounds(FileEntry entry, out Rect bounds)
    {
        if (!positions.TryGetValue(entry, out var slot) || slot.Row >= rowBottoms.Length)
        { bounds = default; return false; }
        var height = rowHeights[slot.Row];
        bounds = new Rect(40 + slot.Column * (layoutSide + 64), rowBottoms[slot.Row] - height, layoutSide + 16, height);
        return true;
    }
    private Rect TileBounds(FileEntry entry) => TryGetTileBounds(entry, out var bounds) ? bounds : throw new KeyNotFoundException();
    // Diagnostic snapshot only: production keeps row geometry rather than a Rect per item.
    private Dictionary<FileEntry, Rect> TileBoundsSnapshot => positions.Keys.ToDictionary(entry => entry, TileBounds);

    public void Select(FileEntry? entry, bool updateBrowsing = true)
    {
        if (SelectedEntry == entry && selectedEntries.Count == (entry is null ? 0 : 1)) return;
        returnedSelectionReveal=null;
        foreach (var selected in selectedEntries) selected.SetSelected(false);
        selectedEntries.Clear();
        SelectedEntry = entry;
        selectionAnchor = entry;
        if (entry is not null) selectedEntries.Add(entry);
        SelectedEntry?.SetSelected(true);
        if (updateBrowsing)
        {
            RevealSelection();
            EntrySelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void SelectAll()
    {
        selectedEntries.Clear();
        foreach (var entry in entries) { selectedEntries.Add(entry); entry.SetSelected(true); }
        SelectedEntry ??= entries.FirstOrDefault();
        selectionAnchor ??= SelectedEntry;
        EntrySelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ReorderEntries(IReadOnlyList<FileEntry> value)
    {
        EndDrag();
        layoutSource = value;
        Reflow(force: true);
    }

    public void SetGrouping(ContentGroupField field, bool descending = false, bool reflow = true)
    {
        GroupField = field;
        GroupDescending = descending;
        if (reflow) Reflow(force: true);
    }

    private void GroupHeaderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: FileGridRow row } && row.HasGroupTitle && GroupField != ContentGroupField.None)
        {
            var relative = GroupHeaderViewportTop(row.GroupTitle);
            var key = (GroupField, row.GroupTitle);
            if (!collapsedGroups.Add(key)) collapsedGroups.Remove(key);
            lastPressedEntry = null;
            Reflow(force: true);
            _ = RestoreGroupAnchorAsync(LayoutCompletion, layoutVersion, row.GroupTitle, relative);
        }
        e.Handled = true;
    }

    private void GroupHeaderDoubleTapped(object? sender, TappedEventArgs e) => e.Handled = true;

    private double GroupHeaderViewportTop(string title)
    {
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].GroupTitle == title && RowsList.ContainerFromIndex(i) is ListBoxItem container
                && container.IsArrangeValid
                && RowsList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll
                && container.TranslatePoint(default, scroll) is { } point)
                return point.Y;
        return GroupHeaderTop(title) - ScrollOffset.Y;
    }

    private double GroupHeaderTop(string title)
    {
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].GroupTitle == title)
                return rowBottoms[i] - (rows[i].IsCollapsed ? 32 : rowHeights[i] + 40);
        return 0;
    }

    private async Task RestoreGroupAnchorAsync(Task layout, int version, string title, double relative)
    {
        await layout;
        if (version != layoutVersion) return;
        scrollRequest++;
        Action? restore = null;
        restore = () =>
        {
            void Done() { if (ReferenceEquals(returnedSelectionReveal, restore)) returnedSelectionReveal = null; }
            if (version != layoutVersion || !IsVisible) { Done(); return; }
            var index = Enumerable.Range(0, rows.Count).FirstOrDefault(i => rows[i].GroupTitle == title, -1);
            if (index < 0) { Done(); return; }
            if (RowsList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroll) return;
            var container = RowsList.ContainerFromIndex(index) as ListBoxItem;
            if (container is null || !ReferenceEquals(container.Content, rows[index]) || !container.IsArrangeValid
                || container.TranslatePoint(default, scroll) is not { } point)
            { RowsList.ScrollIntoView(index); return; }
            var offset = Math.Clamp(scroll.Offset.Y + point.Y - relative, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
            if (Math.Abs(scroll.Offset.Y - offset) < 1) { Done(); return; }
            scroll.Offset = new Vector(scroll.Offset.X, offset);
        };
        returnedSelectionReveal = restore;
        QueueReturnedSelectionReveal();
    }

    public void SetThumbnailSize(ThumbnailSize size)
    {
        if (!Enum.IsDefined(size)) throw new ArgumentOutOfRangeException(nameof(size));
        size = ThumbnailSizes.Normalize(size);
        if (size == ThumbnailSize.Custom) return;
        var side = ThumbnailSizes.Side(size);
        SetThumbnailDimensions(new(side, side), size);
    }

    public void SetThumbnailDimensions(ThumbnailDimensions dimensions, ThumbnailSize size = ThumbnailSize.Custom)
    {
        if (!dimensions.IsValid) throw new ArgumentOutOfRangeException(nameof(dimensions));
        if (ThumbnailSize == size && ThumbnailWidth == dimensions.Width && ThumbnailHeight == dimensions.Height) return;
        var offset = ScrollOffset.Y;
        // Anchor the first visible item even when there is no selection or it is offscreen.
        var anchor = entries.FirstOrDefault(entry => TryGetTileBounds(entry, out var bounds) && bounds.Bottom > offset);
        var relative = anchor is not null ? TileBounds(anchor).Y - offset : 0;
        ThumbnailSize = size;
        ThumbnailWidth = dimensions.Width; ThumbnailHeight = dimensions.Height;
        nameHeights.Clear();
        Reflow(force: true);
        _ = RestoreSizeAnchorAsync(LayoutCompletion, layoutVersion, anchor, relative);
    }

    private async Task RestoreSizeAnchorAsync(Task layout, int version, FileEntry? anchor, double relative)
    {
        await layout;
        if (version == layoutVersion && anchor is not null && TryGetTileBounds(anchor, out var nextBounds))
            QueueScroll(new Vector(0, Math.Max(0, nextBounds.Y - relative)));
    }

    public Vector ScrollOffset => RowsList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.Offset ?? default;
    private void QueueReturnedSelectionReveal()
    {
        if(returnedSelectionReveal is null||returnedRevealQueued)return;
        returnedRevealQueued=true;
        Dispatcher.UIThread.Post(()=>
        {returnedRevealQueued=false;returnedSelectionReveal?.Invoke();},DispatcherPriority.Loaded);
    }
    public void RevealReturnedSelection()
    {
        var target=SelectedEntry;
        if(target is null)return;
        var version=entriesVersion;scrollRequest++;
        Action? reveal=null;
        reveal=()=>
        {
            void Done(){if(ReferenceEquals(returnedSelectionReveal,reveal))returnedSelectionReveal=null;}
            if(!IsVisible||target!=SelectedEntry||version!=entriesVersion){Done();return;}
            if(!positions.TryGetValue(target,out var slot)
                ||RowsList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroll)return;
            // Let the virtualizer resolve an item index using its current rows;
            // an offset derived before its new extent commits will be coerced.
            var container=RowsList.ContainerFromIndex(slot.Row) as ListBoxItem;
            var tile=container?.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(border=>ReferenceEquals(border.DataContext,target)&&border.Width==target.TileWidth);
            if(container is null||!ReferenceEquals(container.Content,rows[slot.Row])||!container.IsArrangeValid
                ||tile is null||!tile.IsArrangeValid||tile.TranslatePoint(default,scroll) is not { } point)
            {RowsList.ScrollIntoView(slot.Row);return;}
            if(point.Y>=-1&&point.Y+tile.Bounds.Height<=scroll.Viewport.Height+1
                ||tile.Bounds.Height>scroll.Viewport.Height&&point.Y<=0&&point.Y+tile.Bounds.Height>=scroll.Viewport.Height)
            {Done();return;}
            var offset=scroll.Offset.Y+point.Y+(tile.Bounds.Height-scroll.Viewport.Height)/2;
            scroll.Offset=new Vector(scroll.Offset.X,Math.Clamp(offset,0,Math.Max(0,scroll.Extent.Height-scroll.Viewport.Height)));
            // Keep the intent until the tile is actually arranged. Extent changes
            // and container preparation retry it without forcing window layout.
        };
        returnedSelectionReveal=reveal;
        reveal();QueueReturnedSelectionReveal();
    }

    public void RestoreView(IEnumerable<ContentLocation> locations, Vector offset)
    {
        var targets = locations.ToHashSet();
        SetSelection(entries.Where(entry => targets.Contains(entry.Location)).ToHashSet());
        QueueScroll(offset);
    }

    private void QueueScroll(Vector offset)
    {
        returnedSelectionReveal=null;
        var expectedEntries = entries;
        var expectedRequest = ++scrollRequest;
        Dispatcher.UIThread.Post(() =>
        {
            if (expectedRequest != scrollRequest || !ReferenceEquals(expectedEntries, entries)) return;
            if (RowsList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
                scroll.Offset = new Vector(Math.Clamp(offset.X, 0, Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width)),
                    Math.Clamp(offset.Y, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
            QueueVisibleUpdate();
        }, DispatcherPriority.Loaded);
    }

    private static double MeasureName(FileEntry entry, int side)
    {
        using var layout = new TextLayout(entry.DisplayName, Typeface.Default, 12, Brushes.White,
            textWrapping: TextWrapping.Wrap, maxWidth: side);
        return Math.Ceiling(layout.Height) + (entry.ShowSearchFolder ? 18 : 0);
    }

    public void SelectWithModifiers(FileEntry entry, KeyModifiers modifiers)
    {
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if ((modifiers & KeyModifiers.Shift) != 0)
        {
            var anchor = selectionAnchor ?? SelectedEntry ?? entry;
            var start = positions.TryGetValue(anchor, out var a) ? a.Index : -1;
            var end = positions.TryGetValue(entry, out var b) ? b.Index : -1;
            if (start < 0 || end < 0) return;
            if ((modifiers & command) == 0)
            {
                foreach (var old in selectedEntries) old.SetSelected(false);
                selectedEntries.Clear();
            }
            for (var i = Math.Min(start, end); i <= Math.Max(start, end); i++)
            { selectedEntries.Add(entries[i]); entries[i].SetSelected(true); }
            selectionAnchor = anchor;
            SelectedEntry = entry;
            RevealSelection();
            EntrySelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        else if ((modifiers & command) != 0) ToggleSelection(entry);
        else Select(entry);
    }

    public void ToggleSelection(FileEntry entry)
    {
        if (selectedEntries.Remove(entry)) entry.SetSelected(false);
        else { selectedEntries.Add(entry); entry.SetSelected(true); }
        SelectedEntry = selectedEntries.Contains(entry) ? entry : entries.FirstOrDefault(selectedEntries.Contains);
        selectionAnchor = entry;
        EntrySelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SelectionCheckClick(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: FileEntry entry } check)
        {
            ToggleSelection(entry);
            check.SetCurrentValue(Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty, entry.IsSelected);
            Focus();
        }
        e.Handled = true;
    }

    private void SelectionCheckDoubleTapped(object? sender, TappedEventArgs e) => e.Handled = true;

    private void RevealSelection()
    {
        if (SelectedEntry is null) return;
        scrollRequest++;
        if (positions.TryGetValue(SelectedEntry, out var position)) RowsList.ScrollIntoView(position.Row);
    }

    private int IndexOfSelection()
    {
        return SelectedEntry is not null && positions.TryGetValue(SelectedEntry, out var position) ? position.Index : -1;
    }

    private void HandleGridKeys(object? sender, KeyEventArgs e)
    {
        if (e.Source is Visual visual && visual.GetVisualAncestors().Prepend(visual).OfType<TextBox>().Any()) return;
        if (e.Key == Key.Escape && dragStart is not null)
        { SetSelection(dragOriginal); EndDrag(); e.Handled = true; return; }
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (!e.Handled && e.Key == Key.A && e.KeyModifiers == command)
        { SelectAll(); e.Handled = true; return; }
        if (e.Handled) return;
        if (e.Key == Key.Space && SelectedEntry is { } current)
        { ToggleSelection(current); e.Handled = true; return; }
        if ((e.KeyModifiers & ~(command | KeyModifiers.Shift)) != 0) return;
        if (e.KeyModifiers == command) return;
        var index = IndexOfSelection();
        int VerticalTarget(int delta)
        {
            if (SelectedEntry is null || !positions.TryGetValue(SelectedEntry, out var position)) return entries.Count == 0 ? -1 : 0;
            var rowIndex = position.Row + delta;
            while (rowIndex >= 0 && rowIndex < rows.Count && rows[rowIndex].Entries.Length == 0) rowIndex += delta;
            if (rowIndex < 0 || rowIndex >= rows.Count) return position.Index;
            var targetRow = rows[rowIndex];
            return positions[targetRow.Entries[Math.Min(position.Column, targetRow.Entries.Length - 1)]].Index;
        }
        var target = e.Key switch
        {
            Key.Left => GridLayout.Move(index, -1, entries.Count),
            Key.Right => GridLayout.Move(index, 1, entries.Count),
            Key.Up => VerticalTarget(-1),
            Key.Down => VerticalTarget(1),
            Key.Home => entries.Count == 0 ? -1 : 0,
            Key.End => entries.Count - 1,
            _ => -2
        };
        if (target == -2) return;
        e.Handled = true;
        if (target >= 0) SelectWithModifiers(entries[target], e.KeyModifiers);
    }

    private void TilePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual editorVisual && editorVisual.GetVisualAncestors().Prepend(editorVisual).OfType<TextBox>().Any()) return;
        if (sender is Control { DataContext: FileEntry entry } tile)
        {
            var point = e.GetCurrentPoint(tile);
            if (point.Properties.IsRightButtonPressed)
            {
                return;
            }
            if (!point.Properties.IsLeftButtonPressed) return;
            // Let the checkbox own its click; selecting the tile here would erase other checks.
            if (e.Source is Avalonia.Visual visual && (visual is CheckBox || visual.GetVisualAncestors().OfType<CheckBox>().Any())) return;
            SelectWithModifiers(entry, e.KeyModifiers);
            Focus();
            e.Handled = true;
        }
    }

    private void TileDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual visual && visual.GetVisualAncestors().Prepend(visual).OfType<TextBox>().Any()) return;
        if (suppressDoubleTap) { e.Handled = true; return; }
        if (sender is Control { DataContext: FileEntry entry })
        {
            Select(entry);
            EntryActivated?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }

    private void BeginDrag(object? sender, PointerPressedEventArgs e)
    {
        returnedSelectionReveal=null;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var ancestors = e.Source is Visual source ? source.GetVisualAncestors().Prepend(source).OfType<Control>().ToArray() : Array.Empty<Control>();
        if (ancestors.Any(control => control is ScrollBar or Button or CheckBox or TextBox)) return;
        var pressedEntry = ancestors.Select(control => control.DataContext).OfType<FileEntry>().FirstOrDefault();
        lastPressedEntry = pressedEntry;
        dragScroll = RowsList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (dragScroll is null) return;
        var tile = RowsList.GetVisualDescendants().OfType<Border>().FirstOrDefault(control => control.DataContext is FileEntry && control.Width == ThumbnailSide + 16);
        if (tile?.DataContext is FileEntry first && tile.TranslatePoint(default, this) is { } position)
        {
            var bounds = TileBounds(first);
            contentOrigin = position + new Vector(-bounds.X, dragScroll.Offset.Y - bounds.Y);
        }
        else contentOrigin = default;
        dragOriginal = selectedEntries.ToHashSet();
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        dragAdditive = (e.KeyModifiers & (command | KeyModifiers.Shift)) != 0;
        dragPoint = e.GetPosition(this);
        dragStart = dragPoint + new Vector(0, dragScroll.Offset.Y);
        dragging = false;
        suppressDoubleTap = false;
        dragPointer = e.Pointer;
        dragPointer.Capture(this);
        if (pressedEntry is not null) SelectWithModifiers(pressedEntry, e.KeyModifiers);
        else if (!dragAdditive) Select(null);
        Focus();
        e.Handled = true;
    }

    private void DragMoved(object? sender, PointerEventArgs e)
    {
        if (dragStart is null) return;
        dragPoint = e.GetPosition(this);
        UpdateDrag(autoScroll: false);
        if (dragging) dragTimer.Start();
        e.Handled = true;
    }

    private void DragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (dragStart is null || e.InitialPressMouseButton != MouseButton.Left) return;
        dragPoint = e.GetPosition(this);
        UpdateDrag(autoScroll: false);
        EndDrag();
        e.Handled = true;
    }

    private void UpdateDrag(bool autoScroll)
    {
        if (dragStart is not { } start || dragScroll is null) return;
        var point = new Point(Math.Clamp(dragPoint.X, 0, Bounds.Width), Math.Clamp(dragPoint.Y, 0, Bounds.Height));
        var end = point + new Vector(0, dragScroll.Offset.Y);
        if (!dragging && Math.Abs(end.X - start.X) + Math.Abs(end.Y - start.Y) < 4) return;
        dragging = true;
        if (autoScroll)
        {
            var delta = dragPoint.Y < 24 ? -16 : dragPoint.Y > Bounds.Height - 24 ? 16 : 0;
            if (delta != 0)
            {
                dragScroll.Offset = new Vector(0, Math.Clamp(dragScroll.Offset.Y + delta, 0, Math.Max(0, dragScroll.Extent.Height - dragScroll.Viewport.Height)));
                end = point + new Vector(0, dragScroll.Offset.Y);
            }
        }
        var rectangle = new Rect(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
        if (rectangle == lastDragRectangle) return;
        lastDragRectangle = rectangle;
        var visibleStart = start - new Vector(0, dragScroll.Offset.Y);
        var overlay = new Rect(Math.Min(visibleStart.X, point.X), Math.Min(visibleStart.Y, point.Y), Math.Abs(point.X - visibleStart.X), Math.Abs(point.Y - visibleStart.Y));
        Canvas.SetLeft(SelectionRectangle, overlay.X);
        Canvas.SetTop(SelectionRectangle, overlay.Y);
        SelectionRectangle.Width = overlay.Width;
        SelectionRectangle.Height = overlay.Height;
        SelectionRectangle.IsVisible = true;
        var selection = dragAdditive ? dragOriginal.ToHashSet() : new HashSet<FileEntry>();
        // Row bottoms are monotonic even with variable names and group headers.
        var low = 0; var high = rowBottoms.Length;
        var top = rectangle.Top - contentOrigin.Y;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (rowBottoms[middle] < top) low = middle + 1; else high = middle;
        }
        for (var row = low; row < rows.Count; row++)
        {
            if (rows[row].Entries.Length == 0) continue;
            if (TileBounds(rows[row].Entries[0]).Top + contentOrigin.Y > rectangle.Bottom) break;
            foreach (var entry in rows[row].Entries)
            {
                var bounds = TileBounds(entry);
                var tile = new Rect(contentOrigin.X + bounds.X, contentOrigin.Y + bounds.Y, bounds.Width, bounds.Height);
                if (rectangle.Intersects(tile)) selection.Add(entry);
            }
        }
        SetSelection(selection);
    }

    private void SetSelection(HashSet<FileEntry> value)
    {
        if (selectedEntries.SetEquals(value)) return;
        foreach (var old in selectedEntries.Except(value)) old.SetSelected(false);
        foreach (var added in value.Except(selectedEntries)) added.SetSelected(true);
        selectedEntries.Clear();
        selectedEntries.UnionWith(value);
        SelectedEntry = value.Count == 0 ? null : value.MinBy(entry => positions[entry].Index);
        selectionAnchor = SelectedEntry;
        EntrySelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EndDrag()
    {
        dragTimer.Stop();
        suppressDoubleTap |= dragging;
        dragStart = null;
        lastDragRectangle = null;
        dragging = false;
        SelectionRectangle.IsVisible = false;
        var pointer = dragPointer;
        dragPointer = null;
        if (pointer?.Captured == this) pointer.Capture(null);
    }

    public void RefreshVisibleEntries() => QueueVisibleUpdate();

    private void QueueVisibleUpdate()
    {
        if (updateQueued) return;
        updateQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            updateQueued = false;
            var scroll = RowsList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            var presenter = scroll?.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>().FirstOrDefault();
            // Realized rows include the virtualizer's offscreen buffer. Only the
            // preview boxes intersecting the actual viewport should request images.
            var visible = IsVisible && presenter is not null
                ? RowsList.GetRealizedContainers().OfType<ListBoxItem>()
                    .SelectMany(container => container.GetVisualDescendants().OfType<Grid>())
                    .Where(box => box.Classes.Contains("preview-box")
                        && box.TranslatePoint(default, presenter) is { } point
                        && new Rect(point, box.Bounds.Size).Intersects(new Rect(presenter.Bounds.Size)))
                    .Select(box => (FileEntry)box.DataContext!).ToArray()
                : Array.Empty<FileEntry>();
            VisibleEntriesChanged?.Invoke(visible);
        }, DispatcherPriority.Background);
    }
}
