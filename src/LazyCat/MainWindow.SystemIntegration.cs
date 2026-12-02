using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private MacQuickLookPreview? quickLook;
    private DirectoryChangesMonitor? directoryChanges;
    private ContentLocation? watchedDirectory;
    private bool watchedRecursively, directoryDirty, refreshingExternalDirectory;

    private bool HandleQuickLook(KeyEventArgs e)
    {
        if (!OperatingSystem.IsMacOS() || e.Key != Key.Space || e.KeyModifiers != KeyModifiers.None
            || e.Handled || e.Source is TextBox or Button or MenuItem || PlaybackMenuOpen || IsRenameSource(e.Source) || !FileList.IsVisible
            || ImageViewer.IsVisible || fileOperationBusy || fileOperationDialogOpen) return false;
        var locations = FileList.SelectedEntries.Where(entry => !entry.IsDirectory)
            .Select(entry => entry.Location).ToArray();
        if (locations.Length == 0) return false;
        _ = ToggleQuickLookAsync(locations);
        e.Handled = true; return true;
    }
    private async Task ToggleQuickLookAsync(IReadOnlyList<ContentLocation> locations)
    {
        try
        {
            quickLook ??= new MacQuickLookPreview(this);
            if (!await quickLook.ToggleAsync(locations, windowCancellation.Token)) StatusText.Text = "所选文件尚未在本地就绪，或系统无法预览。";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { StatusText.Text = "无法快速查看：" + error.Message; }
    }

    private void WatchDirectory(ContentLocation? location, bool recursive = false)
    {
        if (!OperatingSystem.IsMacOS() || windowCancellation.IsCancellationRequested) return;
        if (watchedDirectory == location && watchedRecursively == recursive && directoryChanges is not null) return;
        directoryChanges?.Dispose(); directoryChanges = null;
        watchedDirectory = location; watchedRecursively = recursive; directoryDirty = false;
        if (location is not { IsLocal: true }) return;
        try
        {
            directoryChanges = new DirectoryChangesMonitor(location.FilePath, () => Dispatcher.UIThread.Post(() =>
            {
                if (watchedDirectory != location || windowCancellation.IsCancellationRequested) return;
                directoryDirty = true;
                _ = ApplyDirectoryChangesAsync();
            }), recursive);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        { System.Diagnostics.Trace.WriteLine("Directory notification unavailable: " + error.Message); }
    }

    private async Task ApplyDirectoryChangesAsync()
    {
        if (!directoryDirty || refreshingExternalDirectory || !FileList.IsVisible || ImageViewer.IsVisible
            || FileList.IsSelectingRectangle
            || fileOperationBusy || fileOperationDialogOpen || searchBusy || searchInputCancellation is not null
            || windowCancellation.IsCancellationRequested || currentDirectory is not { IsLocal: true } location) return;
        refreshingExternalDirectory = true; directoryDirty = false;
        thumbnailLoader.RefreshVisibleAvailability();
        var request = directoryRequest;
        try
        {
            if (searchView) { await SearchCurrentDirectory(); return; }
            var token = directoryCancellation?.Token ?? windowCancellation.Token;
            var listed = await sources.Resolve(location).ListAsync(location, token);
            if (request != directoryRequest || currentDirectory != location || !FileList.IsVisible || ImageViewer.IsVisible
                || fileOperationBusy || fileOperationDialogOpen) { directoryDirty = true; return; }
            var selected = FileList.SelectedEntries.Select(entry => entry.Location).ToArray();
            var offset = FileList.ScrollOffset;
            var (items, entries, names, ordering) = await PrepareEntriesAsync(listed, token, viewLocation: location);
            if (request != directoryRequest || currentDirectory != location || ImageViewer.IsVisible
                || ordering != OrderingFor(location) || fileOperationBusy || fileOperationDialogOpen)
            { foreach (var entry in entries) entry.Dispose(); directoryDirty = true; return; }
            var previous = currentEntries.ToDictionary(entry => entry.Location);
            for (var index = 0; index < entries.Count; index++)
            {
                var next = entries[index];
                if (previous.TryGetValue(next.Location, out var old) && old.Item == next.Item)
                {
                    if (names.Heights.Remove(next, out var height)) names.Heights[old] = height;
                    next.Dispose(); entries[index] = old;
                }
            }
            if (entries.SequenceEqual(currentEntries)) return;
            var removed = currentEntries.Except(entries).ToArray();
            static bool InTree(FileEntry entry) => entry.IsDirectory || FileFormats.IsReadableArchive(entry.Name);
            var treeChanged = removed.Any(InTree) || entries.Where(InTree).Any(entry =>
                !previous.TryGetValue(entry.Location, out var old) || old.Item != entry.Item);
            thumbnailLoader.ForgetEntries(removed);
            currentEntries = entries; directoryReadingItems = listed;
            OpenFolderReadingSequence(location, OrderReadingItems(listed), reading.Current?.Location);
            FileList.SetEntries(currentEntries, names);
            foreach (var entry in removed) entry.Dispose();
            await FileList.WaitForLayoutAsync();
            if (request == directoryRequest) { FileList.RestoreView(selected, offset); UpdateBrowsingStatus(); UpdateMenuState(); }
            if (treeChanged && request == directoryRequest && FolderTree.SelectedItem is FolderNode node && node.Location.Matches(location))
                await node.RefreshLoadedAsync(token);
        }
        catch (OperationCanceledException) { }
        catch (DirectoryNotFoundException) { if (request == directoryRequest) await RefreshCurrentDirectory(); }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Background notifications do not open access dialogs or interrupt reading.
            System.Diagnostics.Trace.WriteLine("Directory refresh: " + error.Message);
        }
        finally { refreshingExternalDirectory = false; }
    }
}
