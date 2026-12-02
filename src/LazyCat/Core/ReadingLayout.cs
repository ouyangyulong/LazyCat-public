namespace LazyCat.Core;

// Indices refer to source items, not screen halves, animation faces or pixel offsets.
public readonly record struct ReadingGroup(int Start, int Count)
{
    public static ReadingGroup Empty => new(-1, 0);
    public int End => Count == 0 ? -1 : Start + Count - 1;
    public bool Contains(int index) => Count > 0 && index >= Start && index <= End;
}

// Grouping for an already ordered fixed-page sequence. Reflowable text needs a
// separate pagination layer; this type does not turn source files into text pages.
public sealed class ReadingLayout
{
    private readonly int groupSize;
    private readonly int[]? starts;
    public int PageCount { get; }

    private ReadingLayout(int pageCount, int groupSize, int[]? starts = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageCount);
        PageCount = pageCount;
        this.groupSize = groupSize;
        this.starts = starts;
    }

    // The existing single/pair layouts need no per-page map or source reads.
    public static ReadingLayout SinglePages(int pageCount) => new(pageCount, 1);
    public static ReadingLayout PairedPages(int pageCount) => new(pageCount, 2);

    // Accept complete, validated metadata only. Unknown orientation must not be
    // guessed here. Copy the boundaries so caller changes cannot alter navigation.
    public static ReadingLayout FromGroupSizes(int pageCount, IEnumerable<int> sizes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageCount);
        ArgumentNullException.ThrowIfNull(sizes);
        var boundaries = new List<int>();
        var covered = 0;
        foreach (var size in sizes)
        {
            if (size is < 1 or > 2 || size > pageCount - covered)
                throw new ArgumentException("Each group must contain one or two pages within the sequence.", nameof(sizes));
            boundaries.Add(covered);
            covered += size;
        }
        if (covered != pageCount) throw new ArgumentException("Groups must cover the complete sequence.", nameof(sizes));
        return new(pageCount, 0, boundaries.ToArray());
    }

    public ReadingGroup GroupAt(int index)
    {
        if (index < 0 || index >= PageCount) return ReadingGroup.Empty;
        if (starts is null)
        {
            var start = index / groupSize * groupSize;
            return new(start, Math.Min(groupSize, PageCount - start));
        }
        var found = Array.BinarySearch(starts, index);
        var groupIndex = found >= 0 ? found : ~found - 1;
        var end = groupIndex + 1 < starts.Length ? starts[groupIndex + 1] : PageCount;
        return new(starts[groupIndex], end - starts[groupIndex]);
    }
}
