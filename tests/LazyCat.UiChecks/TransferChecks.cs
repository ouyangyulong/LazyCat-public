using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckTransfers(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "run-" + Guid.NewGuid().ToString("N"))).FullName;
        var source = Directory.CreateDirectory(Path.Combine(area, "source")).FullName;
        var copy = Directory.CreateDirectory(Path.Combine(area, "copy")).FullName;
        var moved = Directory.CreateDirectory(Path.Combine(area, "moved")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(source, "folder")).FullName;
        var child = Path.Combine(folder, "child.txt"); File.WriteAllText(child, "folder content");
        var file = Path.Combine(source, "file.txt"); File.WriteAllText(file, "file content");
        ContentLocation L(string path) => ContentLocation.Local(path);
        void Reject(Action action, string label)
        {
            try { action(); throw new Exception("Accepted invalid transfer: " + label); }
            catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException) { Check(true, label); }
        }
        Reject(() => FileTransfer.Plan([L(file)], source), "Copy/move cannot target its source directory");
        Reject(() => FileTransfer.Plan([L(folder)], folder), "A directory cannot be transferred into itself");
        var descendant = Directory.CreateDirectory(Path.Combine(folder, "sub")).FullName;
        Reject(() => FileTransfer.Plan([L(folder)], descendant), "A directory cannot be transferred into a descendant");
        Reject(() => FileTransfer.Plan([new ContentLocation(file, "member.png")], copy), "Archive members stay outside filesystem copy/move");
        Reject(() => FileTransfer.Plan([L(Path.GetPathRoot(source)!)], copy), "Filesystem roots cannot be transferred");
        Check(FileTransfer.Plan([L(folder), L(child), L(folder)], copy).Length == 1,
            "Selected parents, descendants and duplicates produce one transfer root");
        var engine = new FileTransfer(showNativeDialogs: false);
        TransferReport Run(ContentLocation[] selected, string destination, bool move, FileTransfer? backend = null)
        {
            var work = (backend ?? engine).RunAsync(selected, destination, move, default);
            Pump(work, 20000); return work.Result;
        }
        var copied = Run([L(file), L(folder)], copy, false);
        Check(copied.Completed.Count == 2 && copied.ErrorCount == 0 && copied.Changes.All(change => change.IsCopy)
            && File.ReadAllText(Path.Combine(copy, "file.txt")) == "file content"
            && File.ReadAllText(Path.Combine(copy, "folder", "child.txt")) == "folder content"
            && File.Exists(file) && File.Exists(child), "Native copy preserves source files and recursively copies a selected folder");
        var collision = Run([L(file)], copy, false);
        if (OperatingSystem.IsMacOS())
            Check(collision.Completed.Count == 1 && collision.ErrorCount == 0
                && File.ReadAllText(Path.Combine(copy, "file_副本.txt")) == "file content"
                && collision.Entries.Single().Destination == Path.Combine(copy, "file_副本.txt")
                && collision.Changes.Single().After == Path.Combine(copy, "file_副本.txt"),
                "Mac collisions complete under a suffix and report the actual destination");
        else
            Check(collision.Completed.Count == 0 && collision.ErrorCount > 0 && File.ReadAllText(Path.Combine(copy, "file.txt")) == "file content",
                "Noninteractive conflict checks cannot silently overwrite an existing destination");
        var renamed = Run([L(file), L(folder)], moved, true);
        Check(renamed.Completed.Count == 2 && renamed.ErrorCount == 0 && !File.Exists(file) && !Directory.Exists(folder)
            && File.Exists(Path.Combine(moved, "file.txt")) && File.Exists(Path.Combine(moved, "folder", "child.txt"))
            && renamed.Changes.Count(change => !change.IsCopy) == 2,
            "Native move records actual root destinations and removes sources only after success");
        var newTarget = Directory.CreateDirectory(Path.Combine(copy, "new target")).FullName;
        var named = Run([L(Path.Combine(moved, "file.txt"))], newTarget, false);
        Check(named.Completed.Count == 1 && File.Exists(Path.Combine(copy, "new target", "file.txt")),
            "A folder created through destination selection is accepted as an ordinary copy destination");
        Reject(() => Pump(engine.RunAsync([L(Path.Combine(moved, "file.txt"))], Path.Combine(copy, "missing"), false, default)),
            "Transfer requires the destination chosen by the folder picker to exist");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { Pump(engine.RunAsync([L(Path.Combine(moved, "file.txt"))], copy, true, cancelled.Token)); throw new Exception("Cancelled transfer ran"); }
            catch (OperationCanceledException) { Check(File.Exists(Path.Combine(moved, "file.txt")), "Cancelled transfer performs no source mutation"); }
        }
        var portableTarget = Directory.CreateDirectory(Path.Combine(area, "portable")).FullName;
        var portable = Run([L(Path.Combine(moved, "file.txt")), L(Path.Combine(moved, "folder"))], portableTarget, false,
            backend: new FileTransfer(useNative: false));
        Check(portable.Completed.Count == 2 && portable.Changes.Count <= 2 && File.Exists(Path.Combine(portableTarget, "folder", "child.txt")),
            "Portable fallback streams folder contents while retaining bounded root-level copy metadata");
        var another = Path.Combine(moved, "another.txt"); File.WriteAllText(another, "another");
        var partial = Run([L(Path.Combine(moved, "file.txt")), L(another)], portableTarget, false, backend: new FileTransfer(useNative: false));
        Check(partial.Completed.Count == (OperatingSystem.IsMacOS() ? 2 : 1)
            && partial.ErrorCount == (OperatingSystem.IsMacOS() ? 0 : 1) && File.Exists(Path.Combine(portableTarget, "another.txt")),
            "A batch retains successful copies and applies its platform's collision policy");
        if (OperatingSystem.IsMacOS()) CheckMacTransferSuffixes(area);
        if (OperatingSystem.IsWindows())
        {
            var nativePartial = Directory.CreateDirectory(Path.Combine(area, "native-partial")).FullName;
            var nativePartialTarget = Directory.CreateDirectory(Path.Combine(area, "native-partial-target")).FullName;
            var batch = Enumerable.Range(0, 3).Select(i => Path.Combine(nativePartial, $"{i}.txt")).ToArray();
            foreach (var path in batch) File.WriteAllText(path, "partial move fixture");
            using (var held = new FileStream(batch[1], FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var failed = Run(batch.Select(L).ToArray(), nativePartialTarget, true);
                Check(failed.Completed.Count == 1 && failed.ErrorCount > 0 && !failed.Cancelled
                    && !File.Exists(batch[0]) && File.Exists(batch[1]) && File.Exists(batch[2])
                    && File.Exists(Path.Combine(nativePartialTarget, "0.txt")),
                    "A native move failure retains the locked and unstarted sources, records completed items and does not mislabel failure as cancellation");
            }
            CheckNativeTransferCancel(Path.Combine(moved, "file.txt"), copy);
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            var sink = new PlatformTrashService.Windows.TransferSink(new TransferReport([]), false, cancel.Token);
            Check(sink.UpdateProgress(10, 1) < 0, "Native progress callbacks propagate cancellation to the Shell copy engine");
            CheckNativeCopyReplacement(area);
            var crossParent = Path.Combine(Path.GetTempPath(), "LazyCat-transfer-" + Guid.NewGuid().ToString("N"));
            if (!FileOrdering.PathComparer.Equals(Path.GetPathRoot(crossParent), Path.GetPathRoot(area)))
            {
                Directory.CreateDirectory(crossParent);
                var crossSource = Path.Combine(moved, "cross-volume.txt"); File.WriteAllText(crossSource, "cross volume");
                var crossFolder = Directory.CreateDirectory(Path.Combine(moved, "cross-volume-folder")).FullName;
                File.WriteAllText(Path.Combine(crossFolder, "inside.txt"), "inside cross volume");
                Directory.CreateDirectory(Path.Combine(crossFolder, "empty"));
                var cross = Run([L(crossSource), L(crossFolder)], crossParent, true);
                var crossMovedFolder = Path.Combine(crossParent, "cross-volume-folder");
                Check(cross.Completed.Count == 2 && !File.Exists(crossSource) && !Directory.Exists(crossFolder)
                    && File.ReadAllText(Path.Combine(crossParent, "cross-volume.txt")) == "cross volume"
                    && File.ReadAllText(Path.Combine(crossMovedFolder, "inside.txt")) == "inside cross volume"
                    && Directory.Exists(Path.Combine(crossMovedFolder, "empty")),
                    "Real cross-volume native move preserves file/folder content and empty subdirectories before removing sources");
                File.Delete(Path.Combine(crossParent, "cross-volume.txt"));
                File.Delete(Path.Combine(crossMovedFolder, "inside.txt")); Directory.Delete(Path.Combine(crossMovedFolder, "empty"));
                Directory.Delete(crossMovedFolder); Directory.Delete(crossParent);
            }
        }
        CheckTransferWindow(area);
    }

    private static void CheckNativeTransferCancel(string source, string destination)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var cancel = new CancellationTokenSource();
        var work = new FileTransfer().RunAsync([ContentLocation.Local(source)], destination, false, cancel.Token);
        var native = IntPtr.Zero;
        try
        {
            WaitUntil(() =>
            {
                NativeDialogCheck.PumpMessages();
                NativeDialogCheck.EnumWindows((window, _) =>
                {
                    NativeDialogCheck.GetWindowThreadProcessId(window, out var process);
                    if (process != Environment.ProcessId || !NativeDialogCheck.IsWindowVisible(window)) return true;
                    var title = new System.Text.StringBuilder(256); NativeDialogCheck.GetWindowText(window, title, title.Capacity);
                    if (title.Length == 0) return true;
                    Console.WriteLine("Native transfer conflict: " + title);
                    native = window; return false;
                }, IntPtr.Zero);
                return native != IntPtr.Zero;
            }, 10000);
            Check(!work.IsCompleted, "A real destination collision waits for the Windows conflict UI instead of overwriting silently");
            NativeDialogCheck.PostMessage(native, 0x0010, IntPtr.Zero, IntPtr.Zero);
            WaitUntil(() => { NativeDialogCheck.PumpMessages(); return work.IsCompleted; }, 10000);
            Pump(work);
            Check(work.Result.Cancelled && work.Result.Completed.Count == 0 && File.Exists(source)
                && File.ReadAllText(Path.Combine(destination, "file.txt")) == "file content",
                "Cancelling a real native conflict keeps both source and existing destination and reports no completed copy");
        }
        finally
        {
            cancel.Cancel();
            if (!work.IsCompleted && native != IntPtr.Zero) NativeDialogCheck.PostMessage(native, 0x0010, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private static void CheckTransferWindow(string area)
    {
        var source = Directory.CreateDirectory(Path.Combine(area, "ui-source")).FullName;
        var destination = Directory.CreateDirectory(Path.Combine(area, "ui-destination")).FullName;
        var copy = Directory.CreateDirectory(Path.Combine(area, "ui-copy")).FullName;
        for (var i = 0; i < 2; i++)
        {
            using var pixels = new SkiaSharp.SKBitmap(120, 200); pixels.Erase(SkiaSharp.SKColors.Teal);
            using var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var output = File.Create(Path.Combine(source, $"{i}.png")); data.SaveTo(output);
        }
        File.WriteAllText(Path.Combine(source, "notes.txt"), "notes");
        var store = new RecentFilesStore(Path.Combine(area, "recent.json"));
        var window = new MainWindow(store, sortSettings: new SortSettingsStore(Path.Combine(area, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumbs.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(area, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(area, "playback.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(area, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Get(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        typeof(MainWindow).GetField("transfers", flags)!.SetValue(window, new FileTransfer(showNativeDialogs: false));
        var reading = (ReadingSession)Get("reading")!;
        var grid = window.FindControl<FileGrid>("FileList")!;
        void Ready() => WaitUntil(() => Get("displayedPageNumbers") is ValueTuple<int, int, int, int> shown
            && shown.Item1 == reading.Index && shown.Item2 == reading.SpreadStart && shown.Item3 == reading.SpreadEnd
            && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible && !window.FindControl<PageTurnOverlay>("PageTurnEffect")!.IsVisible);
        TransferReport? Run(ContentLocation[] selected, string target, bool move)
        { var task = (Task<TransferReport?>)Call("RunTransferAsync", selected, target, move, false)!; Pump(task, 20000); return task.Result; }
        window.Show();
        try
        {
            var first = Path.Combine(source, "0.png");
            Pump((Task)Call("OpenFilePath", first)!); Ready();
            Call("PageLayoutClick", null, new RoutedEventArgs()); Ready();
            var plan = reading.MixedLayout;
            var result = Run([ContentLocation.Local(first)], copy, false); Ready();
            Check(result?.Completed.Count == 1 && File.Exists(first) && store.Files.Contains(first)
                && reading.Current!.Location.FilePath == first && reading.MixedLayout == plan,
                "Copying a reading page preserves source, recent history, current page and unchanged mixed grouping");
            if (OperatingSystem.IsMacOS())
            {
                result = Run([ContentLocation.Local(first)], copy, false); Ready();
                Check(result?.Changes.Single().After == Path.Combine(copy, "0_副本.png")
                    && reading.Current!.Location.FilePath == first && store.Files.Contains(first),
                    "A suffixed copy leaves the current reading page and recent source path unchanged");
                File.Copy(first, Path.Combine(destination, "0.png"));
            }
            result = Run([ContentLocation.Local(first)], destination, true); Ready();
            var actual = Path.Combine(destination, OperatingSystem.IsMacOS() ? "0_副本.png" : "0.png");
            Check(result?.Completed.Count == 1 && reading.Current!.Location.FilePath == actual && reading.Source!.FilePath == destination
                && store.Files.Contains(actual) && !store.Files.Contains(first) && !File.Exists(first),
                "Moving a reading page follows its actual new folder and rewrites recent-file paths");
            Call("ShowFileContextMenu", window.FindControl<Grid>("ReaderArea"), Call("CurrentOperationTarget"));
            var readingMenu = window.FindControl<Grid>("ReaderArea")!.ContextMenu!;
            var readerLabels = readingMenu.Items.OfType<MenuItem>().Select(item => item.Header as string).ToArray();
            var zoom = Array.IndexOf(readerLabels, "缩放");
            var speed = Array.IndexOf(readerLabels, "播放速度");
            Check(zoom >= 0 && zoom < speed && speed < Array.IndexOf(readerLabels, "复制到...")
                && !readerLabels.Any(label => label is "打开" or "刷新" or "单页" or "双页" or "重命名" or "提取"),
                "Local reading places zoom and playback speed before copy and hides archive commands");
            readingMenu.Close();
            Call("ShowFolderView");
            Pump((Task)typeof(MainWindow).GetMethod("OpenDirectory", flags, null, [typeof(string), typeof(string)], null)!
                .Invoke(window, [source, null])!); Layout(window);
            var entries = (List<FileEntry>)Get("currentEntries")!;
            grid.Select(entries.First(entry => entry.Name == "1.png"));
            grid.SelectWithModifiers(entries.First(entry => entry.Name == "notes.txt"), OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
            Call("ShowFileContextMenu", grid, grid.SelectedEntry);
            var menu = grid.ContextMenu!.Items.OfType<MenuItem>().ToArray();
            Check(!menu.Any(item => item.Header as string is "剪切" or "粘贴")
                && menu.Single(item => item.Header as string == "复制到...").Items.Count == 0
                && menu.Single(item => item.Header as string == "移动到...").Items.Count == 0
                && !menu.Any(item => (item.Header as string)?.StartsWith("打包至", StringComparison.Ordinal) == true),
                "Context menu exposes direct copy/move actions without submenus, cut/paste or packing");
            grid.ContextMenu.Close();
            typeof(MainWindow).GetField("fileOperationBusy", flags)!.SetValue(window, true);
            var status = window.FindControl<TextBlock>("StatusText")!;
            status.Text = "正在等待文件读取结束…";
            Call("UpdateBrowsingStatus");
            Check(status.Text == "正在等待文件读取结束…",
                "Browsing updates preserve the file-operation waiting status");
            typeof(MainWindow).GetField("fileOperationBusy", flags)!.SetValue(window, false);
            var selected = grid.SelectedEntries.Select(entry => entry.Location).ToArray();
            grid.Select(entries.First(entry => entry.Name == "1.png"));
            Call("ShowFileContextMenu", grid, grid.SelectedEntry);
            var gridLabels = grid.ContextMenu!.Items.Select(item => item is MenuItem option ? option.Header as string : "|").ToArray();
            Check(gridLabels.SequenceEqual(new[] { "打开", "使用默认应用打开",
                OperatingSystem.IsMacOS() ? "在 Finder 中显示" : "在资源管理器中显示",
                "刷新", "|", "复制到...", "移动到...", "|", "重命名",
                OperatingSystem.IsMacOS() ? "移动到废纸篓" : "移动到回收站" }),
                "Single local selection shows the exact menu order, with no archive or layout placeholders");
            grid.ContextMenu.Close();
            grid.SelectAll();
            var batchTarget = Directory.CreateDirectory(Path.Combine(destination, "batch")).FullName;
            result = Run(selected, batchTarget, false);
            Check(result?.Completed.Count == 2 && File.Exists(Path.Combine(destination, "batch", "notes.txt"))
                && File.Exists(Path.Combine(destination, "batch", "1.png")) && grid.SelectedEntries.Count == 2,
                "Multi-selection copy into a new folder retains browsing selection and creates both files");
            Call("ShowFileContextMenu", grid, null);
            Check(grid.ContextMenu!.Items.OfType<MenuItem>().Select(item => item.Header as string)
                .SequenceEqual(new[] { "刷新", "缩略图大小", "分组", "排序" }),
                "Blank-area menu starts with Refresh and uses the requested order");
            grid.ContextMenu.Close();
            if (OperatingSystem.IsWindows())
            {
                var locked = Path.Combine(source, "notes.txt");
                var failedTarget = Directory.CreateDirectory(Path.Combine(destination, "failed-move")).FullName;
                using var held = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read);
                var failed = (Task<TransferReport?>)Call("RunTransferAsync", new[] { ContentLocation.Local(locked) }, failedTarget, true, true)!;
                WaitUntil(() => failed.IsCompleted || window.OwnedWindows.Any());
                Check(failed.IsCompleted && !window.OwnedWindows.Any(), "Windows move failure never opens a second LazyCat error/result dialog");
                Pump(failed);
                Check(failed.Result?.Completed.Count == 0 && File.Exists(locked)
                    && window.FindControl<TextBlock>("StatusText")!.Text!.Contains("未完成", StringComparison.Ordinal),
                    "A failed move preserves its source and retains the nonmodal status result");
                var copyTarget = Directory.CreateDirectory(Path.Combine(destination, "failed-copy")).FullName;
                File.WriteAllText(Path.Combine(copyTarget, "notes.txt"), "existing copy target");
                failed = (Task<TransferReport?>)Call("RunTransferAsync", new[] { ContentLocation.Local(locked) }, copyTarget, false, true)!;
                WaitUntil(() => failed.IsCompleted || window.OwnedWindows.Any());
                Check(failed.IsCompleted && !window.OwnedWindows.Any(), "Windows copy conflicts never open a second LazyCat error/result dialog");
                Pump(failed);
                Check(failed.Result?.Completed.Count == 0 && failed.Result.ErrorCount > 0
                    && File.ReadAllText(Path.Combine(copyTarget, "notes.txt")) == "existing copy target"
                    && window.FindControl<TextBlock>("StatusText")!.Text!.Contains("未完成", StringComparison.Ordinal),
                    "A failed native copy keeps the target and reports its outcome in the status text");
                failed = (Task<TransferReport?>)Call("RunTransferAsync", new[] { ContentLocation.Local(locked) }, source, false, true)!;
                WaitUntil(() => failed.IsCompleted || window.OwnedWindows.Any());
                Check(failed.IsCompleted && !window.OwnedWindows.Any(), "Windows copy validation failures also stay nonmodal");
                Pump(failed);
                failed = (Task<TransferReport?>)Call("RunTransferAsync", new[] { ContentLocation.Local(Path.Combine(source, "1.png")), ContentLocation.Local(locked) }, copyTarget, false, true)!;
                WaitUntil(() => failed.IsCompleted || window.OwnedWindows.Any());
                Check(failed.IsCompleted && !window.OwnedWindows.Any(), "Windows partial copy outcomes stay nonmodal");
                Pump(failed);
                Check(failed.Result?.Completed.Count == 1 && failed.Result.ErrorCount > 0
                    && File.Exists(Path.Combine(copyTarget, "1.png")) && File.ReadAllText(Path.Combine(copyTarget, "notes.txt")) == "existing copy target",
                    "Partial copy preserves completed content and reports only its unfinished selection");
                failed = (Task<TransferReport?>)Call("RunTransferAsync", new[] { ContentLocation.Local(locked) }, source, true, true)!;
                WaitUntil(() => failed.IsCompleted || window.OwnedWindows.Any());
                Check(failed.IsCompleted && !window.OwnedWindows.Any(), "Windows move validation failures also stay nonmodal");
                Pump(failed);
            }
            using (var virtualEntry = new FileEntry(new ContentItem(new ContentLocation(Path.Combine(source, "book.zip"), "member.png"), "member.png", false, null)))
            {
                Call("ShowFileContextMenu", grid, virtualEntry);
                Check(!grid.ContextMenu!.Items.OfType<MenuItem>().Any(item => item.Header as string is "复制到..." or "移动到..."),
                    "Read-only archive member context cannot activate filesystem copy/move");
                grid.ContextMenu.Close();
            }
            var archive = Path.Combine(source, "book.zip");
            using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
                System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, Path.Combine(source, "1.png"), "page.png");
            Pump((Task)Call("OpenFilePath", archive)!); Ready();
            if (OperatingSystem.IsMacOS()) File.Copy(archive, Path.Combine(destination, "book.zip"));
            result = Run([ContentLocation.Local(archive)], destination, true); Ready();
            Check(result?.Completed.Count == 1 && reading.Source!.FilePath == Path.Combine(destination, OperatingSystem.IsMacOS() ? "book_副本.zip" : "book.zip")
                && reading.Current!.Location.MemberPath == "page.png" && !File.Exists(archive),
                "Moving a currently read archive transfers its physical file and reopens the same virtual reading page");
        }
        finally { window.Close(); }
    }
}
