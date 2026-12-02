using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private sealed record ViewOrdering(ContentSortOptions Sort, ContentGroupField Group = ContentGroupField.None,
        bool GroupDescending = false);
    private readonly SortSettingsStore sortSettings;
    private bool mixDirectories;
    private ViewOrdering DefaultViewOrdering => new(new(MixDirectories: mixDirectories));
    // Session-only settings for up to 100 customized locations, never inherited.
    private readonly LinkedList<(ContentLocation Location, ViewOrdering View)> locationOrderings = new();
    private ViewOrdering CurrentViewOrdering => new(sortOptions, groupField, groupDescending);
    private static bool SameViewLocation(ContentLocation left, ContentLocation right) =>
        FileOrdering.PathComparer.Equals(Path.TrimEndingDirectorySeparator(left.FilePath), Path.TrimEndingDirectorySeparator(right.FilePath))
        && StringComparer.Ordinal.Equals(left.MemberPath, right.MemberPath);

    private ViewOrdering OrderingFor(ContentLocation location)
    {
        var view = locationOrderings.FirstOrDefault(entry => SameViewLocation(entry.Location, location)).View ?? DefaultViewOrdering;
        return view with { Sort = view.Sort with { MixDirectories = mixDirectories } };
    }

    private void RememberOrdering(ContentLocation location, ViewOrdering view)
    {
        for (var node = locationOrderings.First; node is not null; node = node.Next)
            if (SameViewLocation(node.Value.Location, location)) { locationOrderings.Remove(node); break; }
        if (view == DefaultViewOrdering) return;
        locationOrderings.AddLast((location, view));
        if (locationOrderings.Count > 100) locationOrderings.RemoveFirst();
    }

    private void RestoreOrdering(ViewOrdering view)
    {
        sortOptions = view.Sort with { MixDirectories = mixDirectories }; groupField = view.Group; groupDescending = view.GroupDescending;
        FileList.SetGrouping(groupField, groupDescending, reflow: false);
        PopulateSortMenu(SortMenu); PopulateGroupMenu(GroupMenu);
    }

    private void RewriteOrderings(FileChange change)
    {
        var entries = locationOrderings.ToArray(); locationOrderings.Clear();
        foreach (var entry in entries)
            if (FilePathChanges.Rewrite(entry.Location, change.Before, change.After, change.IsDirectory) is { } location)
                RememberOrdering(location, entry.View);
    }
}
