namespace LazyCat.Core;

// The visible page or spread occupies the first slots. Format adapters prepare
// only the remaining neighbors and can stop sooner under resource pressure.
public static class ReadingPrefetchWindow
{
    public const int MaximumPages = 6;
    public const long MaximumBytes = 128L << 20;

    internal static IReadOnlyList<int> SpreadNeighbors { get; } = Array.AsReadOnly(new[] { 1, -1 });

    internal static IReadOnlyList<int> SelectSpreads(int count, ReadingGroup current,
        Func<int, ReadingGroup> groupAt, int direction)
    {
        var window = new List<int>(MaximumPages);
        window.AddRange(Enumerable.Range(current.Start, current.Count));
        foreach (var step in SpreadNeighbors)
        {
            var forward = direction < 0 ? step < 0 : step > 0;
            var target = forward ? current.End + 1 : current.Start - 1;
            if (target < 0 || target >= count) continue;
            var neighbor = groupAt(target);
            if (neighbor.Count <= MaximumPages - window.Count && neighbor.Contains(target)
                && (forward ? neighbor.Start == target : neighbor.End == target))
                window.AddRange(Enumerable.Range(neighbor.Start, neighbor.Count));
        }
        return window;
    }

    public static IReadOnlyList<int> Select(int count, int first, int last, int direction)
    {
        if (first < last)
        {
            ReadingGroup Neighbor(int target) => target < first
                ? new(Math.Max(0, target - 1), Math.Min(2, target + 1))
                : new(target, Math.Min(2, count - target));
            return SelectSpreads(count, new(first,last-first+1), Neighbor, direction);
        }

        var window = new List<int>(MaximumPages) { first };
        void Add(int index)
        {
            if (index >= 0 && index < count && window.Count < MaximumPages && !window.Contains(index))
                window.Add(index);
        }

        var forward = direction >= 0;
        const int ahead = 4;
        const int behind = 1;
        for (var i = 1; i <= ahead; i++) Add(forward ? last + i : first - i);
        for (var i = 1; i <= behind; i++) Add(forward ? first - i : last + i);
        for (var i = 1; i <= MaximumPages && window.Count < MaximumPages; i++)
        {
            Add(forward ? last + ahead + i : first - ahead - i);
            Add(forward ? first - behind - i : last + behind + i);
        }
        return window;
    }
}
