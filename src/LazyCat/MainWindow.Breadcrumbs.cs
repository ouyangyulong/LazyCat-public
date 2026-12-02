using LazyCat.Core;

namespace LazyCat;

public partial class MainWindow
{
    private async Task NavigateBreadcrumb(ContentLocation target)
    {
        if (windowCancellation.IsCancellationRequested || currentDirectory is null || currentDirectory.Matches(target)) return;
        // Highlight the first child on the path we just left, including the physical ZIP file.
        var child = currentDirectory;
        for (var parent = sources.Resolve(child).GetParent(child); parent is not null;
            parent = sources.Resolve(child).GetParent(child))
        {
            if (parent.Matches(target)) break;
            child = parent;
        }
        var selected = !child.IsLocal && child.MemberPath == "" && target.IsLocal
            ? ContentLocation.Local(child.FilePath) : child;
        if (await OpenDirectory(target, selected, openSelectedInReader: false)) FocusPreview();
    }
}
