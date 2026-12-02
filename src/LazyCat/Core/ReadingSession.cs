namespace LazyCat.Core;

public sealed class ReadingSession
{
    private IReadOnlyList<ContentItem> pages = Array.Empty<ContentItem>();
    private ReadingLayout singleLayout = ReadingLayout.SinglePages(0);
    private ReadingLayout doubleLayout = ReadingLayout.PairedPages(0);
    public IReadOnlyList<ContentItem> Pages => pages;
    public long SequenceVersion { get; private set; }
    public int Index { get; private set; } = -1;
    public bool DoublePage { get; set; }
    private bool mixedPages;
    public bool MixedPages
    {
        get => mixedPages;
        set { if (mixedPages != value) { mixedPages = value; ResetLayouts(); } }
    }
    public MixedReadingLayout? MixedLayout { get; private set; }
    public bool RightToLeft { get; set; }
    private ReadingLayout Layout => DoublePage ? doubleLayout : singleLayout;
    public ReadingGroup Group => GroupAt(Index);
    internal ReadingGroup GroupAt(int index) =>
        DoublePage && MixedLayout is not null ? MixedLayout.GroupAt(index) : Layout.GroupAt(index);
    public int SpreadStart => Group.Start;
    public int SpreadEnd => Group.End;
    public bool CanMovePrevious => SpreadStart > 0;
    public bool CanMoveNext => SpreadEnd >= 0 && SpreadEnd + 1 < pages.Count;
    public bool MoveSpread(int direction)
    {
        if (direction == 0 || (direction < 0 ? !CanMovePrevious : !CanMoveNext)) return false;
        var target = direction < 0 ? Group.Start - 1 : Group.End + 1;
        var adjacent = GroupAt(target);
        return MoveTo(adjacent.Start);
    }

    public ContentItem[] GetSpreadPages()
    {
        var group = Group;
        var result = new ContentItem[group.Count];
        for (var i = 0; i < result.Length; i++) result[i] = pages[group.Start + i];
        return result;
    }

    // Integration point for future resolved page metadata. It changes grouping,
    // never the source order, active content identity or user's layout preference.
    public bool TrySetDoublePageLayout(ReadingLayout layout, long expectedSequenceVersion)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (expectedSequenceVersion != SequenceVersion || layout.PageCount != pages.Count) return false;
        doubleLayout = layout;
        return true;
    }
    public ContentItem? Current => Index >= 0 && Index < pages.Count ? pages[Index] : null;
    public ContentLocation? Source { get; private set; }

    public void Clear()
    {
        Source = null;
        pages = Array.Empty<ContentItem>();
        SequenceVersion++;
        ResetLayouts();
        Index = -1;
    }

    public void Open(ContentLocation source, IEnumerable<ContentItem> items, ContentLocation? selected = null, bool includeUnsupported = false)
    {
        var ordered = items.Where(item => !item.IsDirectory && !item.IsPackage
            && (includeUnsupported || FileFormats.CanReadInternally(item.Name) || !item.Location.IsLocal
                || FileFormats.CanBrowseMedia(item.Name))).ToArray();
        SetPages(source, ordered, selected);
    }

    internal void OpenPlaceholder(ContentLocation source, ContentItem item) =>
        SetPages(source, [item], item.Location);

    private void SetPages(ContentLocation source, IReadOnlyList<ContentItem> items, ContentLocation? selected)
    {
        Source = source;
        pages = items;
        SequenceVersion++;
        ResetLayouts();
        Index = pages.Count == 0 ? -1 : 0;
        if (selected is not null) Select(selected);
        MixedLayout?.Anchor(Index, isolateFirst: Index > 0);
    }

    public bool Select(ContentLocation location)
    {
        for (var i = 0; i < pages.Count; i++)
            if (pages[i].Location.Matches(location))
            { Index = i; return true; }
        return false;
    }

    public bool MoveTo(int target)
    {
        if (pages.Count == 0) return false;
        var next = Math.Clamp(target, 0, pages.Count - 1);
        if (next == Index) return false;
        Index = next;
        return true;
    }

    public void RestartPairingAt(int target)
    {
        if (!MixedPages || pages.Count == 0) return;
        MixedLayout = new(pages);
        MixedLayout.Anchor(Math.Clamp(target, 0, pages.Count - 1), isolateFirst: true);
    }

    public bool RestoreMixedLayout(MixedReadingLayout layout, IReadOnlyList<ContentItem> expectedPages)
    {
        if (!MixedPages || layout.PageCount != pages.Count || !pages.SequenceEqual(expectedPages)) return false;
        MixedLayout = layout;
        return true;
    }

    public ReadingPosition? CapturePosition() => Source is not null && Current is not null
        ? new(Source, Current.Location, Index) : null;

    private void ResetLayouts()
    {
        singleLayout = ReadingLayout.SinglePages(pages.Count);
        doubleLayout = ReadingLayout.PairedPages(pages.Count);
        MixedLayout = MixedPages ? new(pages) : null;
    }
}
