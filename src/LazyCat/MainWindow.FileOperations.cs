using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private FileOperations fileOperations = new();
    private bool fileOperationBusy;
    private bool fileOperationDialogOpen;

    private FileEntry? CurrentOperationTarget()
    {
        if (!ImageViewer.IsVisible) return FileList.SelectedEntry;
        return ReadingOperationTarget(null);
    }
    private FileEntry? ReadingOperationTarget(Point? position)
    {
        if (officeOriginal is { } original)
            return currentEntries.FirstOrDefault(entry => entry.Location.Matches(original))
                ?? new FileEntry(new(original, Path.GetFileName(original.FilePath), false, null));
        var page = reading.Current;
        if (HasEditableArchivePageStrip && position is { } stripPosition)
            page = ReaderArea.TranslatePoint(stripPosition, PageStrip) is { } pointOnStrip ? PageStrip.PageAt(pointOnStrip) : null;
        else if (reading.DoublePage && position is { } point && reading.SpreadStart >= 0)
        {
            bool Contains(Image image) => image.IsVisible && image.TranslatePoint(default, ReaderArea) is { } origin
                && new Rect(origin, image.Bounds.Size).Contains(point);
            if (Contains(SecondPageImage)) page = reading.Pages[reading.SpreadEnd];
            else if (Contains(PageImage)) page = reading.Pages[reading.SpreadStart];
        }
        if (page is null) return null;
        if (page.Location.IsLocal)
            return currentEntries.FirstOrDefault(entry => entry.Location.Matches(page.Location)) ?? new FileEntry(page);
        var target = new FileEntry(new(ContentLocation.Local(page.Location.FilePath), Path.GetFileName(page.Location.FilePath), false, null));
        readingArchiveMembers.Add(target, page);
        return target;
    }
    private bool CanManage(FileEntry? target) => !fileOperationBusy && !fileOperationDialogOpen && target is { Location.IsLocal: true }
        && !FileOrdering.PathComparer.Equals(Path.TrimEndingDirectorySeparator(target.Location.FilePath),
            Path.TrimEndingDirectorySeparator(Path.GetPathRoot(target.Location.FilePath) ?? ""));
    private bool CanRename(FileEntry? target) => FileList.IsVisible && !ImageViewer.IsVisible
        && FileList.SelectedEntries.Count == 1 && CanManage(target);
    private FileEntry[] DeleteTargets(FileEntry target) => ImageViewer.IsVisible ? [target]
        : FileList.SelectedEntries.Contains(target) ? FileList.SelectedEntries.ToArray() : [];
    private bool CanDelete(FileEntry target)
    {
        var targets = DeleteTargets(target);
        return targets.Length > 0 && targets.All(CanManage);
    }

    private TextBox? renameInput;
    private bool IsRenameSource(object? source) => renameInput is not null && source is Visual visual
        && visual.GetVisualAncestors().Prepend(visual).Contains(renameInput);

    private async Task RenameTargetAsync(FileEntry target)
    {
        if (!CanRename(target)) return;
        CancelReadingPan(); activeContextMenu?.Close();
        var input = new TextBox { Text = target.Name, Name = "RenameInput", FontSize = 12,
            MinHeight = 26, Padding = new Thickness(3), TextWrapping = TextWrapping.Wrap };
        // Edit only the realized name, without retaining editors on virtualized entries.
        var label = FileList.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(text => ReferenceEquals(text.DataContext, target) && text.Classes.Contains("file-name"));
        if (label?.Parent is not StackPanel names) return;
        input.Margin = label.Margin;
        label.IsVisible = false;
        names.Children.Insert(names.Children.IndexOf(label) + 1, input);
        var error = new TextBlock { Name = "RenameError", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White };
        var errorNotice = new Border { Child = error, Background = Brushes.DarkRed, Padding = new Thickness(8),
            Margin = new Thickness(8), VerticalAlignment = VerticalAlignment.Top, IsVisible = false };
        ReaderArea.Children.Add(errorNotice);
        void ShowError(string message)
        {
            error.Text = message; errorNotice.IsVisible = true; StatusText.Text = message;
        }
        input.TextChanged += (_, _) => errorNotice.IsVisible = false;
        fileOperationDialogOpen = true;
        renameInput = input;
        var finished = new TaskCompletionSource();
        var submitting = false;
        var restoreFocus = false;
        void Cancel() { if (!submitting) finished.TrySetResult(); }
        input.LostFocus += (_, _) => { if (!submitting) restoreFocus = false; Cancel(); };
        input.DetachedFromVisualTree += (_, _) => Cancel();
        input.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; restoreFocus = true; Cancel(); return; }
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (submitting || finished.Task.IsCompleted) return;
            restoreFocus = true;
            var name = input.Text ?? "";
            try { FileOperations.RenameDestination(target.Location.FilePath, name); }
            catch (ArgumentException ex) { ShowError(ex.Message); return; }
            if (name == target.Name) { finished.TrySetResult(); return; }
            submitting = true;
            input.IsReadOnly = true;
            // Keep the actual disk name visible while Shell checks locks or shows its dialog.
            input.IsVisible = false;
            label.IsVisible = true;
            var succeeded = await RunScopedFileChangesAsync(async (changes, token) =>
                changes.Add(await fileOperations.RenameAsync(target.Location, name, token)),
                [target.Location.FilePath, FileOperations.RenameDestination(target.Location.FilePath, name)], target.Location.FilePath);
            submitting = false;
            if (succeeded || fileOperationErrorHandledNatively || input.GetVisualRoot() is null) finished.TrySetResult();
            else
            {
                input.IsReadOnly = false;
                label.IsVisible = false;
                input.IsVisible = true;
                if (!fileOperationErrorHandledNatively) ShowError(fileOperationError ?? "重命名未完成，请重试。");
                input.Focus(); input.SelectAll();
            }
        };
        input.Focus(); input.SelectionStart = 0;
        input.SelectionEnd = target.IsDirectory ? target.Name.Length : Path.GetFileNameWithoutExtension(target.Name).Length;
        using var cancellation = windowCancellation.Token.Register(() => finished.TrySetResult());
        try { await finished.Task; }
        finally
        {
            renameInput = null;
            names.Children.Remove(input);
            label.IsVisible = true;
            ReaderArea.Children.Remove(errorNotice);
            fileOperationDialogOpen = false;
            if (restoreFocus && !windowCancellation.IsCancellationRequested) FocusPreview();
        }
    }

    private async Task DeleteTargetAsync(FileEntry target)
    {
        if (!CanDelete(target)) return;
        // Snapshot the selection before awaits or a refresh can replace its entries.
        var targets = DeleteTargets(target).DistinctBy(entry => entry.Location.FilePath, FileOrdering.PathComparer).ToArray();
        var directories = targets.Where(entry => entry.IsDirectory).Select(entry => entry.Location.FilePath).ToHashSet(FileOrdering.PathComparer);
        bool HasSelectedParent(FileEntry entry)
        {
            for (var parent = Path.GetDirectoryName(entry.Location.FilePath); parent is not null; parent = Path.GetDirectoryName(parent))
                if (directories.Contains(parent)) return true;
            return false;
        }
        targets = targets.Where(entry => !HasSelectedParent(entry)).ToArray();
        CancelReadingPan(); activeContextMenu?.Close();
        var failures = new List<string>();
        var succeeded = await RunScopedFileChangesAsync(async (changes, token) =>
        {
            foreach (var entry in targets)
            {
                token.ThrowIfCancellationRequested();
                try { changes.Add(await fileOperations.RecycleAsync(entry.Location, token)); }
                // A cancelled Windows Shell dialog stops the remaining batch as well.
                catch (NativeRecycleException) { throw; }
                catch (Exception ex) when (IsFileOperationException(ex))
                { failures.Add($"{entry.Location.FilePath}\n{FileOperationFailureReason(ex)}"); }
            }
        }, targets.Select(entry => entry.Location.FilePath).ToArray(), targets.Length == 1 ? targets[0].Location.FilePath : null);
        if (failures.Count > 0)
        {
            fileOperationError = string.Join("\n\n", failures)
                + (!fileOperationErrorHandledNatively && fileOperationError is { } refreshError ? "\n\n" + refreshError : "");
            fileOperationErrorHandledNatively = false;
            StatusText.Text = failures.Count == targets.Length ? "删除未完成，请查看错误详情。" : "部分项目未删除，请查看错误详情。";
        }
        if (!fileOperationErrorHandledNatively && fileOperationError is { } error && !windowCancellation.IsCancellationRequested)
            await ShowDeleteErrorAsync(targets.Length == 1 ? targets[0].Location.FilePath : $"已选择 {targets.Length} 个项目", error, failures.Count == 0 && succeeded);
        if (!windowCancellation.IsCancellationRequested) FocusPreview();
    }

    private async Task ShowDeleteErrorAsync(string targetDescription, string error, bool completed)
    {
        fileOperationDialogOpen = true;
        var accept = new Button { Content = "确定", IsDefault = true, IsCancel = true };
        var dialog = new Window
        {
            Title = completed ? "文件列表更新失败" : "无法删除", Width = 480, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(20), Spacing = 16, Children =
            {
                new ScrollViewer { MaxHeight = 360, Content = new TextBlock { Name = "DeleteErrorText",
                    Text = $"{targetDescription}\n\n{error}", TextWrapping = TextWrapping.Wrap } },
                accept
            } }
        };
        if (OperatingSystem.IsMacOS()) dialog.Classes.Add("mac");
        accept.Click += (_, _) => dialog.Close();
        using var cancellation = windowCancellation.Token.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => dialog.Close()));
        try { await dialog.ShowDialog(this); }
        finally { fileOperationDialogOpen = false; }
    }

    private static string FileOperationFailureReason(Exception error)
    {
        if (error.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)
            or unchecked((int)0x80270027) or unchecked((int)0x80270028))
            return "文件或文件夹正被程序占用，请关闭使用它的程序后重试。";
        if (error is UnauthorizedAccessException || error.HResult == unchecked((int)0x80070005))
            return "权限不足或目标为只读，系统拒绝访问。请检查文件及所在文件夹的权限和只读属性。";
        if (error is FileNotFoundException or DirectoryNotFoundException)
            return "目标已不存在或路径不可用，请检查文件位置。";
        return error.Message;
    }

    private string? fileOperationError;
    private CancellationTokenSource? fileOperationWaitingCancellation;
    private bool fileOperationErrorHandledNatively;
    private static bool IsFileOperationException(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
        or System.Runtime.InteropServices.COMException or InvalidOperationException;
    private Task<bool> RunFileOperationAsync(Func<CancellationToken, Task<FileChange>> action, string? targetPath = null) =>
        RunFileChangesAsync(async (changes, token) => changes.Add(await action(token)), targetPath);

    private Task<bool> RunFileChangesAsync(Func<List<FileChange>, CancellationToken, Task> action, string? targetPath = null) =>
        RunScopedFileChangesAsync(action, targetPath is null ? null : [targetPath], targetPath);

    private async Task<bool> RunScopedFileChangesAsync(Func<List<FileChange>, CancellationToken, Task> action,
        IReadOnlyList<string>? targetPaths, string? thumbnailPath, Func<Task>? refreshEditedContent = null)
    {
        if (fileOperationBusy || windowCancellation.IsCancellationRequested) return false;
        fileOperationBusy = true;
        UpdateTextBookmarks();
        quickLook?.Close();
        fileOperationError = null;
        fileOperationErrorHandledNatively = false;
        if (OperatingSystem.IsWindows()) fileOperations.OwnerWindow = this.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        var token = windowCancellation.Token;
        var state = CaptureNavigationState(); var request = directoryRequest;
        var changes = new List<FileChange>();
        var editedContent = false;
        CancelPageLoad(); pageCache?.PauseNavigationReads();
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
        fileOperationWaitingCancellation = waiting;
        var thumbnailsPaused = thumbnailLoader.PauseAsync(thumbnailPath, waiting.Token);
        var propertiesPaused = PropertiesPanel.PauseReadAsync(targetPaths, waiting.Token);
        StatusText.Text = "正在等待读取释放文件…按 Esc 取消。";
        try
        {
            // Native property handlers and extraction probes can still be closing their handles after cancellation.
            await Task.WhenAll(thumbnailsPaused, propertiesPaused, PauseExtractionMenuProbesAsync(targetPaths, waiting.Token));
            waiting.Token.ThrowIfCancellationRequested();
            using (await ImageReadGate.EnterAsync(waiting.Token)) { }
            waiting.Token.ThrowIfCancellationRequested();
            fileOperationWaitingCancellation = null;
            StatusText.Text = "正在处理文件…";
            readingArchiveLock.Clear();
            Exception? operationError = null;
            try
            {
                await Task.Run(async () =>
                {
                    await action(changes, token);
                });
            }
            catch (Exception ex) when (IsFileOperationException(ex) || ex is OperationCanceledException) { operationError = ex; }
            // The filesystem operation can finish after the user navigates or closes. Keep records accurate regardless.
            foreach (var change in changes)
            {
                if (change.IsCopy) continue;
                recentFiles.ApplyPathChange(change.Before, change.After, change.IsDirectory);
                await MigrateTextBookmarksAsync(change);
                RewriteNavigationHistory(change);
            }
            if (token.IsCancellationRequested) return changes.Count > 0;
            if (changes.Count == 0)
            {
                if (operationError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(operationError).Throw();
                if (refreshEditedContent is not null)
                {
                    editedContent = true;
                    await refreshEditedContent();
                    return true;
                }
                if (ImageViewer.IsVisible) ShowPage();
                return false;
            }
            UpdateRecentFilesMenu();
            if (request == directoryRequest && searchView)
            {
                var selection = FileList.SelectedEntries.Select(entry => RewriteFileChanges(entry.Location, changes)).OfType<ContentLocation>().ToArray();
                var offset = FileList.ScrollOffset;
                var search = SearchCurrentDirectory();
                var expectedSearch = searchRequest;
                await search;
                if (searchRequest == expectedSearch) FileList.RestoreView(selection, offset);
                await RefreshTreeAsync(token);
            }
            else if (request == directoryRequest && state is not null)
                await RefreshAfterFileChangesAsync(changes, CaptureNavigationState() ?? state, reading.Index);
            else await RefreshCurrentDirectory();
            if (operationError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(operationError).Throw();
            if (!token.IsCancellationRequested) StatusText.Text = changes.All(change => change.After is null) ? "已移入回收站／废纸篓。" : "文件操作完成。";
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (OperationCanceledException) when (waiting.IsCancellationRequested)
        { StatusText.Text = "已取消文件操作。"; return false; }
        catch (Exception ex) when (IsFileOperationException(ex))
        {
            if (!token.IsCancellationRequested)
            {
                fileOperationErrorHandledNatively = ex is NativeRenameException or NativeRecycleException;
                var applied = changes.Count > 0 || editedContent;
                fileOperationError = fileOperationErrorHandledNatively || ex is ArchiveMemberDeletion.SharingConflictException
                    ? ex.Message
                    : (applied ? "部分文件操作或界面刷新未完成，请检查：" : "文件操作未完成：") + FileOperationFailureReason(ex);
                if (!applied && ImageViewer.IsVisible) ShowPage();
                StatusText.Text = fileOperationError;
            }
            return changes.Count > 0 || editedContent;
        }
        finally
        {
            fileOperationWaitingCancellation = null;
            fileOperationBusy = false;
            if (!token.IsCancellationRequested && ImageViewer.IsVisible) readingArchiveLock.Set(reading.Current?.Location);
            if (!token.IsCancellationRequested)
            {
                thumbnailLoader.Resume(); FileList.RefreshVisibleEntries(); PropertiesPanel.ResumeRead();
                UpdateMenuState();
            }
        }
    }
    private void RewriteNavigationHistory(FileChange change)
    {
        RewriteOrderings(change);
        string? MapSessionKey(string key) => FilePathChanges.Rewrite(ContentLocation.Local(key),
            change.Before, change.After, change.IsDirectory)?.FilePath;
        epubSessionPositions.RewriteKeys(MapSessionKey);
        pdfSessionPositions.RewriteKeys(MapSessionKey);
        textSessionPositions.RewriteKeys(MapSessionKey);
        ContentLocation? Map(ContentLocation? value) => FilePathChanges.Rewrite(value, change.Before, change.After, change.IsDirectory);
        for (var i = navigationHistory.Count - 1; i >= 0; i--)
        {
            var state = navigationHistory[i];
            if (Map(state.Location) is not { } location)
            {
                navigationHistory.RemoveAt(i); continue;
            }
            var page = Map(state.Page);
            if (state.Reading && location.IsLocal && page is { IsLocal: true }
                && state.Page is not null && !page.Matches(state.Page)) location = ContentLocation.Local(Path.GetDirectoryName(page.FilePath)!);
            navigationHistory[i] = state with { Location = location, Selected = state.Selected.Select(Map).OfType<ContentLocation>().ToArray(), Page = page };
        }
    }
    private static ContentLocation? RewriteFileChanges(ContentLocation? value, IReadOnlyList<FileChange> changes)
    {
        foreach (var change in changes.Where(change => !change.IsCopy)) value = FilePathChanges.Rewrite(value, change.Before, change.After, change.IsDirectory);
        return value;
    }
    private async Task RefreshAfterFileChangesAsync(IReadOnlyList<FileChange> changes, NavigationState state, int oldIndex)
    {
        ContentLocation? Map(ContentLocation? value) => RewriteFileChanges(value, changes);
        var location = Map(state.Location);
        var sourceRemoved = location is null;
        if (location is null)
        {
            location = state.Location;
            foreach (var change in changes)
                location = FilePathChanges.Rewrite(location, change.Before, change.After, change.IsDirectory)
                    ?? ContentLocation.Local(Path.GetDirectoryName(change.Before)!);
        }
        var page = Map(state.Page);
        if (state.Reading && location.IsLocal && page is { IsLocal: true } && state.Page is not null && !page.Matches(state.Page))
            location = ContentLocation.Local(Path.GetDirectoryName(page.FilePath)!);
        var selected = state.Selected.Select(Map).OfType<ContentLocation>().ToArray();
        var historyTarget = navigationIndex >= 0 && navigationHistory[navigationIndex].Location == location ? navigationIndex : (int?)null;
        if (!await OpenDirectory(location, page, historyTarget: historyTarget, recordLeavingState: false)) return;
        if (sourceRemoved) ShowFolderView();
        FileList.RestoreView(selected, state.Offset);
        if (state.Reading && !sourceRemoved && page is { IsLocal: true } && FileFormats.IsDocumentReadable(page.FilePath))
            await RestoreOffice(page, state);
        else if (state.Reading && !sourceRemoved && reading.Pages.Count > 0)
        {
            if (page is null || !reading.Select(page)) reading.MoveTo(Math.Clamp(oldIndex, 0, reading.Pages.Count - 1));
            ApplyZoomMode(state.ZoomMode); ShowPage();
        }
        await RefreshTreeAsync(windowCancellation.Token);
    }
    private bool HandleFileOperationKey(KeyEventArgs e)
    {
        if (e.Handled || e.Source is Avalonia.Visual visual && visual.GetVisualAncestors().Prepend(visual).OfType<TextBox>().Any()) return false;
        if (e.KeyModifiers != KeyModifiers.None || CurrentOperationTarget() is not { } target || !CanManage(target)) return false;
        var rename = e.Key == Key.F2 || OperatingSystem.IsMacOS() && e.Key == Key.Enter
            && e.Source is Visual source && source.GetVisualAncestors().Prepend(source).Contains(FileList);
        if (rename && CanRename(target)) { e.Handled = true; _ = RenameTargetAsync(target); return true; }
        if (e.Key == Key.Delete && CanDelete(target)) { e.Handled = true; _ = DeleteTargetAsync(target); return true; }
        return false;
    }
}
