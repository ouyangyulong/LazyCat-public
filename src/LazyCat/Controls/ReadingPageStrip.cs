using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed class ReadingPageStrip : ScrollViewer
{
    private readonly Canvas paper = new();
    private readonly LatestWorkQueue work = new();
    private readonly Dictionary<int, Leaf> leaves = [];
    private readonly Dictionary<int, ReadingImageSize> sizes = [];
    private readonly List<Row> rows = [];
    private ReadingSession? session;
    private IReadOnlyList<ContentItem> pages = [];
    private ContentSources? contentSources;
    private ReadingPageCache? cache;
    private Func<ContentItem, PageDecodeSize, CancellationToken, Task<PageBitmapLease>>? readPage;
    private Size measured;
    private double leafWidth;
    private bool wide, rtl, horizontal, posted, arranging;
    private ReadingGroup reported = ReadingGroup.Empty;
    private PageDecodeSize preparedSize;
    private int direction = 1;
    private (int First, int Last, int Direction, PageDecodeSize Size, bool UnderPressure)? requested;
    private int? requestedAnchor;

    private sealed class Leaf
    {
        public Image Image { get; } = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false };
        public PageBitmapLease? Lease { get; set; }
        public Border? Vacant { get; set; }
        public AnimatedImagePlayback? Playback { get; set; }
        public ResourceLease<Bitmap>? Frame { get; set; }
    }

    private readonly record struct Row(ReadingGroup Group, double Start, double Height, double Width, double Scale, bool Side);

    internal double ViewportLength => horizontal ? Viewport.Width : Viewport.Height;
    internal bool Leftward => rtl;
    private double MaximumOffset => Math.Max(0, horizontal ? Extent.Width - Viewport.Width : Extent.Height - Viewport.Height);
    // ScrollViewer measures from the physical left. The page groups stay in reading order.
    private double ReadingOffset => horizontal ? rtl ? MaximumOffset - Offset.X : Offset.X : Offset.Y;
    private double Length(Row row) => horizontal ? row.Width : row.Height;
    private double End(Row row) => row.Start + Length(row) + ReadingScrollWindow.PaperGap;

    // A round trip through the mirrored offset can land just before a group boundary.
    private int GroupIndexAt(double offset) => FindRowIndex(row => End(row) > offset + (horizontal ? .001 : 0));

    internal long Sequence { get; private set; } = -1;
    internal int RealizedPages => leaves.Count(leaf => leaf.Value.Lease is not null);
    internal IEnumerable<(int Page, Image Image)> PageImages => leaves
        .Where(pair => pair.Value.Lease is { } lease && !FilePlaceholderPages.IsPlaceholder(lease.Bitmap))
        .Select(pair => (pair.Key, pair.Value.Image));
    internal bool IsAnimatedPage(int page) => leaves.TryGetValue(page, out var leaf) && AnimatedImageInfo.IsAnimated(leaf.Lease?.Bitmap);
    internal event Action<int>? PositionChanged;
    internal event Action? PageVisualsChanged;

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    public ReadingPageStrip()
    {
        Content = paper;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        ScrollChanged += (_, _) => { if (!arranging) QueueRefresh(); };
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!horizontal || e.KeyModifiers != KeyModifiers.None) return;
            var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? (rtl ? -e.Delta.X : e.Delta.X) : e.Delta.Y;
            ScrollPixels(-delta * 48);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    internal void Open(ReadingSession source, ContentSources sources, ReadingPageCache? pageCache,
        Func<ContentItem, PageDecodeSize, CancellationToken, Task<PageBitmapLease>> read,
        bool scrollHorizontally = false, bool? leftward = null)
    {
        var nextRtl = scrollHorizontally ? leftward ?? source.RightToLeft : source.RightToLeft;
        var start = source.Index;
        var same = Sequence == source.SequenceVersion && ReferenceEquals(session, source);
        if (same && wide == source.DoublePage && rtl == nextRtl && horizontal == scrollHorizontally)
        {
            if (At(ReadingOffset).Group.Contains(start)) return;
            Jump(start);
            return;
        }
        Clear();
        session = source;
        Sequence = source.SequenceVersion;
        pages = source.Pages;
        contentSources = sources;
        cache = pageCache;
        readPage = read;
        wide = source.DoublePage;
        rtl = nextRtl;
        horizontal = scrollHorizontally;
        HorizontalScrollBarVisibility = horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = horizontal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        requestedAnchor = start;
        QueueRefresh();
    }

    internal ContentItem? PageAt(Point position)
    {
        if (this.TranslatePoint(position, paper) is not { } point) return null;
        foreach (var (index, leaf) in leaves)
        {
            var image = leaf.Image;
            if (new Rect(Canvas.GetLeft(image), Canvas.GetTop(image), image.Width, image.Height).Contains(point))
                return pages[index];
        }
        return null;
    }

    internal void Clear()
    {
        work.Cancel();
        session = null;
        pages = [];
        readPage = null;
        contentSources = null;
        cache = null;
        Sequence = -1;
        requested = null;
        requestedAnchor = null;
        reported = ReadingGroup.Empty;
        preparedSize = default;
        direction = 1;
        foreach (var index in leaves.Keys.ToArray()) Release(index);
        sizes.Clear();
        rows.Clear();
        paper.Width = paper.Height = 0;
        Offset = default;
    }

    internal void RefreshResources()
    {
        requested = null;
        QueueRefresh();
    }

    internal void Jump(int index)
    {
        if (session is null || pages.Count == 0) return;
        requestedAnchor = Math.Clamp(index, 0, pages.Count - 1);
        requested = null;
        QueueRefresh();
    }

    internal int? AdjacentPage(int step)
    {
        if (session is null || rows.Count == 0 || step == 0) return null;
        var active = At(ReadingOffset).Group;
        var target = step < 0 ? active.Start - 1 : active.End + 1;
        return target >= 0 && target < pages.Count ? target : null;
    }

    internal void ScrollPixels(double distance) => SetReadingOffset(ReadingOffset + distance);

    private void SetReadingOffset(double offset)
    {
        var value = Math.Clamp(offset, 0, MaximumOffset);
        Offset = horizontal ? new(rtl ? MaximumOffset - value : value, 0) : new(0, value);
    }

    private void QueueRefresh()
    {
        if (posted || session is null) return;
        posted = true;
        Dispatcher.UIThread.Post(() =>
        {
            posted = false;
            Refresh();
        }, DispatcherPriority.Loaded);
    }

    private void Refresh()
    {
        if (session is null || Sequence != session.SequenceVersion || Viewport.Width < 16 || Viewport.Height < 16) return;
        var sizeChanged = measured != Viewport;
        var explicitAnchor = requestedAnchor;
        var anchor = explicitAnchor ?? (rows.Count == 0 ? session.Index : At(ReadingOffset).Group.Start);
        var offsetWithinRow = requestedAnchor is null && rows.Count != 0 ? ReadingOffset - At(ReadingOffset).Start : 0;
        if (sizeChanged || rows.Count == 0)
        {
            measured = Viewport;
            leafWidth = Math.Max(1, new ReadingViewportGeometry(measured.Width, measured.Height)
                .Inset(32,32).FitPaper(new(210,297),wide,ReadingScrollWindow.PaperGap).LeafWidth);
            requested = null;
            BuildRows(anchor, offsetWithinRow);
        }
        else if (requestedAnchor is not null) MoveViewport(RowForPage(anchor).Start);

        requestedAnchor = null;
        var firstRow = GroupIndexAt(ReadingOffset);
        var lastRow = GroupIndexAt(ReadingOffset + ViewportLength - 1);
        var first = rows[firstRow].Group;
        var last = rows[lastRow].Group;
        ReportPosition(first, explicitAnchor);
        var size = DecodeSize();
        if (size != preparedSize)
        {
            preparedSize = size;
            foreach (var index in leaves.Keys.ToArray()) Release(index);
        }
        var underPressure = ResourceBudget.Shared.UnderPressure;
        var plan = (first.Start,last.End,direction,size,underPressure);
        UpdateAnimations(first);
        if (requested == plan)
        {
            if (sizeChanged) DrawLeaves();
            return;
        }
        requested = plan;
        var visibleCount = Math.Min(ReadingPrefetchWindow.MaximumPages,last.End-first.Start+1);
        var visible = Enumerable.Range(first.Start,visibleCount).ToArray();
        var wanted = underPressure ? visible
            : ReadingScrollWindow.CandidateRows(rows.Count,firstRow,lastRow,direction,wide)
                .Select(row => rows[row].Group)
                .SelectMany(group => Enumerable.Range(group.Start,group.Count))
                .Take(ReadingPrefetchWindow.MaximumPages).ToArray();
        foreach (var index in leaves.Keys.Where(index => !wanted.Contains(index)).ToArray()) Release(index);
        foreach (var index in wanted)
        {
            if (leaves.ContainsKey(index)) continue;
            var leaf = new Leaf();
            leaves.Add(index,leaf);
            paper.Children.Add(leaf.Image);
        }
        DrawLeaves();
        var source = session;
        var version = Sequence;
        _ = work.Replace(token => PrepareAsync(source,version,size,wanted,visibleCount,token));
    }

    private void ReportPosition(ReadingGroup group, int? anchor = null)
    {
        if (session is not { } source || reported == group && (anchor is null || source.Index == anchor)) return;
        if (reported.Count > 0 && reported.Start != group.Start) direction = group.Start > reported.Start ? 1 : -1;
        reported = group;
        var preferred = anchor ?? source.Index;
        PositionChanged?.Invoke(group.Contains(preferred) ? preferred : group.Start);
    }

    private PageDecodeSize DecodeSize()
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var rowWidth = wide ? 2 * leafWidth + ReadingScrollWindow.PaperGap : leafWidth;
        return new(ReadingViewportGeometry.BucketPixels(rowWidth * scale), 8192);
    }

    private async Task PrepareAsync(ReadingSession source, long version, PageDecodeSize size, int[] wanted, int visibleCount, CancellationToken token)
    {
        var load = readPage!;
        var items = pages;
        if (cache is { } activeCache)
        {
            var window = wanted.Select(index => items[index]).ToArray();
            await Task.Run(() => activeCache.ConfigureWindow(window,visibleCount,size,token),token);
        }
        var mixed = wide ? source.MixedLayout : null;
        var geometryDirty = false;
        for (var i = 0; i < wanted.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (i >= visibleCount && ResourceBudget.Shared.UnderPressure) break;
            var index = wanted[i];
            using var urgency = ContentWorkScheduler.Use(i < visibleCount ? ContentWorkPriority.Reading : ContentWorkPriority.Prefetch);
            try
            {
                await PrepareLeafAsync(index);
                if (mixed is not null && !mixed.IsResolved(index))
                {
                    var before = mixed.GroupAt(index);
                    var wasSide = mixed.IsSideLeaf(index);
                    var group = await mixed.ResolveAsync(index, index >= wanted[0] ? 1 : -1, async (page, pending) =>
                    {
                        if (leaves.ContainsKey(page))
                        {
                            await PrepareLeafAsync(page);
                            if (leaves[page].Lease is { } retained) return Kind(retained);
                        }
                        using var borrowed = await load(items[page],size,pending);
                        return Kind(borrowed);
                    },token);
                    geometryDirty |= group != before || mixed.IsSideLeaf(index) != wasSide;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine("Continuous page: " + error.Message); }
            if (!geometryDirty || !Current()) continue;
            var row = At(ReadingOffset);
            BuildRows(row.Group.Start, ReadingOffset - row.Start);
            DrawLeaves();
            ReportPosition(At(ReadingOffset).Group);
            requested = null;
            geometryDirty = false;
        }
        if (Current()) QueueRefresh();

        bool Current() => !token.IsCancellationRequested && ReferenceEquals(session, source) && Sequence == version && source.SequenceVersion == version;
        async Task PrepareLeafAsync(int index)
        {
            if (!Current() || !leaves.TryGetValue(index, out var leaf) || leaf.Lease is not null) return;
            var lease = await load(items[index],size,token);
            if (!Current() || leaves.GetValueOrDefault(index) != leaf) { lease.Dispose(); return; }
            leaf.Lease = lease;
            leaf.Image.Source = lease.Bitmap;
            var pixels = DecodedPageInfo.Size(lease.Bitmap);
            geometryDirty |= !sizes.TryGetValue(index,out var previous) || previous != pixels;
            sizes[index] = pixels;
            PageVisualsChanged?.Invoke();
        }
        static ReadingPageKind Kind(PageBitmapLease lease) =>
            MixedReadingLayout.Classify(DecodedPageInfo.Size(lease.Bitmap),FilePlaceholderPages.IsPlaceholder(lease.Bitmap));
    }

    private void BuildRows(int anchor, double within)
    {
        if (session is not { } source || pages.Count == 0) return;
        rows.Clear();
        var start = 0d;
        for (var index = 0; index < pages.Count;)
        {
            var group = source.GroupAt(index);
            if (group.Start != index || group.Count is < 1 or > 2) group = new(index,1);
            var isSide = wide && group.Count == 1 && source.MixedLayout?.IsSideLeaf(index) == true;
            var pairWidth = leafWidth * 2 + ReadingScrollWindow.PaperGap;
            var usesWideSheet = wide && group.Count == 1 && !isSide && sizes.ContainsKey(index);
            var slot = usesWideSheet ? pairWidth : leafWidth;
            var first = SheetSize(index,slot);
            var height = group.Count == 2 ? Math.Max(first.Height, SheetSize(index + 1,leafWidth).Height) : first.Height;
            var width = group.Count == 2 || isSide ? pairWidth : slot;
            var scale = horizontal ? Math.Min(1, Math.Max(1, measured.Height - 32) / height) : 1;
            var row = new Row(group, start, height * scale, width * scale, scale, isSide);
            rows.Add(row);
            start = End(row);
            index += group.Count;
        }
        arranging = true;
        try
        {
            var extent = Math.Max(start, rows[^1].Start + ViewportLength);
            paper.Width = horizontal ? extent : measured.Width;
            paper.Height = horizontal ? measured.Height : extent;
            var row = RowForPage(anchor);
            MoveViewport(row.Start + Math.Clamp(within, 0, Math.Max(0, Length(row) + ReadingScrollWindow.PaperGap - 1)));
        }
        finally { arranging = false; }
    }

    private Size SheetSize(int page, double maximumWidth)
    {
        var ratio = sizes.TryGetValue(page,out var size) && size.Aspect > 0 ? size.Aspect : 210d/297;
        return new(maximumWidth,Math.Max(1,maximumWidth / ratio));
    }

    private void MoveViewport(double offset)
    {
        UpdateLayout();
        SetReadingOffset(offset);
    }

    private Row At(double offset) => rows.Count == 0 ? default : rows[GroupIndexAt(offset)];
    private Row RowForPage(int page) => rows[FindRowIndex(row => row.Group.End >= page)];

    private int FindRowIndex(Func<Row,bool> reached)
    {
        var left = 0;
        var right = rows.Count - 1;
        while (left < right)
        {
            var middle = left + (right-left)/2;
            if (reached(rows[middle])) right = middle;
            else left = middle + 1;
        }
        return left;
    }

    private void DrawLeaves()
    {
        foreach (var (index, leaf) in leaves)
        {
            var row = RowForPage(index);
            if (row.Group.Count == 0) continue;
            var paired = row.Group.Count == 2 || row.Side;
            var left = horizontal ? rtl ? paper.Width - row.Start - row.Width : row.Start : (measured.Width - row.Width) / 2;
            var top = horizontal ? (measured.Height - row.Height) / 2 : row.Start;
            var isRight = paired && ((index != row.Group.Start) != rtl);
            var slot = (leafWidth + ReadingScrollWindow.PaperGap) * row.Scale;
            var width = paired ? leafWidth * row.Scale : row.Width;
            var size = SheetSize(index, width);
            SetBounds(leaf.Image, left + (isRight ? slot : 0), top + (row.Height - size.Height) / 2, size.Width, size.Height);
            if (row.Side && leaf.Vacant is null)
            {
                leaf.Vacant = new Border { IsHitTestVisible = false };
                leaf.Vacant[!Border.BackgroundProperty] = new DynamicResourceExtension("LazyCatBlankPageBrush");
                paper.Children.Add(leaf.Vacant);
            }
            if (leaf.Vacant is not { } blank) continue;
            blank.IsVisible = row.Side;
            if (row.Side) SetBounds(blank, left + (isRight ? 0 : slot), top, width, row.Height);
        }
        PageVisualsChanged?.Invoke();
    }

    private void UpdateAnimations(ReadingGroup group)
    {
        var play = !ResourceBudget.Shared.UnderPressure && contentSources is not null;
        foreach (var (index,leaf) in leaves)
        {
            if (!play || !group.Contains(index))
            {
                StopAnimation(leaf);
                continue;
            }
            if (leaf.Playback is not null || leaf.Lease?.Bitmap is not { } anchor || !AnimatedImageInfo.IsAnimated(anchor)) continue;
            var page = pages[index];
            var version = AnimatedImageInfo.SourceVersion(anchor) ?? ContentDisplayIssues.Capture(page.Location);
            leaf.Playback = new AnimatedImagePlayback(contentSources!,page.Location,anchor.PixelSize,frame =>
            {
                if (leaves.GetValueOrDefault(index) != leaf || !reported.Contains(index)) return false;
                var next = ResourceLease<Bitmap>.Create(() => frame,value => value.Dispose(),
                    "animation-display",checked((long)frame.PixelSize.Width * frame.PixelSize.Height * 4));
                var previous = leaf.Frame;
                leaf.Frame = next;
                leaf.Image.Source = next.Value;
                previous?.Dispose();
                return true;
            },expectedSourceVersion:version);
        }
    }

    private static void StopAnimation(Leaf leaf)
    {
        if (leaf.Playback is null) return;
        leaf.Playback.Dispose();
        leaf.Playback = null;
        leaf.Image.Source = leaf.Lease?.Bitmap;
        leaf.Frame?.Dispose();
        leaf.Frame = null;
    }

    private static void SetBounds(Control control, double x, double y, double width, double height)
    {
        Canvas.SetLeft(control,x);
        Canvas.SetTop(control,y);
        control.Width = width;
        control.Height = height;
    }

    private void Release(int index)
    {
        var leaf = leaves[index];
        leaves.Remove(index);
        StopAnimation(leaf);
        leaf.Image.Source = null;
        paper.Children.Remove(leaf.Image);
        if (leaf.Vacant is { } blank) paper.Children.Remove(blank);
        leaf.Lease?.Dispose();
    }
}
