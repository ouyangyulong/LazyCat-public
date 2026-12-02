using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckWindowsNativeExtractionAsk(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "ask-" + Guid.NewGuid().ToString("N"))).FullName;
        var archive = Path.Combine(area, "ask.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        { using var writer = new StreamWriter(zip.CreateEntry("same.txt").Open()); writer.Write("new payload"); }
        var cases = new[] { "Skip", "Replace", "KeepBoth", "Cancel" };
        var requestedCase = Environment.GetEnvironmentVariable("LAZYCAT_NATIVE_ASK_CASE");
        if (requestedCase == "ProgressCancel")
        {
            Console.WriteLine("NATIVE PROGRESS CANCEL CASE");
            var type = typeof(WindowsSystemArchiveTool).Assembly.GetType("LazyCat.Services.WindowsExtractionProgress")!;
            var run = type.GetMethod("RunAsync", BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(typeof(int));
            var stopped = false;
            Func<CancellationToken, Task<int>> action = async token =>
            {
                try { await Task.Delay(TimeSpan.FromMinutes(4), token); return 0; }
                finally { stopped = true; }
            };
            var work = (Task<int>)run.Invoke(null, [IntPtr.Zero, "fixture.tar", action, CancellationToken.None])!;
            try { Pump(work, 300000); throw new Exception("Native progress cancel did not cancel"); }
            catch (OperationCanceledException) { Check(work.IsCanceled && stopped, "Windows system progress Cancel stops the pending native extraction before returning"); }
            return;
        }
        if (requestedCase is not null && !cases.Contains(requestedCase)) throw new ArgumentException("Unknown native conflict test case");
        foreach (var choice in requestedCase is null ? cases : new[] { requestedCase })
        {
            Console.WriteLine("NATIVE ASK CASE: " + choice);
            var target = Directory.CreateDirectory(Path.Combine(area, choice)).FullName;
            var existing = Path.Combine(target, "same.txt"); File.WriteAllText(existing, "old payload");
            File.SetLastWriteTimeUtc(existing, DateTime.UtcNow.AddDays(-2));
            var cancelled = false;
            try
            {
                Pump(ZipExtraction.ExtractAsync(new WindowsSystemArchiveTool(), ZipContentSource.Root(archive),
                    [new(new(archive, "same.txt"), "same.txt", false, 11)], target, ExtractionConflict.Ask, default), 300000);
            }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled == (choice == "Cancel") && File.ReadAllText(existing) == (choice == "Replace" ? "new payload" : "old payload"),
                "Real Windows conflict choice preserves/replaces/cancels correctly: " + choice);
            Check(Directory.EnumerateFiles(target).Count() == (choice == "KeepBoth" ? 2 : 1)
                && !Directory.EnumerateDirectories(target, ".LazyCat-extract-*").Any(),
                "Real Windows conflict outcome has truthful output and no staging leftovers: " + choice);
        }
    }
    private static void CheckWindowsSystemExtraction(string fixture)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var area = Directory.CreateDirectory(Path.Combine(fixture, "run-" + Guid.NewGuid().ToString("N"))).FullName;
        var tool = new WindowsSystemArchiveTool(showNativeDialogs: false);
        Check(ArchiveExtractionTools.Find() is PreferredArchiveExtractionTool, "Windows tries the system tool before probing installed third-party tools");
        bool Available(string path) { var task = tool.CanExtractAsync(path, default); Pump(task); return task.Result; }
        void Reject(Task task, string label)
        {
            try { Pump(task, 30000); throw new Exception("Accepted unsupported extraction: " + label); }
            catch (Exception) when (task.IsFaulted || task.IsCanceled) { Check(true, label); }
        }
        var data = new Dictionary<string, string> { ["folder/one.txt"] = "one", ["folder/sub/two.txt"] = "two", ["folder/.hidden"] = "hidden",
            ["中文 日本語 😀.txt"] = "Unicode", ["selected [x] '100%'.txt"] = "brackets", ["selected x '100%'.txt"] = "unselected match", ["outside.txt"] = "unselected" };
        foreach (var extension in new[] { "zip", "cbz" })
        {
            var archive = Path.Combine(area, "系统 所选." + extension);
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                zip.CreateEntry("empty/");
                foreach (var (name, text) in data) { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(text); }
            }
            Check(Available(archive), extension + ": ordinary Unicode ZIP is enabled without installed tools");
            ContentItem Item(string name, bool directory = false) => new(new(archive, name), name, directory, null);
            var selected = new[] { Item("folder", true), Item("empty", true), Item("中文 日本語 😀.txt"), Item("selected [x] '100%'.txt") };
            var hash = SHA256.HashData(File.ReadAllBytes(archive));
            var target = Path.Combine(area, "selected-" + extension);
            Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(archive), selected, target, ExtractionConflict.Ask, default), 30000);
            Check(data.Where(pair => pair.Key is not ("outside.txt" or "selected x '100%'.txt")).All(pair => File.ReadAllText(Path.Combine(target, pair.Key)) == pair.Value)
                && Directory.Exists(Path.Combine(target, "empty")) && !File.Exists(Path.Combine(target, "outside.txt"))
                && !File.Exists(Path.Combine(target, "selected x '100%'.txt")), extension + ": exact selected files, hidden descendants, empty directories and Unicode names are preserved");
            Check(!Directory.EnumerateDirectories(target, ".LazyCat-extract-*").Any() && hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(archive))),
                extension + ": temporary content is cleaned and source bytes stay unchanged");
            File.SetAttributes(archive, File.GetAttributes(archive) | FileAttributes.ReadOnly);
            var attributes = File.GetAttributes(archive);
            try
            {
                Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(archive), [Item("中文 日本語 😀.txt")], Path.Combine(area, "readonly-" + extension), ExtractionConflict.Ask, default));
                Check(File.GetAttributes(archive) == attributes && hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(archive))), extension + ": extracting a read-only source preserves its attributes and content");
            }
            finally { File.SetAttributes(archive, attributes & ~FileAttributes.ReadOnly); }
            var conflict = Directory.CreateDirectory(Path.Combine(area, "conflict-" + extension)).FullName;
            var existing = Path.Combine(conflict, "中文 日本語 😀.txt"); File.WriteAllText(existing, "old");
            Reject(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(archive), [Item("中文 日本語 😀.txt")], conflict, ExtractionConflict.Skip, default),
                extension + ": unsupported automatic Skip is rejected; production uses native conflict choices");
            Check(File.ReadAllText(existing) == "old", extension + ": rejected automatic policies cannot overwrite the existing file");
            Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(archive), [Item("中文 日本語 😀.txt")], conflict, ExtractionConflict.KeepBoth, default));
            Check(File.ReadAllText(existing) == "old" && Directory.EnumerateFiles(conflict).Count() == 2
                && Directory.EnumerateFiles(conflict).Any(path => File.ReadAllText(path) == "Unicode"), extension + ": native KeepBoth creates another file without overwriting");
            Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(archive), [Item("中文 日本語 😀.txt")], conflict, ExtractionConflict.Replace, default));
            Check(File.ReadAllText(existing) == "Unicode", extension + ": explicit native Replace publishes the validated new file");
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            Reject(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(archive), selected, Path.Combine(area, "cancelled-" + extension), ExtractionConflict.Ask, cancel.Token), extension + ": pre-cancelled extraction creates no output");
        }
        var encrypted = Path.Combine(area, "encrypted.zip");
        using (var zip = new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(File.Create(encrypted)) { Password = "Synthetic123" })
        { zip.PutNextEntry(new ICSharpCode.SharpZipLib.Zip.ZipEntry("one.txt")); zip.Write(new byte[] { 1, 2, 3 }); zip.CloseEntry(); zip.Finish(); }
        Check(!Available(encrypted), "Encrypted ZIP stays unavailable until a reliable system password workflow is adapted");
        var invalid = Path.Combine(area, "unsafe.zip");
        using (var zip = ZipFile.Open(invalid, ZipArchiveMode.Create)) { using var writer = new StreamWriter(zip.CreateEntry("../escape.txt").Open()); writer.Write("unsafe"); }
        Check(!Available(invalid), "Unsafe paths disable native extraction before invocation");
        foreach (var pair in new[] { ("a.txt", "A.txt"), ("a", "a/child.txt"), ("CON.txt", "safe.txt") })
        {
            var path = Path.Combine(area, "ambiguous-" + Guid.NewGuid().ToString("N") + ".zip");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) { zip.CreateEntry(pair.Item1); zip.CreateEntry(pair.Item2); }
            Check(!Available(path), "Case aliases, file/directory conflicts and DOS devices stay unavailable: " + pair.Item1);
        }
        var corrupt = Path.Combine(area, "corrupt.zip");
        using (var zip = ZipFile.Open(corrupt, ZipArchiveMode.Create))
        { using var writer = new StreamWriter(zip.CreateEntry("payload.txt", CompressionLevel.NoCompression).Open()); writer.Write("fixture checksum payload"); }
        var bytesToDamage = File.ReadAllBytes(corrupt); var offset = 30 + BitConverter.ToUInt16(bytesToDamage, 26) + BitConverter.ToUInt16(bytesToDamage, 28);
        bytesToDamage[offset] ^= 1; File.WriteAllBytes(corrupt, bytesToDamage);
        var corruptTarget = Path.Combine(area, "corrupt-output");
        Reject(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(corrupt), [new(new(corrupt, "payload.txt"), "payload.txt", false, null)], corruptTarget, ExtractionConflict.Ask, default),
            "A corrupt native ZIP result is rejected before publishing");
        Check(!Directory.EnumerateFileSystemEntries(corruptTarget).Any(), "Failed decoding/checksum validation leaves no final output or staging tree");
        var cancelArchive = Path.Combine(area, "系统 所选.cbz");
        Check(Available(cancelArchive), "Cancellation fixture is a native-supported archive");
        var cancelTarget = Directory.CreateDirectory(Path.Combine(area, "cancel-in-progress")).FullName;
        using (var cancel = new CancellationTokenSource())
        using (var watcher = new FileSystemWatcher(cancelTarget))
        {
            watcher.Created += (_, args) => { if (args.Name?.StartsWith(".LazyCat-extract-", StringComparison.Ordinal) == true) cancel.Cancel(); };
            watcher.EnableRaisingEvents = true;
            Reject(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(cancelArchive), [new(new(cancelArchive, "中文 日本語 😀.txt"), "中文 日本語 😀.txt", false, null)], cancelTarget, ExtractionConflict.Ask, cancel.Token),
                "Cancellation after native staging starts is propagated");
            Check(cancel.IsCancellationRequested && !Directory.EnumerateFileSystemEntries(cancelTarget).Any(), "In-progress cancellation cleans private staging and publishes no selected file");
        }
        var protectedSource = Path.Combine(area, "source-protection.zip");
        using (var zip = ZipFile.Open(protectedSource, ZipArchiveMode.Create))
        { using var writer = new StreamWriter(zip.CreateEntry("alias.zip").Open()); writer.Write("cannot overwrite original"); }
        var protectedHash = SHA256.HashData(File.ReadAllBytes(protectedSource));
        var protectedTarget = Directory.CreateDirectory(Path.Combine(area, "source-protection")).FullName;
        Check(CreateExtractionTestHardLink(Path.Combine(protectedTarget, "alias.zip"), protectedSource, IntPtr.Zero), "Source hard-link protection fixture is created");
        Reject(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(protectedSource), [new(new(protectedSource, "alias.zip"), "alias.zip", false, null)], protectedTarget, ExtractionConflict.Replace, default),
            "A target hard link to the original archive is rejected before native publication");
        Check(protectedHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(protectedSource))), "Hard-link self-overwrite protection preserves original bytes");
        var tar = Path.Combine(area, "ordinary.cbt");
        using (var writer = new TarWriter(File.Create(tar), TarEntryFormat.Pax))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "empty/"));
            foreach (var name in new[] { "folder/one.txt", "outside.txt" })
            { using var bytes = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(name)); writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = bytes }); }
        }
        Check(Available(tar), "ASCII PAX TAR/CBT enables the system tar backend");
        var tarTarget = Path.Combine(area, "tar-output");
        Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(tar), [new(new(tar, "folder"), "folder", true, null), new(new(tar, "empty"), "empty", true, null)], tarTarget, ExtractionConflict.Ask, default));
        Check(File.ReadAllText(Path.Combine(tarTarget, "folder", "one.txt")) == "folder/one.txt" && Directory.Exists(Path.Combine(tarTarget, "empty"))
            && !File.Exists(Path.Combine(tarTarget, "outside.txt")) && !Directory.EnumerateDirectories(tarTarget, ".LazyCat-extract-*").Any(),
            "System tar stages, validates and publishes only selected descendants and empty directories");
        var largeTar = Path.Combine(area, "cancel-large.tar");
        var largeFile = Path.Combine(area, "large-input.bin");
        using (var file = File.Create(largeFile)) file.SetLength(256L * 1024 * 1024);
        using (var writer = new TarWriter(File.Create(largeTar), TarEntryFormat.Pax))
        using (var stream = File.OpenRead(largeFile))
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "large.bin") { DataStream = stream });
        Check(Available(largeTar), "Large TAR cancellation fixture passes native capability inspection");
        var tarCancelTarget = Directory.CreateDirectory(Path.Combine(area, "tar-cancel-in-progress")).FullName;
        using (var cancel = new CancellationTokenSource())
        using (var watcher = new FileSystemWatcher(tarCancelTarget) { IncludeSubdirectories = true })
        {
            watcher.Created += (_, args) => { if (Path.GetFileName(args.FullPath).Contains("large.bin", StringComparison.Ordinal)) cancel.Cancel(); };
            watcher.EnableRaisingEvents = true;
            Reject(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(largeTar), [new(new(largeTar, "large.bin"), "large.bin", false, 256L * 1024 * 1024)], tarCancelTarget, ExtractionConflict.Ask, cancel.Token),
                "Cancellation during actual system tar decoding stops the child process");
            Check(cancel.IsCancellationRequested && !Directory.EnumerateFileSystemEntries(tarCancelTarget).Any(),
                "Cancelled tar decoding leaves no partially published file or request staging");
        }
        var input = Directory.CreateDirectory(Path.Combine(area, "fixture-input")).FullName;
        File.WriteAllText(Path.Combine(input, "one.txt"), "one");
        foreach (var (name, settings) in new[] { ("lzma.7z", new[] { "-m0=LZMA2", "-mhc=off" }), ("copy.cb7", new[] { "-m0=Copy", "-mhc=off" }) })
        {
            var path = Path.Combine(area, name);
            var start = new ProcessStartInfo(@"C:\Program Files\7-Zip\7z.exe") { WorkingDirectory = input, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "a", "-t7z", "-y", path, "one.txt" }.Concat(settings)) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15000)) { process.Kill(true); throw new TimeoutException(); }
            Task.WaitAll(stdout, stderr); if (process.ExitCode != 0) throw new IOException(stderr.Result);
            Check(Available(path) == (name == "copy.cb7"), name + ": native capability is based on supported compression, not installed 7-Zip");
            if (name == "copy.cb7")
            {
                var target = Path.Combine(area, "seven-output");
                Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(path), [new(new(path, "one.txt"), "one.txt", false, 3)], target, ExtractionConflict.Ask, default));
                Check(File.ReadAllText(Path.Combine(target, "one.txt")) == "one", "Stored 7z/CB7 extracts through system tar without invoking installed extraction applications");
            }
        }
        File.WriteAllText(Path.Combine(input, "two.txt"), "two");
        foreach (var mode in new[] { "plain", "solid", "encrypted" })
        {
            var archive = Path.Combine(area, mode + ".cbr");
            var start = new ProcessStartInfo(@"C:\Program Files\WinRAR\Rar.exe") { WorkingDirectory = input, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "a", "-ma5", "-md1m", "-m3", "-y", "-idq", mode == "solid" ? "-s" : "-s-" }) start.ArgumentList.Add(arg);
            if (mode == "encrypted") start.ArgumentList.Add("-pSynthetic123");
            start.ArgumentList.Add(archive); start.ArgumentList.Add("*.txt");
            using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15000)) { process.Kill(true); throw new TimeoutException(); }
            Task.WaitAll(stdout, stderr); if (process.ExitCode != 0) throw new IOException(stderr.Result);
            Check(Available(archive) == (mode == "plain"), mode + ": system RAR capability rejects solid and encrypted packages");
            if (mode == "plain")
            {
                var target = Path.Combine(area, "rar-output");
                Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(archive), [new(new(archive, "one.txt"), "one.txt", false, 3)], target, ExtractionConflict.Ask, default));
                Check(File.ReadAllText(Path.Combine(target, "one.txt")) == "one" && !File.Exists(Path.Combine(target, "two.txt")), "System RAR/CBR extraction preserves exact selected scope");
            }
        }
        CheckWindowsSystemExtractionMenu(area, Path.Combine(area, "lzma.7z"));
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateExtractionTestHardLink(string name, string existing, IntPtr security);
    private static void CheckWindowsSystemExtractionMenu(string area, string unsupportedArchive)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var parent = Directory.CreateDirectory(Path.Combine(area, "picked-parent")).FullName;
        var window = new ExtractionPickerWindow(area, "system")
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000), ExtractionFolder = parent };
        window.Show();
        try
        {
            var provider = (Func<IArchiveExtractionTool?>)typeof(MainWindow).GetField("extractionToolProvider", flags)!.GetValue(window)!;
            Check(provider() is PreferredArchiveExtractionTool, "Production windows prefer system extraction with an installed-tool fallback");
            var archive = Path.Combine(area, "系统 所选.zip");
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [archive])!);
            typeof(MainWindow).GetMethod("ShowFolderView", flags)!.Invoke(window, null);
            var entries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", flags)!.GetValue(window)!;
            var entry = entries.First(item => item.Name == "folder"); window.FindControl<LazyCat.Controls.FileGrid>("FileList")!.Select(entry);
            var menu = (MenuItem)typeof(MainWindow).GetMethod("CreateExtractionMenu", flags)!.Invoke(window, [entry])!;
            WaitUntil(() => ExtractionDestinations(menu).All(item => item.IsEnabled));
            Check(ExtractionDestinations(menu).All(item => item.IsEnabled), "Native-supported archive asynchronously enables both extraction destinations");
            Pump((Task)typeof(MainWindow).GetMethod("ExtractSelectionAsync", flags)!.Invoke(window, [entry, true])!);
            var named = Path.Combine(parent, "系统 所选");
            Check(File.ReadAllText(Path.Combine(named, "folder", "one.txt")) == "one" && !File.Exists(Path.Combine(named, "outside.txt"))
                && !Directory.Exists(Path.Combine(area, "系统 所选")),
                "Production preview named-folder extraction uses the native backend and chosen location");
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [archive])!);
            var reading = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
            reading.Select(new(archive, "selected [x] '100%'.txt")); typeof(MainWindow).GetMethod("ShowPage", flags)!.Invoke(window, null);
            var readingEntry = (FileEntry)typeof(MainWindow).GetMethod("ReadingOperationTarget", flags)!.Invoke(window, new object?[] { null })!;
            Pump((Task)typeof(MainWindow).GetMethod("ExtractSelectionAsync", flags)!.Invoke(window, [readingEntry, true])!);
            Check(File.ReadAllText(Path.Combine(named, "selected [x] '100%'.txt")) == "brackets"
                && !File.Exists(Path.Combine(named, "selected x '100%'.txt")) && reading.Current!.Location.MemberPath == "selected [x] '100%'.txt"
                && window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,
                "Production reading long-press extraction uses the actual current member without leaving reading");
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [unsupportedArchive])!);
            typeof(MainWindow).GetMethod("ShowFolderView", flags)!.Invoke(window, null);
            entries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", flags)!.GetValue(window)!;
            entry = entries.Single(); window.FindControl<LazyCat.Controls.FileGrid>("FileList")!.Select(entry);
            menu = (MenuItem)typeof(MainWindow).GetMethod("CreateExtractionMenu", flags)!.Invoke(window, [entry])!;
            var unsupported = new WindowsSystemArchiveTool().CanExtractAsync(unsupportedArchive, default); Pump(unsupported);
            var capability = provider()!.CanExtractAsync(unsupportedArchive, default); Pump(capability);
            if (capability.Result) WaitUntil(() => ExtractionDestinations(menu).All(item => item.IsEnabled));
            Check(!unsupported.Result && ExtractionDestinations(menu).All(item => item.IsEnabled == capability.Result),
                "System-unsupported LZMA extraction destinations follow the actual installed fallback capability");
        }
        finally { window.Close(); }
    }
}
