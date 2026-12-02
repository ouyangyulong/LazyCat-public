using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckRarSevenZip(string fixture, string? references)
    {
        var seven = @"C:\Program Files\7-Zip\7z.exe";
        var rar = @"C:\Program Files\WinRAR\Rar.exe";
        if (!File.Exists(seven) || !File.Exists(rar)) throw new InvalidOperationException("This integration check requires installed 7-Zip and WinRAR.");
        var files = Directory.CreateDirectory(Path.Combine(fixture, "input")).FullName;
        Directory.CreateDirectory(Path.Combine(files, "子目录"));
        Directory.CreateDirectory(Path.Combine(files, "empty"));
        using (var pixels = new SkiaSharp.SKBitmap(20, 30))
        using (var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
        {
            File.WriteAllBytes(Path.Combine(files, "01.png"), data.ToArray());
            File.WriteAllBytes(Path.Combine(files, "子目录", "10 日本語.png"), data.ToArray());
        }
        File.WriteAllText(Path.Combine(files, "02 文档.txt"), "Document placeholder");
        File.WriteAllText(Path.Combine(files, "03 nested.rar"), "Do not open this nested archive");
        File.WriteAllText(Path.Combine(files, "子目录", "2.txt"), "Child document");
        static void Run(string exe, string directory, params string[] args)
        {
            var start = new ProcessStartInfo(exe) { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30000)) { process.Kill(true); throw new TimeoutException("Fixture creation timed out"); }
            Task.WaitAll(output, errors);
            if (process.ExitCode != 0) throw new Exception(output.Result + errors.Result);
        }
        var source = new RarSevenZipContentSource();
        var generated = new List<string>();
        foreach (var extension in new[] { ".rar", ".7z" })
        foreach (var mode in new[] { "normal", "solid", "password", "headers" })
        {
            var archive = Path.Combine(fixture, mode + extension);
            if (extension == ".rar")
            {
                var args = new List<string> { "a", "-ma5", "-r", "-ep1", "-idq", "-y", mode == "solid" ? "-s" : "-s-" };
                if (mode is "password" or "headers") args.Add(mode == "headers" ? "-hpsecret" : "-psecret");
                args.Add(archive); args.Add("*"); Run(rar, files, args.ToArray());
            }
            else
            {
                var args = new List<string> { "a", "-t7z", "-y", mode == "solid" ? "-ms=on" : "-ms=off" };
                if (mode is "password" or "headers") args.Add("-psecret");
                if (mode == "headers") args.Add("-mhe=on");
                args.Add(archive); args.Add("*"); Run(seven, files, args.ToArray());
            }
            generated.Add(archive);
            var before = SHA256.HashData(File.ReadAllBytes(archive));
            var encrypted = mode is "password" or "headers";
            var needs = RarSevenZipContentSource.NeedsPasswordAsync(archive, default); Pump(needs);
            Check(needs.Result == encrypted, extension + "/" + mode + ": detects password including encrypted headers");
            if (encrypted)
            {
                var lockedItem = new ContentItem(ContentLocation.Local(archive), Path.GetFileName(archive), false, new FileInfo(archive).Length);
                var lockedPreview = new ThumbnailService(new ContentSources(source)).ReadAsync(lockedItem, default); Pump(lockedPreview);
                Check(lockedPreview.Result is null && ContentDisplayIssues.Get(lockedItem.Location, ContentDisplayScope.Preview) == "文件已加密。"
                    && ArchiveHealth.DamagedMember(archive) is null, extension + "/" + mode + ": missing passwords show encryption without a damage badge");
                if (extension == ".rar" && !UnrarReader.IsAvailable)
                {
                    var unsupported = RarSevenZipContentSource.UnlockAsync(archive, "secret", default);
                    try { Pump(unsupported); throw new Exception("Encrypted RAR5 was accepted without integrity verification"); }
                    catch (NotSupportedException) { }
                    Check(unsupported.IsFaulted && ArchiveHealth.DamagedMember(archive) is null, "RAR5 encryption explicitly unsupported without mislabelling source as damaged");
                    continue;
                }
                var wrong = RarSevenZipContentSource.UnlockAsync(archive, "wrong", default);
                try { Pump(wrong); throw new Exception("Wrong password was accepted"); }
                catch (Exception) when (wrong.IsFaulted) { }
                Check(wrong.IsFaulted, extension + "/" + mode + ": wrong password rejected");
                var unlock = RarSevenZipContentSource.UnlockAsync(archive, "secret", default); Pump(unlock);
            }
            var root = ZipContentSource.Root(archive);
            var list = source.ListAsync(root, default); Pump(list);
            Check(list.Result.Count == 5 && list.Result.Count(item => item.IsDirectory) == 2,
                extension + "/" + mode + ": lists root files, Unicode and empty directories");
            var pages = source.ReadingItemsAsync(root, default); Pump(pages);
            Check(pages.Result.Count == 5 && pages.Result.Any(item => item.Name == "03 nested.rar"), extension + "/" + mode + ": includes descendants and placeholders");
            foreach (var item in pages.Result.Reverse())
            {
                var read = source.OpenReadAsync(item.Location, default); Pump(read);
                using var stream = read.Result; using var actual = new MemoryStream(); stream.CopyTo(actual);
                Check(actual.ToArray().SequenceEqual(File.ReadAllBytes(Path.Combine(files, item.Location.MemberPath!.Replace('/', Path.DirectorySeparatorChar)))),
                    extension + "/" + mode + ": exact content " + item.Name);
            }
            var cover = source.OpenCoverAsync(root, default); Pump(cover);
            using (var read = cover.Result) Check(read?.Item.Name == "01.png", extension + "/" + mode + ": natural first-image cover");
            var child = source.ListAsync(new(archive, "子目录"), default); Pump(child);
            Check(child.Result.Count == 2 && child.Result[0].Name == "2.txt", extension + "/" + mode + ": child natural order");
            Check(source.GetParent(new(archive, "子目录"))!.Matches(root), extension + "/" + mode + ": virtual parent");
            var tool = new InstalledArchiveTool(seven);
            var cmd = tool.CreateCommand(archive, Path.Combine(fixture, "unused"), "list.txt", ExtractionConflict.Ask);
            Check(cmd.ArgumentList.Contains(extension == ".rar" ? "-trar5" : "-t7z") && !cmd.ArgumentList.Any(arg => arg.StartsWith("-p")),
                extension + "/" + mode + ": native extraction uses correct format without cached password");
            if (!encrypted)
            {
                var destination = Path.Combine(fixture, mode + extension + "-extract");
                var extract = ZipExtraction.ExtractAsync(tool, root, list.Result.Where(item => item.Name == "子目录").ToArray(), destination, ExtractionConflict.Replace, default); Pump(extract);
                Check(File.Exists(Path.Combine(destination, "子目录", "10 日本語.png")) && !File.Exists(Path.Combine(destination, "01.png")),
                    extension + "/" + mode + ": extracts exactly the selected folder");
            }
            Check(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(archive))), extension + "/" + mode + ": source archive unchanged");
        }
        if (references is not null)
        {
            foreach (var (name, password) in new[] { ("Rar4.rar", ""), ("Rar5.rar", ""), ("Rar5.crc_blake2.rar", ""),
                ("Rar.solid.rar", ""), ("Rar.encrypted_filesOnly.rar", "test"), ("Rar.encrypted_filesAndHeader.rar", "test"),
                ("7Zip.nonsolid.7z", ""), ("7Zip.solid.7z", ""), ("7Zip.LZMA2.Aes.7z", "testpassword") })
            {
                var archive = Path.Combine(fixture, "reference-" + name); File.Copy(Path.Combine(references, name), archive, true);
                if (password.Length > 0) Pump(RarSevenZipContentSource.UnlockAsync(archive, password, default));
                var destination = Directory.CreateDirectory(Path.Combine(fixture, name + "-reference")).FullName;
                Run(seven, fixture, "x", "-y", "-p" + (password.Length == 0 ? "-" : password), "-o" + destination, archive);
                var pages = source.ReadingItemsAsync(ZipContentSource.Root(archive), default); Pump(pages);
                Check(pages.Result.Count > 0, name + ": upstream fixture index");
                foreach (var item in pages.Result)
                {
                    var read = source.OpenReadAsync(item.Location, default); Pump(read);
                    using var input = read.Result;
                    var expected = SHA256.HashData(File.ReadAllBytes(Path.Combine(destination, item.Location.MemberPath!.Replace('/', Path.DirectorySeparatorChar))));
                    Check(expected.SequenceEqual(SHA256.HashData(input)), name + ": content matches native extraction " + item.Name);
                }
            }
            foreach (var name in new[] { "Rar4.multi.part01.rar", "Rar5.multi.part01.rar" })
            {
                var path = Path.Combine(fixture, name); File.Copy(Path.Combine(references, name), path, true);
                var pending = source.ListAsync(ZipContentSource.Root(path), default);
                try { Pump(pending); throw new Exception("Split archive accepted"); }
                catch (NotSupportedException) { }
                Check(pending.IsFaulted && ArchiveHealth.DamagedMember(path) is null, name + ": rejects split volumes without marking damage");
            }
        }
        foreach (var (original, alias) in new[] { ("normal.rar", "comic.cbr"), ("normal.7z", "comic.cb7") })
        {
            var path = Path.Combine(fixture, alias); File.Copy(Path.Combine(fixture, original), path, true); generated.Add(path);
            var list = source.ReadingItemsAsync(ZipContentSource.Root(path), default); Pump(list);
            Check(list.Result.Count == 5 && FileFormats.IsReadableArchive(path), alias + ": comic extension uses its native decoder");
        }
        var local = new LocalContentSource().ListAsync(ContentLocation.Local(fixture), default, directoriesOnly: true); Pump(local);
        Check(generated.All(path => local.Result.Any(item => item.Location.Matches(ZipContentSource.Root(path)))), "All four extensions participate in tree and adjacent-directory discovery");
        Run(seven, files, "a", "-t7z", "-mx=0", "-y", Path.Combine(fixture, "stored.7z"), "*");
        foreach (var original in new[] { "normal.rar", "stored.7z" })
        {
            var path = Path.Combine(fixture, "damaged-" + original);
            var bytes = File.ReadAllBytes(Path.Combine(fixture, original));
            var imageBytes = File.ReadAllBytes(Path.Combine(files, "01.png"));
            var offset = bytes.AsSpan().IndexOf(imageBytes);
            if (offset < 0) throw new Exception("Stored image fixture unavailable");
            bytes[offset + 40] ^= 1; File.WriteAllBytes(path, bytes);
            var pending = source.OpenReadAsync(new(path, "01.png"), default);
            try { Pump(pending); throw new Exception("Damaged payload accepted"); }
            catch (InvalidDataException) { }
            Check(pending.IsFaulted && ArchiveHealth.DamagedMember(path) == "01.png", original + ": CRC detects corrupt payload and marks the exact member");
        }
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel(); var pending = source.ListAsync(ZipContentSource.Root(generated[0]), cancelled.Token);
            try { Pump(pending); } catch (OperationCanceledException) { }
            Check(pending.IsCanceled, "Cancelled archive request returns cancellation");
        }

        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")), new SortSettingsStore(Path.Combine(fixture, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumbs.json")), themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "playback.json")), windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        object? Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(window, args);
        var reading = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
        try
        {
            foreach (var path in generated.Where(path => Path.GetFileName(path).StartsWith("normal") || Path.GetFileName(path).StartsWith("comic")))
            {
                Pump((Task)Call("OpenFilePath", path)!);
                WaitUntil(() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible && typeof(MainWindow).GetField("bitmap", flags)!.GetValue(window) is not null);
                Check(reading.Pages.Count == 5 && reading.Current?.Name == "01.png", Path.GetExtension(path) + ": opens directly in reader with all pages");
                reading.Select(new(path, "02 文档.txt")); Call("ShowPage");
                WaitUntil(() => FilePlaceholderPages.FileName((Avalonia.Media.Imaging.Bitmap?)typeof(MainWindow).GetField("bitmap", flags)!.GetValue(window)) == "02 文档.txt");
                Check(true, Path.GetExtension(path) + ": unsupported member renders placeholder");
            }
        }
        finally { window.Close(); }
        RarSevenZipContentSource.ClearPasswords();
        CheckZipPasswordWindow(fixture, Path.Combine(fixture, "headers.7z"), "secret");
        if (UnrarReader.IsAvailable)
            CheckZipPasswordWindow(fixture, Path.Combine(fixture, "headers.rar"), "secret");
        if (references is not null)
            CheckZipPasswordWindow(fixture, Path.Combine(fixture, "reference-Rar.encrypted_filesAndHeader.rar"), "test");
    }
}
