using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckSystemExtraction(string fixture)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("This integration check uses Apple's system bsdtar and AppKit.");
        var archive = Path.Combine(fixture, "系统 所选.cbz");
        var data = new Dictionary<string, string>
        {
            ["folder/one.txt"] = "one", ["folder/sub/two.txt"] = "two", ["folder/.hidden"] = "hidden",
            ["selected [x] '100%'.txt"] = "brackets", ["star*.txt"] = "literal star", ["starX.txt"] = "unselected star",
            ["quest?.txt"] = "literal question", ["questX.txt"] = "unselected question", ["-C"] = "literal option",
            ["^anchors$.txt"] = "literal anchors", ["中文 日本語 😀.txt"] = "Unicode", ["other/one.txt"] = "unselected basename",
            ["outside.txt"] = "unselected"
        };
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            zip.CreateEntry("folder/"); zip.CreateEntry("empty/");
            foreach (var (name, text) in data) { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(text); }
        }
        var hash = SHA256.HashData(File.ReadAllBytes(archive));
        ContentItem Item(string member, bool directory = false) => new(new(archive, member), member, directory, null);
        var selected = new[] { Item("folder", true), Item("empty", true), Item("selected [x] '100%'.txt"), Item("star*.txt"),
            Item("quest?.txt"), Item("-C"), Item("^anchors$.txt"), Item("中文 日本語 😀.txt") };
        var tool = new MacSystemArchiveTool();
        var available = tool.CanExtractAsync(archive, default); Pump(available);
        Check(available.Result, "The system backend is available without invoking an installed archive application");
        var target = Path.Combine(fixture, "selected");
        Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(archive), selected, target, ExtractionConflict.Ask, default));
        foreach (var item in data.Where(pair => !pair.Key.StartsWith("other/") && !new[] { "outside.txt", "starX.txt", "questX.txt" }.Contains(pair.Key)))
            Check(File.ReadAllText(Path.Combine(target, item.Key)) == item.Value, "Exact selected output: " + item.Key);
        Check(!File.Exists(Path.Combine(target, "outside.txt")) && !File.Exists(Path.Combine(target, "starX.txt"))
            && !File.Exists(Path.Combine(target, "questX.txt")) && !Directory.Exists(Path.Combine(target, "other")),
            "Literal glob characters, repeated basenames and list-file options never expand the selection");
        Check(Directory.Exists(Path.Combine(target, "empty")) && !Directory.EnumerateDirectories(target, ".LazyCat-extract-*").Any(),
            "Empty directories survive and request staging is removed");
        foreach (var policy in new[] { ExtractionConflict.Replace, ExtractionConflict.KeepBoth, ExtractionConflict.Skip })
        {
            var output = Directory.CreateDirectory(Path.Combine(fixture, "conflict-" + policy)).FullName;
            var name = "selected [x] '100%'.txt"; File.WriteAllText(Path.Combine(output, name), "old");
            var calls = 0;
            var interactive = new MacSystemArchiveTool((collision, _) =>
            {
                calls++; Check(collision.CanReplace && collision.Destination == Path.Combine(output, name), "Collision identifies the actual selected file and target");
                return Task.FromResult<ExtractionConflict?>(policy);
            });
            Pump(ZipExtraction.ExtractAsync(interactive, ZipContentSource.Root(archive), [Item(name)], output, ExtractionConflict.Ask, default));
            Check(calls == 1 && File.ReadAllText(Path.Combine(output, name)) == (policy == ExtractionConflict.Replace ? "brackets" : "old"),
                "Only an actual collision asks once and respects " + policy);
            if (policy == ExtractionConflict.KeepBoth)
                Check(File.ReadAllText(Path.Combine(output, "selected [x] '100%' (2).txt")) == "brackets", "Keep Both retains both complete files");
        }
        var cancelledTarget = Directory.CreateDirectory(Path.Combine(fixture, "cancelled")).FullName;
        File.WriteAllText(Path.Combine(cancelledTarget, "-C"), "old");
        var cancelTool = new MacSystemArchiveTool((_, _) => Task.FromResult<ExtractionConflict?>(null));
        try { Pump(ZipExtraction.ExtractAsync(cancelTool, ZipContentSource.Root(archive), [Item("-C")], cancelledTarget, ExtractionConflict.Ask, default)); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { Check(File.ReadAllText(Path.Combine(cancelledTarget, "-C")) == "old", "Cancelling a collision preserves the old target"); }
        Check(!Directory.EnumerateDirectories(cancelledTarget, ".LazyCat-extract-*").Any(), "Cancelling releases request staging");
        File.WriteAllText(Path.Combine(cancelledTarget, "quest?.txt"), "existing");
        File.Delete(Path.Combine(cancelledTarget, "-C"));
        try
        {
            Pump(ZipExtraction.ExtractAsync(cancelTool, ZipContentSource.Root(archive), [Item("-C"), Item("quest?.txt")], cancelledTarget, ExtractionConflict.Ask, default));
            throw new Exception("Partial cancellation ignored");
        }
        catch (OperationCanceledException)
        {
            Check(File.ReadAllText(Path.Combine(cancelledTarget, "-C")) == "literal option" && File.ReadAllText(Path.Combine(cancelledTarget, "quest?.txt")) == "existing",
                "Cancelling after a completed item retains that item and preserves the conflicting old file");
        }
        var merge = Directory.CreateDirectory(Path.Combine(fixture, "merge")).FullName;
        Directory.CreateDirectory(Path.Combine(merge, "folder")); File.WriteAllText(Path.Combine(merge, "folder", "existing.txt"), "keep");
        Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(archive), [Item("folder", true)], merge, ExtractionConflict.Ask, default));
        Check(File.ReadAllText(Path.Combine(merge, "folder", "existing.txt")) == "keep" && File.ReadAllText(Path.Combine(merge, "folder", "one.txt")) == "one",
            "An existing directory merges selected descendants without deleting unrelated files");
        var keepHidden = new MacSystemArchiveTool((_, _) => Task.FromResult<ExtractionConflict?>(ExtractionConflict.KeepBoth));
        Pump(ZipExtraction.ExtractAsync(keepHidden, new(archive, "folder"), [new(new(archive, "folder/.hidden"), ".hidden", false, null)], merge, ExtractionConflict.Ask, default));
        Check(File.ReadAllText(Path.Combine(merge, "folder", ".hidden")) == "hidden" && File.ReadAllText(Path.Combine(merge, "folder", ".hidden (2)")) == "hidden",
            "Keep Both preserves the leading dot of hidden files");
        var blocked = Directory.CreateDirectory(Path.Combine(fixture, "directory-collision")).FullName;
        File.WriteAllText(Path.Combine(blocked, "folder"), "old file");
        var directoryTool = new MacSystemArchiveTool((collision, _) =>
        {
            Check(collision.IsDirectory && !collision.CanReplace, "A directory cannot silently replace an existing file");
            return Task.FromResult<ExtractionConflict?>(ExtractionConflict.KeepBoth);
        });
        Pump(ZipExtraction.ExtractAsync(directoryTool, ZipContentSource.Root(archive), [Item("folder", true)], blocked, ExtractionConflict.Ask, default));
        Check(File.ReadAllText(Path.Combine(blocked, "folder")) == "old file" && File.ReadAllText(Path.Combine(blocked, "folder (2)", "sub", "two.txt")) == "two",
            "Renaming a conflicting directory remaps its complete descendant paths");
        var linked = Directory.CreateDirectory(Path.Combine(fixture, "linked")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(linked, "folder"), merge);
        try { Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(archive), [Item("folder", true)], linked, ExtractionConflict.Replace, default)); throw new Exception("Target symlink accepted"); }
        catch (IOException) { Check(true, "Target symlinks remain rejected before extraction"); }
        var tar = Path.Combine(fixture, "book.cbt");
        using (var file = File.Create(tar))
        using (var writer = new TarWriter(file, TarEntryFormat.Pax))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "chapter/one.txt") { DataStream = new MemoryStream("tar data"u8.ToArray()) });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "other.txt") { DataStream = new MemoryStream("unselected"u8.ToArray()) });
        }
        var tarCapability = tool.CanExtractAsync(tar, default); Pump(tarCapability);
        Check(tarCapability.Result, "Plain TAR/CBT is supported by system capability detection");
        var tarTarget = Path.Combine(fixture, "tar-output");
        Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(tar), [new(new(tar, "chapter"), "chapter", true, null)], tarTarget, ExtractionConflict.Ask, default));
        Check(File.ReadAllText(Path.Combine(tarTarget, "chapter", "one.txt")) == "tar data" && !File.Exists(Path.Combine(tarTarget, "other.txt")),
            "TAR directory selection retains full member paths without whole-archive extraction");
        var gnu = Path.Combine(fixture, "gnu-times.tar");
        using (var file = File.Create(gnu))
        using (var writer = new TarWriter(file, TarEntryFormat.Gnu))
            writer.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, "one.txt")
            { AccessTime = DateTimeOffset.UtcNow, DataStream = new MemoryStream("GNU data"u8.ToArray()) });
        var gnuCapability = tool.CanExtractAsync(gnu, default); Pump(gnuCapability);
        Check(gnuCapability.Result, "System bsdtar accepts old GNU time fields that the Windows adapter cannot interpret reliably");
        var gnuOutput = Path.Combine(fixture, "gnu-output");
        Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(gnu), [new(new(gnu, "one.txt"), "one.txt", false, null)], gnuOutput, ExtractionConflict.Ask, default));
        Check(File.ReadAllText(Path.Combine(gnuOutput, "one.txt")) == "GNU data", "GNU system extraction keeps the actual member name without weakening Windows safeguards");
        var corrupt = Path.Combine(fixture, "invalid.zip"); File.WriteAllText(corrupt, "invalid");
        var invalid = tool.CanExtractAsync(corrupt, default); Pump(invalid);
        Check(!invalid.Result, "Unsupported or damaged headers do not enable system extraction");
        File.Copy(archive, corrupt, true); invalid = tool.CanExtractAsync(corrupt, default); Pump(invalid);
        Check(invalid.Result, "Replacing an archive invalidates cached extraction capabilities");
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            try { Pump(tool.CanExtractAsync(archive, stop.Token)); throw new Exception("Cancelled capability probe accepted"); }
            catch (OperationCanceledException) { Check(true, "Capability probing respects cancellation, including cache hits"); }
        }
        Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(archive))), "Extraction, conflicts and failures preserve the original archive");
        CheckSystemExtractionReferences(fixture, tool);
        CheckSystemUnicodeArchives(fixture, tool);
        CheckSystemExtractionMenu(fixture, archive);
        CheckSystemExtractionFailures(fixture, tool);
        CheckSystemSourceIdentity(fixture, tool);
        foreach (var (button, expected) in new[] { ("保留两份", (ExtractionConflict?)ExtractionConflict.KeepBoth), ("替换", ExtractionConflict.Replace),
            ("跳过", ExtractionConflict.Skip), ("取消", (ExtractionConflict?)null) })
            CheckNativeMacExtractionChoice(button, expected);
        CheckNativeMacExtractionChoice(null, null);
    }

    private static void CheckSystemSourceIdentity(string fixture, MacSystemArchiveTool tool)
    {
        var directory = Directory.CreateDirectory(Path.Combine(fixture, "source-identity")).FullName;
        var archive = Path.Combine(directory, "source.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        { using var writer = new StreamWriter(zip.CreateEntry("source.zip").Open()); writer.Write("must not overwrite the original archive"); }
        var hash = SHA256.HashData(File.ReadAllBytes(archive));
        var aliases = new[] { Path.Combine(fixture, "symlink.zip"), Path.Combine(fixture, "hardlink.zip") };
        File.CreateSymbolicLink(aliases[0], archive);
        var start = new System.Diagnostics.ProcessStartInfo("/bin/ln") { UseShellExecute = false };
        start.ArgumentList.Add(archive); start.ArgumentList.Add(aliases[1]);
        using (var process = System.Diagnostics.Process.Start(start)!)
        { process.WaitForExit(); if (process.ExitCode != 0) throw new Exception("Hardlink fixture creation failed"); }
        foreach (var alias in aliases)
        {
            try
            {
                Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(alias), [new(new(alias, "source.zip"), "source.zip", false, null)],
                    directory, ExtractionConflict.Replace, default));
                throw new Exception("A source alias bypassed original-archive protection");
            }
            catch (IOException)
            {
                Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(archive))) && hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(alias)))
                    && !Directory.EnumerateDirectories(directory, ".LazyCat-extract-*").Any(),
                    "File identity protects the original archive through " + Path.GetFileName(alias));
            }
        }
    }

    private static void CheckSystemUnicodeArchives(string fixture, MacSystemArchiveTool tool)
    {
        var input = Directory.CreateDirectory(Path.Combine(fixture, "unicode-input")).FullName;
        Directory.CreateDirectory(Path.Combine(input, "章节 😀"));
        File.WriteAllText(Path.Combine(input, "章节 😀", "日本語 [1].txt"), "Unicode member bytes");
        File.WriteAllText(Path.Combine(input, "outside.txt"), "unselected");
        var seven = Path.Combine(fixture, "中文 7z.7z");
        Generate("/usr/bin/tar", ["-cf", seven, "--format=7zip", "-C", input, "--", "章节 😀", "outside.txt"]);
        Verify(seven);
        var rar = Environment.GetEnvironmentVariable("LAZYCAT_TEST_RAR");
        if (rar is not null && File.Exists(rar))
        {
            var path = Path.Combine(fixture, "中文 RAR.rar");
            Generate(rar, ["a", "-ma5", "-s-", "-r", "-ep1", "-idq", "-y", path, "章节 😀", "outside.txt"]);
            Verify(path);
        }
        else Console.WriteLine("SKIP: set LAZYCAT_TEST_RAR to generate an independent Unicode RAR5 fixture");
        void Generate(string executable, string[] args)
        {
            var start = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = input,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = System.Diagnostics.Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15000)) { process.Kill(true); throw new TimeoutException("Unicode fixture creation did not finish"); }
            Task.WaitAll(stdout, stderr);
            if (process.ExitCode != 0) throw new Exception(stdout.Result + stderr.Result);
        }
        void Verify(string path)
        {
            var capability = tool.CanExtractAsync(path, default); Pump(capability);
            Check(capability.Result, "Unicode archive capability: " + Path.GetFileName(path));
            var output = Path.Combine(fixture, Path.GetFileName(path) + "-unicode-output");
            Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(path), [new(new(path, "章节 😀"), "章节 😀", true, null)], output, ExtractionConflict.Ask, default));
            Check(File.ReadAllText(Path.Combine(output, "章节 😀", "日本語 [1].txt")) == "Unicode member bytes" && !File.Exists(Path.Combine(output, "outside.txt")),
                "Unicode archive/member paths preserve the exact selected directory: " + Path.GetExtension(path));
        }
    }

    private static void CheckSystemExtractionReferences(string fixture, MacSystemArchiveTool tool)
    {
        var references = Environment.GetEnvironmentVariable("LAZYCAT_TEST_ARCHIVES");
        if (references is null) { Console.WriteLine("SKIP: set LAZYCAT_TEST_ARCHIVES for public RAR/7z fixture coverage"); return; }
        foreach (var name in new[] { "Rar.rar", "Rar5.rar", "Rar5.solid.rar", "7Zip.nonsolid.7z", "7Zip.solid.7z" })
        {
            var path = Path.Combine(references, name); var capability = tool.CanExtractAsync(path, default); Pump(capability);
            Check(capability.Result, "System capability: " + name);
            var output = Path.Combine(fixture, name + "-selected");
            Pump(ZipExtraction.ExtractAsync(tool, new(path, "jpg"), [new(new(path, "jpg/test.jpg"), "test.jpg", false, null)], output, ExtractionConflict.Ask, default));
            using var reference = ZipFile.OpenRead(Path.Combine(references, "Zip.deflate.zip"));
            using var input = reference.GetEntry("jpg/test.jpg")!.Open(); using var expected = new MemoryStream(); input.CopyTo(expected);
            Check(File.ReadAllBytes(Path.Combine(output, "jpg/test.jpg")).SequenceEqual(expected.ToArray()) && !Directory.Exists(Path.Combine(output, "exe")),
                "System exact selected extraction matches independent bytes: " + name);
        }
        foreach (var name in new[] { "Rar.solid.rar", "Rar5.encrypted_filesOnly.rar", "Rar5.encrypted_filesAndHeader.rar", "7Zip.encryptedFiles.7z" })
        {
            var capability = tool.CanExtractAsync(Path.Combine(references, name), default); Pump(capability);
            Check(!capability.Result, "Unsupported system features remain unavailable: " + name);
        }
    }

    private static void CheckSystemExtractionMenu(string fixture, string original)
    {
        var archive = Path.Combine(fixture, "menu-capability.cbz"); File.Copy(original, archive);
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(fixture, "sort.json")), thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumbs.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "theme.json")), playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "playback.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json"))) { ShowInTaskbar = false, Opacity = 0, Position = new(-20000, -20000) };
        window.Show();
        try
        {
            using var entry = new FileEntry(new(new(archive, "folder"), "folder", true, null));
            var menu = (MenuItem)typeof(MainWindow).GetMethod("CreateExtractionMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [entry])!;
            // Selection semantics are unchanged: an unrelated virtual entry cannot enable extraction.
            Check(!menu.IsEnabled, "System availability never bypasses the existing archive selection rules");
            Check(menu.Items.OfType<MenuItem>().Select(item => ((TextBlock)item.Header!).Text).SequenceEqual(new[] { "解压到...", "解压到（menu-capability）" }),
                "Existing extraction labels and both destinations are unchanged");
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, null,
                [typeof(ContentLocation), typeof(ContentLocation), typeof(bool), typeof(int?), typeof(bool), typeof(bool)], null)!;
            Pump((Task)open.Invoke(window, [ZipContentSource.Root(archive), null, false, null, false, true])!);
            Layout(window);
            var entries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", flags)!.GetValue(window)!;
            var folder = entries.Single(item => item.Name == "folder");
            window.FindControl<LazyCat.Controls.FileGrid>("FileList")!.Select(folder);
            menu = (MenuItem)typeof(MainWindow).GetMethod("CreateExtractionMenu", flags)!.Invoke(window, [folder])!;
            WaitUntil(() => ExtractionDestinations(menu).All(item => item.IsEnabled));
            Check(ExtractionDestinations(menu).All(item => item.IsEnabled), "A supported archive enables both extraction destinations without MacZip");
            var provider = (Func<IArchiveExtractionTool?>)typeof(MainWindow).GetField("extractionToolProvider", flags)!.GetValue(window)!;
            Check(provider() is MacSystemArchiveTool, "The actual Mac window selects the system backend rather than depending on an installed GUI app");
            using (var encrypted = new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(File.Create(archive)))
            {
                encrypted.Password = "fixture";
                encrypted.PutNextEntry(new ICSharpCode.SharpZipLib.Zip.ZipEntry("folder/one.txt"));
                encrypted.Write("encrypted"u8); encrypted.CloseEntry(); encrypted.Finish();
            }
            var capability = provider()!.CanExtractAsync(archive, default); Pump(capability);
            Check(!capability.Result, "Encrypted ZIP extraction remains unavailable even if its reading password could be entered in LazyCat");
            menu = (MenuItem)typeof(MainWindow).GetMethod("CreateExtractionMenu", flags)!.Invoke(window, [folder])!;
            Check(ExtractionDestinations(menu).All(item => !item.IsEnabled),
                "Actual menu disables unsupported current archive features, including changed archive files");
        }
        finally { window.Close(); }
    }

    private static void CheckSystemExtractionFailures(string fixture, MacSystemArchiveTool tool)
    {
        var corrupt = Path.Combine(fixture, "crc-failure.zip");
        using (var zip = ZipFile.Open(corrupt, ZipArchiveMode.Create))
            foreach (var name in new[] { "one.txt", "two.txt" })
            { using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.NoCompression).Open()); writer.Write(name == "one.txt" ? "first" : "unique-corruption-payload"); }
        var bytes = File.ReadAllBytes(corrupt); var offset = bytes.AsSpan().IndexOf("unique-corruption-payload"u8); bytes[offset] ^= 1; File.WriteAllBytes(corrupt, bytes);
        var output = Path.Combine(fixture, "crc-output");
        try
        {
            Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(corrupt), [new(new(corrupt, "one.txt"), "one.txt", false, null),
                new(new(corrupt, "two.txt"), "two.txt", false, null)], output, ExtractionConflict.Replace, default));
            throw new Exception("Native CRC failure accepted");
        }
        catch (IOException) { Check(!Directory.EnumerateFileSystemEntries(output).Any(), "Native checksum failures publish no partial outputs and remove staging"); }
        var large = Path.Combine(fixture, "cancel-large.zip");
        using (var zip = ZipFile.Open(large, ZipArchiveMode.Create))
        using (var stream = zip.CreateEntry("payload.bin", CompressionLevel.NoCompression).Open())
        {
            var block = new byte[1024 * 1024]; RandomNumberGenerator.Fill(block);
            for (var i = 0; i < 64; i++) stream.Write(block);
        }
        var capability = tool.CanExtractAsync(large, default); Pump(capability);
        var destination = Path.Combine(fixture, "cancel-process");
        using (var cancel = new CancellationTokenSource())
        {
            var task = ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(large), [new(new(large, "payload.bin"), "payload.bin", false, null)],
                destination, ExtractionConflict.Replace, cancel.Token);
            cancel.CancelAfter(10);
            try { Pump(task); throw new Exception("Process cancellation ignored"); }
            catch (OperationCanceledException) { Check(!Directory.Exists(destination) || !Directory.EnumerateFileSystemEntries(destination).Any(),
                "Cancelling system extraction stops the child and releases its request-only outputs"); }
        }
        var exitTarget = Path.Combine(fixture, "exit-process");
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { typeof(Program).Assembly.Location, "--system-extraction-exit-worker", large, exitTarget }) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(15000)) { process.Kill(true); throw new TimeoutException("Exit cleanup worker did not finish"); }
        Task.WaitAll(stdout, stderr);
        Check(process.ExitCode == 0 && stdout.Result.Contains("EXIT_DURING_SYSTEM_EXTRACTION")
            && Directory.Exists(exitTarget) && !Directory.EnumerateFileSystemEntries(exitTarget).Any(),
            "A real independent process exit kills active system extraction and clears staging before termination: " + stderr.Result);
    }

    private static int SystemExtractionExitWorker(string archive, string destination)
    {
        try
        {
            var tool = new MacSystemArchiveTool();
            if (!tool.CanExtractAsync(archive, default).GetAwaiter().GetResult()) return 2;
            var task = tool.ExtractAsync(archive, destination, ["payload.bin"], ExtractionConflict.Replace, default);
            var field = typeof(MacSystemArchiveTool).GetField("processes", BindingFlags.Static | BindingFlags.NonPublic)!;
            var processes = field.GetValue(null)!; var count = processes.GetType().GetProperty("Count")!;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 5000)
            {
                if ((int)count.GetValue(processes)! > 0)
                { Console.WriteLine("EXIT_DURING_SYSTEM_EXTRACTION"); Console.Out.Flush(); Environment.Exit(0); }
                if (task.IsCompleted) break;
                Thread.Sleep(1);
            }
            return 3;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void CheckNativeMacExtractionChoice(string? button, ExtractionConflict? expected)
    {
        var type = typeof(MacExtractionConflictDialog).Assembly.GetType("LazyCat.Services.MacModalRunLoopTimer")!;
        using var cancel = new CancellationTokenSource();
        var watch = System.Diagnostics.Stopwatch.StartNew(); var clicked = false;
        Action choose = () =>
        {
            var app = MacDialogNative.Send(MacDialogNative.objc_getClass("NSApplication"), MacDialogNative.Selector("sharedApplication"));
            var modal = MacDialogNative.Send(app, MacDialogNative.Selector("modalWindow"));
            if (modal == 0) return;
            if (button is null) { cancel.Cancel(); clicked = true; return; }
            nint Find(nint view)
            {
                if (MacDialogNative.SendArg(view, MacDialogNative.Selector("isKindOfClass:"), MacDialogNative.objc_getClass("NSButton")) != 0)
                {
                    var title = MacDialogNative.Send(MacDialogNative.Send(view, MacDialogNative.Selector("title")), MacDialogNative.Selector("UTF8String"));
                    if (Marshal.PtrToStringUTF8(title) == button) return view;
                }
                var children = MacDialogNative.Send(view, MacDialogNative.Selector("subviews"));
                var count = MacDialogNative.Send(children, MacDialogNative.Selector("count"));
                for (nint i = 0; i < count; i++) { var found = Find(MacDialogNative.SendArg(children, MacDialogNative.Selector("objectAtIndex:"), i)); if (found != 0) return found; }
                return 0;
            }
            var selected = Find(MacDialogNative.Send(modal, MacDialogNative.Selector("contentView")));
            if (selected != 0 && !clicked) { clicked = true; MacDialogNative.SendArg(selected, MacDialogNative.Selector("performClick:"), 0); }
            if (watch.ElapsedMilliseconds > 5000) MacDialogNative.SendArg(app, MacDialogNative.Selector("stopModalWithCode:"), 1003);
        };
        using var timer = (IDisposable)type.GetMethod("Start", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [choose])!;
        try
        {
            var task = MacExtractionConflictDialog.ResolveAsync(new("same.txt", "/test/same.txt", false, true), cancel.Token); Pump(task, 10000);
            Check(clicked && task.Result == expected, "Real AppKit conflict button: " + button);
        }
        catch (OperationCanceledException) when (button is null) { Check(clicked, "Closing/cancelling aborts the actual AppKit modal loop safely"); }
    }
    private static class MacDialogNative
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        internal static nint Selector(string name) => sel_registerName(name);
        [DllImport(ObjC)] internal static extern nint objc_getClass(string name);
        [DllImport(ObjC)] private static extern nint sel_registerName(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern nint Send(nint receiver, nint selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern nint SendArg(nint receiver, nint selector, nint value);
    }
}
