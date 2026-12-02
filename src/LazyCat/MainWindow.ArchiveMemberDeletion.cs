using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private ArchiveMemberDeletion.Revision? archiveMemberRevision;
    private bool archiveMemberEditInProgress;

    private MenuItem? CreateArchiveMemberDeleteItem(FileEntry target)
    {
        if (currentDirectory is not { IsLocal: false } directory || !ArchiveMemberDeletion.Supports(directory.FilePath)) return null;
        var selection = ArchiveMemberSelection(target);
        var item = new MenuItem
        {
            Header = "永久删除",
            IsEnabled = CanDeleteArchiveMembers(directory, selection)
        };
        item.Click += async (_, _) => await DeleteArchiveMembersAsync(target);
        return item;
    }

    private bool CanDeleteArchiveMembers(ContentLocation directory, ContentItem[] selection) =>
        !fileOperationBusy && !fileOperationDialogOpen && !windowCancellation.IsCancellationRequested
        && CanLeaveReader && archiveMemberRevision is not null && selection.Length > 0
        && selection.All(item => item.Location.MemberPath is { Length: > 0 }
            && FileOrdering.PathComparer.Equals(item.Location.FilePath, directory.FilePath));

    private async Task DeleteArchiveMembersAsync(FileEntry target)
    {
        if (currentDirectory is not { IsLocal: false } directory || !ArchiveMemberDeletion.Supports(directory.FilePath)
            || archiveMemberRevision is not { } revision) return;
        var selection = ArchiveMemberSelection(target);
        if (!CanDeleteArchiveMembers(directory, selection)) return;
        var request = directoryRequest;
        var isReading = ImageViewer.IsVisible;
        var members = selection.ToDictionary(item => item.Location.MemberPath!, item => item.IsDirectory, StringComparer.Ordinal);
        var includesFolder = selection.Any(item => item.IsDirectory);
        var state = CaptureNavigationState();
        ContentLocation? nextPage = null;
        if (isReading)
        {
            var pages = reading.Pages;
            var index = Enumerable.Range(0, pages.Count).FirstOrDefault(i => pages[i].Location.Matches(selection[0].Location), -1);
            if (index < 0) return;
            nextPage = pages.Skip(index + 1).Concat(pages.Take(index).Reverse())
                .FirstOrDefault(page => !members.ContainsKey(page.Location.MemberPath!))?.Location;
        }

        PausePlayback();
        CancelReadingPan();
        activeContextMenu?.Close();
        if ((selection.Length > 1 || includesFolder) && !await ConfirmArchiveMemberDeletionAsync(includesFolder)) return;
        if (request != directoryRequest || !CanDeleteArchiveMembers(directory, selection)
            || revision != archiveMemberRevision) return;
        archiveMemberEditInProgress = true;
        UpdateMenuState();
        var activeStage = ArchiveMemberDeletion.Stage.WaitingForReads;
        var progress = new Progress<ArchiveMemberDeletion.Progress>(ShowDeletionProgress);
        ArchiveDeletionNotice.IsVisible = true;
        ShowDeletionProgress(new(activeStage));
        try
        {
            var refreshed = false;
            var deleted = await RunScopedFileChangesAsync(
                (_, token) => ArchiveMemberDeletion.DeleteAsync(directory.FilePath, revision, members, token, progress),
                [directory.FilePath], directory.FilePath, async () =>
                {
                    ShowDeletionProgress(new(ArchiveMemberDeletion.Stage.Refreshing));
                    archiveMemberEditInProgress = false;
                    if (request == directoryRequest)
                        refreshed = await RefreshAfterArchiveMemberDeletionAsync(directory, state, members, nextPage, isReading);
                });
            ArchiveDeletionNotice.IsVisible = false;
            if (!windowCancellation.IsCancellationRequested)
            {
                if (deleted)
                    StatusText.Text = refreshed ? $"已删除包内 {selection.Length} 项。" : "包内所选项目已删除，视图未能刷新。";
                else if (fileOperationError is { } error)
                    await ShowInformation("无法删除包内文件", error);
            }
        }
        finally
        {
            ArchiveDeletionNotice.IsVisible = false;
            archiveMemberEditInProgress = false;
            if (!windowCancellation.IsCancellationRequested)
            {
                UpdateMenuState();
                FocusPreview();
            }
        }

        void ShowDeletionProgress(ArchiveMemberDeletion.Progress update)
        {
            if (!ArchiveDeletionNotice.IsVisible || windowCancellation.IsCancellationRequested || update.Stage < activeStage) return;
            activeStage = update.Stage;
            const int stageCount = (int)ArchiveMemberDeletion.Stage.Refreshing + 1;
            var completedStages = (int)activeStage + (update.Percent ?? 0) / 100d;
            var percentage = (int)Math.Floor(completedStages * 100 / stageCount);
            ArchiveDeletionNoticeText.Text = $"{percentage}%";
            ArchiveDeletionProgressBar.Value = percentage;
        }
    }

    private async Task<bool> RefreshAfterArchiveMemberDeletionAsync(ContentLocation directory, NavigationState? state,
        IReadOnlyDictionary<string, bool> members, ContentLocation? nextPage, bool isReading)
    {
        var source = sources.Resolve(directory);
        var location = directory;
        while (!location.IsLocal)
        {
            var request = directoryRequest + 1;
            var opened = await OpenDirectory(location, nextPage,
                openSelectedInReader: isReading, recordLeavingState: false);
            if (directoryRequest != request || windowCancellation.IsCancellationRequested) return false;
            if (opened)
            {
                if (state is not null && location.Matches(directory) && !isReading)
                    FileList.RestoreView(state.Selected.Where(item => !members.ContainsKey(item.MemberPath!)).ToArray(), state.Offset);
                await RefreshTreeAsync(windowCancellation.Token);
                return true;
            }
            if (lastDirectoryError is not DirectoryNotFoundException || location.MemberPath is not { Length: > 0 }
                || source.GetParent(location) is not { } parent) break;
            location = parent;
        }
        ShowFolderView();
        return false;
    }

    private async Task<bool> ConfirmArchiveMemberDeletionAsync(bool includesFolder)
    {
        var accept = new Button { Name = "ConfirmArchiveMemberDelete", Content = "确认" };
        var cancel = new Button { Content = "取消", IsCancel = true, IsDefault = true };
        var dialog = new Window
        {
            Title = "永久删除", Width = 360, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children =
            {
                new TextBlock { Text = includesFolder ? "删除包内文件夹将同时删除其中的所有内容，且无法恢复。" : "压缩包内删除文件无法恢复", TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 12, Children = { cancel, accept } }
            } }
        };
        if (OperatingSystem.IsMacOS()) dialog.Classes.Add("mac");
        accept.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Opened += (_, _) => cancel.Focus();
        fileOperationDialogOpen = true;
        using var cancellation = windowCancellation.Token.Register(() => Dispatcher.UIThread.Post(() => dialog.Close(false)));
        try { return await dialog.ShowDialog<bool>(this); }
        finally { fileOperationDialogOpen = false; }
    }
}
