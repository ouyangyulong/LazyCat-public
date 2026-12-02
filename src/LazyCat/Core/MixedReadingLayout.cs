namespace LazyCat.Core;

public enum ReadingPageKind { Portrait, Wide, Placeholder }

// Session metadata only. Unvisited pages have no guessed pairing and retain no pixels.
// A jump creates a new anchor; ordinary forward/backward moves reuse resolved groups.
public sealed class MixedReadingLayout(IReadOnlyList<ContentItem> pages)
{
    private readonly Dictionary<int, ReadingGroup> groups = new();
    private readonly Dictionary<int, ReadingPageKind> kinds = new();
    private readonly SemaphoreSlim resolveSlot = new(1);
    private int isolatedFirst = -1;
    public int PageCount => pages.Count;

    public static ReadingPageKind Classify(ReadingImageSize size, bool placeholder = false) =>
        placeholder || size.Width <= 0 || size.Height <= 0 ? ReadingPageKind.Placeholder
        : (long)size.Width * 4 > (long)size.Height * 3 ? ReadingPageKind.Wide : ReadingPageKind.Portrait;

    public ReadingGroup GroupAt(int index) => index < 0 || index >= PageCount ? ReadingGroup.Empty
        : groups.TryGetValue(index, out var group) ? group : new(index, 1);
    public bool IsResolved(int index) => groups.ContainsKey(index);
    public bool IsSideLeaf(int index) => kinds.TryGetValue(index, out var kind)
        && kind != ReadingPageKind.Placeholder && (kind == ReadingPageKind.Portrait || index == isolatedFirst);

    public void Anchor(int index, bool isolateFirst)
    {
        if (isolateFirst && index >= 0 && index < PageCount)
        { isolatedFirst = index; Store(new(index, 1)); }
    }

    private bool SameFolder(int left, int right)
    {
        var a = pages[left].Location;
        var b = pages[right].Location;
        if (a.IsLocal != b.IsLocal) return false;
        if (!a.IsLocal && !FileOrdering.PathComparer.Equals(a.FilePath, b.FilePath)) return false;
        return a.IsLocal ? FileOrdering.PathComparer.Equals(Path.GetDirectoryName(a.FilePath), Path.GetDirectoryName(b.FilePath))
            : StringComparer.Ordinal.Equals(Parent(a.MemberPath!), Parent(b.MemberPath!));
        static string Parent(string path) => path.LastIndexOf('/') is var slash && slash >= 0 ? path[..slash] : "";
    }

    private void Store(ReadingGroup group)
    {
        for (var i = group.Start; i <= group.End; i++) groups[i] = group;
    }

    public async Task<ReadingGroup> ResolveAsync(int index, int direction,
        Func<int, CancellationToken, Task<ReadingPageKind>> readKind, CancellationToken token)
    {
        if (index < 0 || index >= PageCount) return ReadingGroup.Empty;
        await resolveSlot.WaitAsync(token);
        try
        {
            async Task<ReadingPageKind> Kind(int page)
            {
                if (kinds.TryGetValue(page, out var known)) return known;
                var kind = await readKind(page, token);
                token.ThrowIfCancellationRequested();
                kinds[page] = kind;
                return kind;
            }
            var first = await Kind(index);
            if (groups.TryGetValue(index, out var existing)) return existing;
            var other = direction < 0 ? index - 1 : index + 1;
            var pair = first == ReadingPageKind.Portrait && other >= 0 && other < PageCount
                && !groups.ContainsKey(other) && SameFolder(index, other)
                && await Kind(other) == ReadingPageKind.Portrait;
            token.ThrowIfCancellationRequested();
            var result = new ReadingGroup(pair ? Math.Min(index, other) : index, pair ? 2 : 1);
            Store(result);
            return result;
        }
        finally { resolveSlot.Release(); }
    }
}
