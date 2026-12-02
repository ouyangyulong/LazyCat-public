using Avalonia.Controls;
using LazyCat.Core;

namespace LazyCat;

public partial class MainWindow
{
    private void OpenFolderReadingSequence(ContentLocation source, IEnumerable<ContentItem> ordered, ContentLocation? selected)
    {
        // Keep the grid's order when an inline player shares the reader with
        // other files. Non-image neighbours use the existing file-type page.
        var includeFileTypes = OperatingSystem.IsWindows() && source.IsLocal
            && currentEntries.Any(entry => !entry.IsDirectory && FileFormats.IsMedia(entry.Name));
        reading.Open(source, ordered, selected, includeUnsupported: includeFileTypes);
    }

    private IEnumerable<ContentItem> OrderReadingItems(IEnumerable<ContentItem> items)
    {
        if (currentDirectory is not { IsLocal: false } directory)
            return ContentGrouping.Groups(sortOptions.Apply(items), groupField, descending: groupDescending)
                .SelectMany(group => group.Items);
        // ZIP reading includes descendants. Apply each virtual folder's own
        // settings to its direct images, never the containing folder's settings.
        static string Parent(ContentItem item)
        {
            var path = item.Location.MemberPath!;
            var slash = path.LastIndexOf('/');
            return slash < 0 ? "" : path[..slash];
        }
        return items.GroupBy(Parent)
            .OrderBy(group => group.Key, Comparer<string>.Create(FileOrdering.CompareNames))
            .SelectMany(group =>
            {
                var view = OrderingFor(new ContentLocation(directory.FilePath, group.Key));
                var originals = group.ToDictionary(item => item.Location);
                var names = group.Select(item => item with { Name = item.Name[(item.Name.LastIndexOf('/') + 1)..] });
                return ContentGrouping.Groups(view.Sort.Apply(names), view.Group, descending: view.GroupDescending)
                    .SelectMany(section => section.Items).Select(item => originals[item.Location]);
            });
    }

    private async Task OpenZip(string path)
    {
        if(!CanLeaveReader)return;
        var root = ZipContentSource.Root(path);
        var request = directoryRequest + 1;
        var opened = await OpenDirectoryCore(root, archiveFailureUsesIcon: true);
        if (request != directoryRequest || windowCancellation.IsCancellationRequested) return;
        var file = ContentLocation.Local(path);
        if (!opened)
        {
            if (lastDirectoryError is InvalidDataException) ShowFileTypePage(file);
            return;
        }
        RememberOpenedFile(file);
        if (reading.Current is not null) ShowPage();
        else if (currentEntries.Count == 0) StatusText.Text = "空压缩包";
    }

    private async Task ReturnFromReading()
    {
        if(!CanLeaveReader)return;
        if (documentDirectoryPending && currentDirectory is { } directory)
        {
            var selected = officeOriginal ?? reading.Current?.Location;
            await OpenDirectory(directory, selected is null ? null : selected with { DocumentPageIndex = null },
                openSelectedInReader: false, recordLeavingState: false);
            return;
        }
        if (ImageViewer.IsVisible && reading.Current?.Location is { IsLocal: false } page
            && sources.Resolve(page).GetParent(page) is { } parent && currentDirectory is not null && !parent.Matches(currentDirectory))
        {
            await OpenDirectory(parent, page, openSelectedInReader: false);
            return;
        }
        ShowFolderView();
    }

    private bool IsLocalFilePreview => ImageViewer.IsVisible && currentDirectory is not { IsLocal: false }
        && (reading.Current?.Location is not { } location
            || location.IsLocal && !FileFormats.IsReadableArchive(location.FilePath));

    private Task HandleBackspaceAsync() => IsLocalFilePreview ? ReturnFromReading() : NavigateToParent();

    private async Task SynchronizeArchiveTree(ContentLocation location, int request)
    {
        // A click already selected the correct row. Do not visit/reveal its
        // physical parent or expand the archive as a side effect of selection.
        if (FolderTree.SelectedItem is FolderNode selected && selected.Location.Matches(location)) return;
        // First locate the physical containing folder, then traverse virtual archive nodes.
        var parent = ContentLocation.Local(Path.GetDirectoryName(location.FilePath)!);
        await SynchronizeFolderTree(parent, request, reveal: false);
        if (request != directoryRequest || windowCancellation.IsCancellationRequested
            || FolderTree.SelectedItem is not FolderNode node) return;
        node = await ExpandToChild(node, ZipContentSource.Root(location.FilePath));
        if (request != directoryRequest || windowCancellation.IsCancellationRequested) return;
        var prefix = "";
        foreach (var part in location.MemberPath!.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            prefix = prefix.Length == 0 ? part : prefix + "/" + part;
            node = await ExpandToChild(node, new ContentLocation(location.FilePath, prefix));
            if (request != directoryRequest || windowCancellation.IsCancellationRequested) return;
        }
        synchronizingTree = true;
        try { FolderTree.SelectedItem = node; }
        finally { synchronizingTree = false; }
        FolderTree.Reveal(node);
        node.IsExpanded = true;
        await LoadTreeNodeForUser(node);
    }
}
