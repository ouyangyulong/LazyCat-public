namespace LazyCat.Core;

// A scroll surface arranges groups in source order. Keep visible groups ahead of
// speculative neighbors so the adapter can enforce its own pixel or view budget.
internal static class ReadingScrollWindow
{
    public const int PaperGap = 8;
    public const int GroupsBefore = 1;
    public const int MinimumGroupsAfter = 1;
    public const int MaximumGroupsAfter = 2;

    private static readonly int[] NeighborOffsets = Enumerable.Range(1, ReadingPrefetchWindow.MaximumPages - 1)
        .SelectMany(distance => new[] { distance, -distance }).ToArray();

    // Visible rows first. A double spread reserves only its immediate neighbors;
    // single-page reading still fills spare capacity with nearby pages.
    public static IEnumerable<int> CandidateRows(int groupCount, int firstVisible, int lastVisible, int direction, bool doublePage)
    {
        for (var row = firstVisible; row <= lastVisible; row++) yield return row;
        foreach (var delta in doublePage ? ReadingPrefetchWindow.SpreadNeighbors : NeighborOffsets)
        {
            var step = direction < 0 ? -delta : delta;
            var row = (step > 0 && !doublePage ? lastVisible : firstVisible) + step;
            if (row >= 0 && row < groupCount && (row < firstVisible || row > lastVisible)) yield return row;
        }
    }

    // The native EPUB renderer runs the same policy in its own scroll viewport.
    public static object WebSettings => new
    {
        gap = PaperGap, before = GroupsBefore, minimumAfter = MinimumGroupsAfter, maximumAfter = MaximumGroupsAfter, maximumPages = ReadingPrefetchWindow.MaximumPages, neighbors = NeighborOffsets, spreadNeighbors = ReadingPrefetchWindow.SpreadNeighbors
    };
}
