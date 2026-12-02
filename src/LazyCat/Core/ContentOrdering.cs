namespace LazyCat.Core;

public enum ContentSortField { Name, Modified, Size, Type }

public sealed record ContentSortOptions(ContentSortField Field = ContentSortField.Name,
    bool Descending = false, bool MixDirectories = false)
{
    public IReadOnlyList<ContentItem> Apply(IEnumerable<ContentItem> items) =>
        items.OrderBy(item => item, Comparer<ContentItem>.Create(Compare)).ToArray();
    public IReadOnlyList<ContentItem> Apply(IEnumerable<ContentItem> items, CancellationToken token)
    {
        var result = new List<ContentItem>();
        foreach (var item in items) { token.ThrowIfCancellationRequested(); result.Add(item); }
        CancellableStableSort.Sort(result, Compare, token);
        return result;
    }

    private int Compare(ContentItem left, ContentItem right)
    {
        if (!MixDirectories && left.IsDirectory != right.IsDirectory) return left.IsDirectory ? -1 : 1;
        var result = Field switch
        {
            ContentSortField.Modified => Nullable.Compare(left.ModifiedUtc, right.ModifiedUtc),
            ContentSortField.Size => Nullable.Compare(left.Size, right.Size),
            ContentSortField.Type => StringComparer.OrdinalIgnoreCase.Compare(
                left.IsDirectory ? "" : Path.GetExtension(left.Name), right.IsDirectory ? "" : Path.GetExtension(right.Name)),
            _ => 0
        };
        if (result == 0) result = FileOrdering.CompareNames(left.DisplayName, right.DisplayName);
        if (result == 0) result = StringComparer.Ordinal.Compare(left.Name, right.Name);
        return Descending ? -Math.Sign(result) : Math.Sign(result);
    }
}
