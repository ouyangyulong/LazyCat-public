using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class HoldingExtractionProbe : IArchiveExtractionTool
    {
        public string Name => "Held extraction capability check";
        public CancellationToken Token { get; private set; }
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<bool> CanExtractAsync(string archive, CancellationToken token)
        {
            Token = token;
            // Model native metadata/probing work that closes its reader only
            // after completion, even if the owning menu asks it to cancel.
            using var input = File.OpenRead(archive);
            await Release.Task;
            return true;
        }

        public Task ExtractAsync(string archive, string destination, IReadOnlyList<string> entries,
            ExtractionConflict conflict, CancellationToken token) => throw new NotSupportedException();
    }

    private static void CheckArchiveDeleteDuringExtractionProbe(string area)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var path = Path.Combine(area, "menu-probe.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntry("delete.txt");
            zip.CreateEntry("transient.txt");
            zip.CreateEntry("keep.txt");
        }
        var probe = new HoldingExtractionProbe();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(area, "sort.json")), extractionToolProvider: () => probe,
            previewCache: new ThumbnailDiskCache(Path.Combine(area, "cache"), 16L << 20))
            { ShowInTaskbar = false, Opacity = 0, Position = new Avalonia.PixelPoint(-20000, -20000) };
        window.Show();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(MainWindow);
        var open = type.GetMethod("OpenDirectory", flags, null,
            [typeof(ContentLocation), typeof(ContentLocation), typeof(bool), typeof(int?), typeof(bool), typeof(bool)], null)!;
        var grid = window.FindControl<FileGrid>("FileList")!;
        bool Busy() => (bool)type.GetField("fileOperationBusy", flags)!.GetValue(window)!;
        const string failureTitle = "无法删除包内文件";
        try
        {
            Pump((Task)open.Invoke(window, [ZipContentSource.Root(path), null, false, null, false, true])!);
            Delete("delete.txt");
            WaitUntil(() => probe.Token.IsCancellationRequested || window.OwnedWindows.Any(dialog => dialog.Title == failureTitle));
            if (window.OwnedWindows.FirstOrDefault(dialog => dialog.Title == failureTitle) is { } error)
            {
                var message = string.Join(" ", error.GetVisualDescendants().OfType<TextBlock>().Select(label => label.Text));
                error.Close();
                throw new InvalidOperationException(message);
            }
            Pump(Task.Delay(80));
            Check(Busy(), "Archive deletion waits for a cancelled extraction capability check to release its real handle");
            probe.Release.TrySetResult();
            WaitUntil(() => !Busy());
            using (var result = ZipFile.OpenRead(path))
                Check(result.GetEntry("delete.txt") is null && result.Entries.Count == 2,
                    "The real context menu deletes a member after the same-menu probe drains");

            using (var transient = File.OpenRead(path))
            {
                Delete("transient.txt");
                Pump(Task.Delay(450));
                Check(Busy() && !window.OwnedWindows.Any(dialog => dialog.Title == failureTitle),
                    "Deletion waits through a short external handle that denies replacement");
            }
            WaitUntil(() => !Busy());
            using (var result = ZipFile.OpenRead(path))
                Check(result.Entries.Single().FullName == "keep.txt", "Deletion succeeds automatically after a transient lock closes");

            var before = File.ReadAllBytes(path);
            using var first = StartHolder(path, FileShare.Read);
            try
            {
                var detected = WindowsArchiveFileUsers.FindAsync(path, null, default);
                Pump(detected);
                var program = detected.Result.Single(user => user.ProcessId == first.Id).Name;
                Delete("keep.txt");
                Check(CloseFailure() == $"操作无法完成，因为文件已经在{program}中打开。请关闭该程序并重试",
                    "A persistent sharing error names the external program in the exact requested prompt");
                Check(File.ReadAllBytes(path).SequenceEqual(before), "A genuine external sharing conflict preserves the original archive");
                WaitUntil(() => !Editing());

                using var second = StartHolder(path, FileShare.Read | FileShare.Delete);
                try
                {
                    Delete("keep.txt");
                    var message = CloseFailure();
                    Check(message.StartsWith("操作无法完成，因为文件已经在以下程序中打开。", StringComparison.Ordinal)
                        && message.Contains($"{program}（PID {first.Id}）", StringComparison.Ordinal)
                        && message.Contains($"{program}（PID {second.Id}）", StringComparison.Ordinal),
                        "The prompt lists separate processes with the same name without assigning the conflict to one");
                }
                finally { ReleaseHolder(second); }
            }
            finally { ReleaseHolder(first); }

            WaitUntil(() => !Editing());
            using var exclusive = StartHolder(path, FileShare.None);
            try
            {
                Delete("keep.txt");
                Check(CloseFailure().StartsWith("操作无法完成，因为文件已经在", StringComparison.Ordinal),
                    "A sharing conflict opening the source also identifies the external process");
            }
            finally { ReleaseHolder(exclusive); }
            Check(File.ReadAllBytes(path).SequenceEqual(before), "The original survives a failure to open the archive");
            WaitUntil(() => !Editing());
            Delete("keep.txt");
            WaitUntil(() => !Busy());
            using (var result = ZipFile.OpenRead(path))
                Check(result.Entries.Count == 0, "Retrying after the external handle closes deletes the remaining member");

            bool Editing() => (bool)type.GetField("archiveMemberEditInProgress", flags)!.GetValue(window)!;

            string CloseFailure()
            {
                WaitUntil(() => window.OwnedWindows.Any(dialog => dialog.Title == failureTitle), 10000);
                var dialog = window.OwnedWindows.Single(dialog => dialog.Title == failureTitle);
                var message = ((StackPanel)dialog.Content!).Children.OfType<TextBlock>().Single().Text!;
                dialog.Close();
                return message;
            }

            void Delete(string name)
            {
                var target = ((IEnumerable<FileEntry>)type.GetField("currentEntries", flags)!.GetValue(window)!)
                    .Single(entry => entry.Name == name);
                grid.Select(target);
                type.GetMethod("ShowFileContextMenu", flags)!.Invoke(window, [grid, target]);
                var extraction = grid.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Header as string == "提取");
                var delete = extraction.Items.OfType<MenuItem>().Single(item => item.Header as string == "永久删除");
                delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
        }
        finally { probe.Release.TrySetResult(); window.Close(); }
    }

    private static Process StartHolder(string path, FileShare share)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "LazyCat.UiChecks.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        start.ArgumentList.Add("--hold-archive-test-file");
        start.ArgumentList.Add(path);
        start.ArgumentList.Add(share.ToString());
        var process = Process.Start(start)!;
        try
        {
            var ready = process.StandardOutput.ReadLineAsync();
            Pump(ready);
            if (ready.Result == "ready") return process;
            throw new IOException("The test process could not hold the archive.");
        }
        catch
        {
            using (process) ReleaseHolder(process);
            throw;
        }
    }

    private static void ReleaseHolder(Process process)
    {
        process.StandardInput.Close();
        if (process.WaitForExit(5000)) return;
        process.Kill();
        process.WaitForExit(5000);
    }
}
