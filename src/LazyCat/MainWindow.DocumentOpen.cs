using LazyCat.Core;

namespace LazyCat;

public partial class MainWindow
{
    // A directly opened document is self-contained. Its containing directory is
    // listed only when first returning to browsing, unless that list already exists.
    private bool documentDirectoryPending;

    private async Task OpenDocumentFileDirectly(ContentLocation location)
    {
        if(!CanLeaveReader)return;
        var parent = ContentLocation.Local(Path.GetDirectoryName(location.FilePath)!);
        var reuse = currentDirectory?.Matches(parent) == true && !documentDirectoryPending;
        var leaving = CaptureNavigationState();
        CancelSearch(); CancelAdjacentFolders();
        officeCancellation?.Cancel(); CancelPageLoad();
        directoryCancellation?.Cancel(); directoryCancellation?.Dispose(); directoryCancellation = null;
        var request = ++directoryRequest;
        if (!reuse)
        {
            if (leaving is not null && navigationIndex >= 0) navigationHistory[navigationIndex] = leaving;
            if (currentDirectory?.Matches(parent) != true)
            {
                navigationHistory.Append(new(parent, [], default, null, false, zoomMode));
            }
            thumbnailLoader.Clear();
            FileList.SetEntries(Array.Empty<FileEntry>());
            foreach (var entry in currentEntries) entry.Dispose();
            currentEntries = [new FileEntry(new ContentItem(location, Path.GetFileName(location.FilePath), false, null))];
            directoryReadingItems = [];
            currentDirectory = parent;
            documentDirectoryPending = true;
            CurrentPath.SetLocation(parent, sources);
            FileList.SetEntries(currentEntries);
            FileList.Select(currentEntries[0]);
            pageCache?.ResetSourceVersions();
        }
        searchView = false; activeSearchText = null; SetSearchInput("");
        await OpenOffice(location);
        if (request != directoryRequest || windowCancellation.IsCancellationRequested) return;
        if (ImageViewer.IsVisible && (officeOriginal?.Matches(location) == true || reading.Current?.Location.Matches(location) == true))
            RememberOpenedFile(location);
        else if (documentDirectoryPending)
        {
            var notice = StatusText.Text;
            await OpenDirectory(parent, location, openSelectedInReader: false, recordLeavingState: false);
            if (request + 1 == directoryRequest) StatusText.Text = notice;
        }
    }
}
