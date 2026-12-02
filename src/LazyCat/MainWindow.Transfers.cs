using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private FileTransfer transfers = new();

    private ContentLocation[] TransferSelection(FileEntry target) => DeleteTargets(target)
        .Where(entry => CanManage(entry)).Select(entry => entry.Location).ToArray();

    private MenuItem CreateTransferMenu(FileEntry target, bool move)
    {
        var selected = DeleteTargets(target);
        var menu = new MenuItem { Header = move ? "移动到..." : "复制到...",
            IsEnabled = selected.Length > 0 && selected.All(CanManage) };
        menu.Click += async (_, _) => await PickTransferDestinationAsync(target, move);
        return menu;
    }

    private async Task PickTransferDestinationAsync(FileEntry target, bool move)
    {
        if (fileOperationBusy || fileOperationDialogOpen || windowCancellation.IsCancellationRequested) return;
        var selection = TransferSelection(target);
        if (selection.Length == 0) return;
        PausePlayback(); CancelReadingPan(); activeContextMenu?.Close();
        string? destination = null;
        fileOperationDialogOpen = true;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = move ? "移动到..." : "复制到...", AllowMultiple = false,
                SuggestedStartLocation = await pickerSession.GetStartLocationAsync(StorageProvider)
            });
            destination = folders.FirstOrDefault()?.TryGetLocalPath();
            if (destination is null || windowCancellation.IsCancellationRequested) return;
            pickerSession.Remember(destination);
        }
        catch (Exception ex) when (IsFileOperationException(ex))
        {
            if (!windowCancellation.IsCancellationRequested)
            {
                StatusText.Text = "无法选择目标：" + ex.Message;
                if (!OperatingSystem.IsWindows()) await ShowInformation("无法选择目标", ex.Message);
            }
            return;
        }
        finally { fileOperationDialogOpen = false; }
        if (destination is not null) await RunTransferAsync(selection, destination, move);
    }

    private async Task<TransferReport?> RunTransferAsync(IReadOnlyList<ContentLocation> selection, string destination, bool move,
        bool showErrors = true)
    {
        if (fileOperationBusy || fileOperationDialogOpen || windowCancellation.IsCancellationRequested) return null;
        var action = move ? "移动" : "复制";
        var showAppErrors = showErrors && !OperatingSystem.IsWindows();
        var watched = navigationHistory.SelectMany(state => state.Selected.Append(state.Location).Concat(state.Page is null ? [] : [state.Page]))
            .Select(location => location.FilePath).Concat(recentFiles.Files)
            .Concat(reading.Current is null ? [] : [reading.Current.Location.FilePath]).Distinct(FileOrdering.PathComparer).ToArray();
        var oldPlan = reading.MixedLayout; var oldPages = reading.Pages;
        if (OperatingSystem.IsWindows()) transfers.OwnerWindow = this.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        TransferReport? report = null;
        await RunScopedFileChangesAsync(async (changes, token) =>
        {
            if (transfers.UsesFinder)
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!windowCancellation.IsCancellationRequested)
                        StatusText.Text = $"正在请求 Finder 执行{action}；首次使用可能需要自动化授权。传输可在 Finder 进度窗口取消。";
                });
            report = await transfers.RunAsync(selection, destination, move, token, watched);
            changes.AddRange(report.Changes);
        }, selection.Select(location => location.FilePath).Append(destination).Distinct(FileOrdering.PathComparer).ToArray(),
            selection.Count == 1 ? selection[0].FilePath : null);
        if (windowCancellation.IsCancellationRequested) return report;
        if (report is null)
        {
            if (showAppErrors && fileOperationError is { } error) await ShowInformation($"{action}未完成", error);
            return null;
        }
        if (!move && oldPlan is not null && reading.RestoreMixedLayout(oldPlan, oldPages) && ImageViewer.IsVisible) ShowPageCore(true);
        var remaining = report.Entries.Count - report.Completed.Count;
        StatusText.Text = $"{(report.Cancelled ? "已取消，" : "")}{action}已完成 {report.Completed.Count} 项"
            + (remaining > 0 ? $"，未完成 {remaining} 项。" : "。");
        if (fileOperationError is not null) StatusText.Text += " 列表更新未完成，请刷新。";
        if (showAppErrors && report.ErrorCount > 0 && !report.Cancelled)
            await ShowInformation($"{action}结果", string.Join("\n\n", report.Errors)
                + "\n\n未完成的所选项目：\n" + string.Join("\n", report.Entries.Where(entry => !report.Completed.Contains(entry.Source))
                    .Take(100).Select(entry => entry.Source))
                + (remaining > 100 ? $"\n另有 {remaining - 100} 个所选项目未完成。" : "")
                + (report.ErrorCount > report.Errors.Count ? $"\n\n另有 {report.ErrorCount - report.Errors.Count} 项未完成。" : ""));
        FocusPreview();
        return report;
    }
}
