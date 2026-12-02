using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private readonly Func<IArchiveExtractionTool?> extractionToolProvider;
    private sealed record ExtractionMenuProbe(string Path, CancellationTokenSource Cancellation, Task<bool> Availability);
    private readonly Dictionary<MenuItem, ExtractionMenuProbe> extractionMenuProbes = new();
    // File management still targets the physical archive. Member commands use the pressed page.
    private readonly ConditionalWeakTable<FileEntry, ContentItem> readingArchiveMembers = new();

    private ContentItem[] ArchiveMemberSelection(FileEntry target)
    {
        if (ImageViewer.IsVisible)
            return readingArchiveMembers.TryGetValue(target, out var page) && !page.Location.IsLocal
                && FileFormats.IsReadableArchive(page.Location.FilePath) ? [page] : [];
        return currentDirectory is { IsLocal: false } directory && FileFormats.IsReadableArchive(directory.FilePath)
            && FileList.SelectedEntries.Contains(target)
            ? FileList.SelectedEntries.Select(entry => entry.Item).ToArray() : [];
    }

    private MenuItem CreateExtractionMenu(FileEntry target)
    {
        var selection = ArchiveMemberSelection(target);
        var tool = extractionToolProvider();
        var menu = new MenuItem { Header = "提取" };
        var canProbe = selection.Length > 0 && tool is not null && !fileOperationBusy && !fileOperationDialogOpen;
        var extractionChoices = new List<MenuItem>(2);
        foreach (var namedFolder in new[] { false, true })
        {
            var text = namedFolder ? $"解压到（{ExtractionFolderName(target.Location.FilePath)}）" : "解压到...";
            var item = new MenuItem { Header = new TextBlock { Text = text } };
            item.Click += async (_, _) => await ExtractSelectionAsync(target, namedFolder);
            extractionChoices.Add(item);
            menu.Items.Add(item);
        }
        var delete = CreateArchiveMemberDeleteItem(target);
        if (delete is not null)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(delete);
        }
        SetAvailable(false);
        if (canProbe && tool is not null)
        {
            var path = target.Location.FilePath;
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(windowCancellation.Token);
            Task<bool> availability;
            try { availability = OperatingSystem.IsWindows() ? ProbeWindowsExtractionAsync(tool, path, cancellation.Token)
                    : tool.CanExtractAsync(path, cancellation.Token); }
            catch (Exception error) when (IsExtractionException(error) || error is OperationCanceledException or InvalidDataException)
            {
                cancellation.Dispose();
                SetAvailable(false);
                return menu;
            }
            if (availability.IsCompletedSuccessfully)
            {
                cancellation.Dispose();
                SetAvailable(availability.Result);
            }
            else
            {
                extractionMenuProbes.Add(menu, new(path, cancellation, availability));
                SetAvailable(false);
                _ = UpdateAvailabilityAsync();
            }

            async Task UpdateAvailabilityAsync()
            {
                try
                {
                    var available = await availability;
                    if (!cancellation.IsCancellationRequested) SetAvailable(available);
                }
                catch (OperationCanceledException) { }
                catch (Exception error) when (IsExtractionException(error) || error is InvalidDataException or NotSupportedException)
                { if (!cancellation.IsCancellationRequested) SetAvailable(false); }
                finally
                {
                    extractionMenuProbes.Remove(menu);
                    cancellation.Dispose();
                }
            }
        }
        return menu;

        void SetAvailable(bool available)
        {
            var canExtract = available && !fileOperationBusy && !fileOperationDialogOpen;
            foreach (var choice in extractionChoices) choice.IsEnabled = canExtract;
            menu.IsEnabled = canExtract || delete?.IsEnabled == true;
        }
    }

    private static Task<bool> ProbeWindowsExtractionAsync(IArchiveExtractionTool tool, string path, CancellationToken token) =>
        Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            // Show the command for provider files. Check the archive itself only
            // after the user chooses to extract, when native tools may open it.
            if (!WindowsVolumes.CanReadInBackground(path) || FileAvailability.Read(path).Managed) return true;
            using var resident = WindowsBackgroundRead.OpenForNativePreview(path);
            return await tool.CanExtractAsync(path, token).ConfigureAwait(false);
        }, token);

    private void CancelExtractionMenuProbe(MenuItem menu)
    {
        if (extractionMenuProbes.TryGetValue(menu, out var probe)) probe.Cancellation.Cancel();
    }

    private async Task PauseExtractionMenuProbesAsync(IReadOnlyList<string>? paths, CancellationToken token)
    {
        var affected = extractionMenuProbes.Values.Where(probe => paths is null || paths.Any(path =>
            FilePathChanges.Rewrite(probe.Path, path, null, directory: true) is null)).ToArray();
        foreach (var probe in affected) probe.Cancellation.Cancel();
        // A cancelled capability check can still have a native reader or a
        // child process closing the source handle. Wait for it to finish.
        try { await Task.WhenAll(affected.Select(probe => probe.Availability)).WaitAsync(token); }
        catch (Exception error) when (IsExtractionException(error) || error is OperationCanceledException or InvalidDataException)
        { token.ThrowIfCancellationRequested(); }
    }

    private async Task ExtractSelectionAsync(FileEntry target, bool namedFolder)
    {
        if (fileOperationBusy || fileOperationDialogOpen || windowCancellation.IsCancellationRequested) return;
        var selection = ArchiveMemberSelection(target);
        var source = selection.Length > 0 && ImageViewer.IsVisible
            ? sources.Resolve(selection[0].Location).GetParent(selection[0].Location) : currentDirectory;
        var tool = extractionToolProvider();
        if (selection.Length == 0 || source is null || tool is null) return;
        PausePlayback();
        CancelReadingPan();
        activeContextMenu?.Close();
        fileOperationBusy = true;
        var token = windowCancellation.Token;
        try
        {
            tool = await ArchiveExtractionTools.ResolveAsync(tool, source.FilePath, token);
            if (tool is null) throw new NotSupportedException("当前系统或已适配应用不能可靠提取此压缩包。");
            if (!await tool.CanExtractAsync(source.FilePath, token))
                throw new NotSupportedException("当前系统或已适配应用不能可靠提取此压缩包。");
            var name = ExtractionFolderName(source.FilePath);
            var folder = await ChooseExtractionLocationAsync(namedFolder ? $"选择“{name}”文件夹的保存位置" : "解压到...");
            if (folder is null || token.IsCancellationRequested) return;
            pickerSession.Remember(folder);
            var destination = namedFolder ? Path.Combine(folder, name) : folder;
            if (tool is WindowsSystemArchiveTool windowsTool)
                windowsTool.OwnerWindow = this.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            await RunExtractionAsync(tool, source, selection, destination, ExtractionConflict.Ask, token);
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested) StatusText.Text = "已取消提取，已解压的内容保留在目标文件夹。";
        }
        catch (Exception ex) when (IsExtractionException(ex))
        {
            if (!token.IsCancellationRequested)
            {
                StatusText.Text = "提取未完成：" + ex.Message;
                await ShowInformation("提取未完成", ex.Message);
            }
        }
        finally
        {
            fileOperationBusy = false;
            if (!token.IsCancellationRequested) { UpdateMenuState(); FocusPreview(); }
        }
    }

    private static string ExtractionFolderName(string path) => Path.GetFileNameWithoutExtension(path) is { Length: > 0 } name
        ? name : Path.GetFileName(path);

    protected virtual async Task<string?> ChooseExtractionLocationAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title, AllowMultiple = false,
            SuggestedStartLocation = await pickerSession.GetStartLocationAsync(StorageProvider)
        });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    private static bool IsExtractionException(Exception ex) => IsFileOperationException(ex)
        || ex is System.ComponentModel.Win32Exception or System.Security.SecurityException;

    private async Task RunExtractionAsync(IArchiveExtractionTool tool, ContentLocation source, IReadOnlyList<ContentItem> selection,
        string destination, ExtractionConflict conflict, CancellationToken token)
    {
        StatusText.Text = $"正在使用 {tool.Name} 提取所选内容…";
        try { await ZipExtraction.ExtractAsync(tool, source, selection, destination, conflict, token); }
        catch
        {
            // A native cancellation/error can follow already-published items.
            // Refresh them without hiding the original result or retrying extraction.
            if (!token.IsCancellationRequested)
                try { await RefreshTreeAsync(token); }
                catch (Exception error) when (IsExtractionException(error)) { }
            throw;
        }
        if (token.IsCancellationRequested) return;
        try { await RefreshTreeAsync(token); }
        catch (Exception ex) when (IsExtractionException(ex))
        {
            StatusText.Text = $"提取已结束：{destination}；文件树刷新失败，请手动刷新。{ex.Message}";
            return;
        }
        StatusText.Text = $"提取已结束：{destination}";
    }
}
