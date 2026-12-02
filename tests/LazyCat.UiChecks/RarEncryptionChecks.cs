using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckRarEncryption(string fixture, bool native)
    {
        Check(UnrarReader.IsAvailable, "Product output includes the current platform's official UnRAR reader");
        var rar = Environment.GetEnvironmentVariable("LAZYCAT_TEST_RAR") ?? @"C:\Program Files\WinRAR\Rar.exe";
        if (!Path.IsPathFullyQualified(rar) || !File.Exists(rar))
            throw new InvalidOperationException("RAR fixture generation requires WinRAR, or LAZYCAT_TEST_RAR pointing to the official RAR command.");
        var input = Directory.CreateDirectory(Path.Combine(fixture, "input")).FullName;
        Directory.CreateDirectory(Path.Combine(input, "子目录🔑"));
        var payload = new byte[8 * 1024 * 1024]; new Random(1024).NextBytes(payload);
        File.WriteAllBytes(Path.Combine(input, "01.bin"), payload);
        using var pixels = new SkiaSharp.SKBitmap(24, 36);
        using var image = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var png = image.ToArray();
        File.WriteAllBytes(Path.Combine(input, "02.png"), png);
        File.WriteAllBytes(Path.Combine(input, "子目录🔑", "03.png"), png);
        const string password = "中文 日本語-密码-🔑-123";
        var source = new RarSevenZipContentSource();
        var paths = new List<string>();
        foreach (var mode in new[] { "data", "headers", "solid-blake" })
        {
            var archive = Path.Combine(fixture, mode + ".rar"); paths.Add(archive);
            var info = new ProcessStartInfo(rar) { WorkingDirectory = input,
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "a", "-ma5", "-md1m", "-y", "-r", "-idq", "-ep1", mode == "data" ? "-p" + password : "-hp" + password }) info.ArgumentList.Add(arg);
            if (mode == "solid-blake") { info.ArgumentList.Add("-m3"); info.ArgumentList.Add("-s"); info.ArgumentList.Add("-htb"); }
            else { info.ArgumentList.Add("-m0"); info.ArgumentList.Add("-s-"); }
            info.ArgumentList.Add(archive); info.ArgumentList.Add("*");
            using (var process = Process.Start(info)!)
            {
                var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30000)) { process.Kill(true); throw new TimeoutException("RAR fixture creation timed out"); }
                Task.WaitAll(stdout, stderr);
                if (process.ExitCode != 0) throw new IOException(stdout.Result + stderr.Result);
            }
            var hash = SHA256.HashData(File.ReadAllBytes(archive));
            var needs = RarSevenZipContentSource.NeedsPasswordAsync(archive, default); Pump(needs);
            Check(needs.Result, mode + ": encrypted RAR5 requires credentials");
            var wrong = RarSevenZipContentSource.UnlockAsync(archive, "wrong", default);
            try { Pump(wrong); throw new Exception("Wrong RAR5 password accepted"); } catch (Exception) when (wrong.IsFaulted) { }
            Check(ArchiveHealth.DamagedMember(archive) is null, mode + ": wrong password does not mark damage");
            var stillLocked = RarSevenZipContentSource.NeedsPasswordAsync(archive, default); Pump(stillLocked);
            Check(stillLocked.Result, mode + ": rejected credentials are not cached");
            Pump(RarSevenZipContentSource.UnlockAsync(archive, password, default));
            var unlocked = RarSevenZipContentSource.NeedsPasswordAsync(archive, default); Pump(unlocked);
            Check(!unlocked.Result, mode + ": Unicode password validates and is cached for this session");
            var list = source.ReadingItemsAsync(ZipContentSource.Root(archive), default); Pump(list);
            Check(list.Result.Count == 3, mode + ": locked names and child directories unlock normally");
            foreach (var item in list.Result.Reverse())
            {
                var pending = source.OpenReadAsync(item.Location, default); Pump(pending);
                using var stream = pending.Result;
                var expected = item.Name == "01.bin" ? payload : png;
                Check(SHA256.HashData(stream).SequenceEqual(SHA256.HashData(expected)), mode + ": native verified bytes match original " + item.Name);
            }
            var cover = source.OpenCoverAsync(ZipContentSource.Root(archive), default); Pump(cover);
            using (var content = cover.Result!) Check(content.Item.Name == "02.png" && SHA256.HashData(content.Stream).SequenceEqual(SHA256.HashData(png)), mode + ": encrypted cover reads correctly");
            var itemImage = list.Result.Single(item => item.Name == "02.png");
            var properties = new FilePropertyReader().ReadAsync(itemImage, default); Pump(properties);
            Check(properties.Result.Values[PropertyField.PixelDimensions].Contains("24"), mode + ": encrypted image dimensions use the same native reader");
            var preview = new ThumbnailService(new ContentSources(source)).ReadAsync(new(ContentLocation.Local(archive), Path.GetFileName(archive), false, null), default); Pump(preview);
            using (var bitmap = preview.Result) Check(bitmap is not null, mode + ": encrypted archive thumbnail is available after unlocking");
            var cbr = Path.Combine(fixture, mode + ".cbr"); File.Copy(archive, cbr);
            Pump(RarSevenZipContentSource.UnlockAsync(cbr, password, default));
            var aliasRead = source.OpenReadAsync(new(cbr, "02.png"), default); Pump(aliasRead);
            using (var stream = aliasRead.Result) Check(SHA256.HashData(stream).SequenceEqual(SHA256.HashData(png)), mode + ": CBR alias decrypts with native verification");
            var damaged = Path.Combine(fixture, mode + "-damaged.rar");
            var bytes = File.ReadAllBytes(archive); bytes[bytes.Length / 2] ^= 1; File.WriteAllBytes(damaged, bytes);
            var rejected = Task.Run(() => UnrarReader.Read(damaged, "01.bin", payload.Length, password, default));
            try { Pump(rejected); throw new Exception("Corrupt encrypted RAR5 bytes were published"); } catch (ArchiveDecryptionException) { }
            Check(rejected.IsFaulted && ArchiveHealth.DamagedMember(damaged) is null, mode + ": failed native integrity check never returns data or guesses damage from an ambiguous password/data failure");
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                var cancelled = Task.Run(() => UnrarReader.Read(archive, "01.bin", payload.Length, password, cancel.Token), cancel.Token);
                try { Pump(cancelled); throw new Exception("Cancellation ignored"); } catch (OperationCanceledException) { }
                Check(cancelled.IsCanceled, mode + ": pre-cancelled native request never publishes bytes");
            }
            Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(archive))), mode + ": source bytes remain unchanged");
            using (var released = new FileStream(archive, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Check(true, mode + ": handles release after success, failure and cancellation");
            File.SetLastWriteTimeUtc(archive, File.GetLastWriteTimeUtc(archive).AddSeconds(5));
            var changed = RarSevenZipContentSource.NeedsPasswordAsync(archive, default); Pump(changed);
            Check(changed.Result, mode + ": changed archive invalidates credentials");
        }
        try { using var large = UnrarReader.Read(paths[0], "01.bin", ZipContentSource.MaxMemberBytes + 1, password, default); throw new Exception("Oversized member accepted"); }
        catch (NotSupportedException) { Check(true, "Native member size is rejected before allocating its output"); }
        RarSevenZipContentSource.ClearPasswords();
        CheckZipPasswordWindow(fixture, paths[0], password);
        CheckZipPasswordWindow(fixture, paths[1], password);
        CheckRarEncryptedExtraction(fixture, paths[1], password);
        if (native)
        {
            Pump(RarSevenZipContentSource.UnlockAsync(paths[1], password, default));
            var output = Path.Combine(fixture, "native-extracted");
            var tool = new InstalledArchiveTool(@"C:\Program Files\WinRAR\WinRAR.exe", true);
            Console.WriteLine("NATIVE PASSWORD REQUIRED: generated Unicode fixture password");
            Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(paths[1]), new[] { new ContentItem(new(paths[1], "02.png"), "02.png", false, png.Length) },
                output, ExtractionConflict.Ask, default), 180000);
            Check(File.ReadAllBytes(Path.Combine(output, "02.png")).SequenceEqual(png) && Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length == 1,
                "Real WinRAR decrypts the selected image from an encrypted-header RAR5 after native password entry");
            RarSevenZipContentSource.ClearPasswords();
        }
    }

    private static void CheckRarEncryptedExtraction(string fixture, string archive, string password)
    {
        var tool = new RecordingExtractionTool();
        var parent = Directory.CreateDirectory(Path.Combine(fixture, "extract-destination")).FullName;
        var window = new ExtractionPickerWindow(fixture, "extract", () => tool)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000), ExtractionFolder = parent };
        window.Show();
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        try
        {
            Pump(RarSevenZipContentSource.UnlockAsync(archive, password, default));
            var open = typeof(MainWindow).GetMethod("OpenFilePath", flags)!;
            Pump((Task)open.Invoke(window, new object[] { archive })!);
            var reading = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
            reading.Select(new(archive, "02.png"));
            typeof(MainWindow).GetMethod("ShowPage", flags)!.Invoke(window, null);
            WaitUntil(() => window.FindControl<Image>("PageImage")!.Source is Avalonia.Media.Imaging.Bitmap bitmap
                && bitmap.PixelSize.Width == 24 && bitmap.PixelSize.Height == 36 && FilePlaceholderPages.FileName(bitmap) is null);
            Check(true, "Encrypted RAR5 image is displayed in the actual reader, not a placeholder");
            var target = (FileEntry)typeof(MainWindow).GetMethod("ReadingOperationTarget", flags)!.Invoke(window, new object?[] { null })!;
            var menu = (MenuItem)typeof(MainWindow).GetMethod("CreateExtractionMenu", flags)!.Invoke(window, new object[] { target })!;
            Check(ExtractionDestinations(menu).All(item => item.IsEnabled), "Encrypted RAR5 can reach the reading extraction menu after unlocking");
            Pump((Task)typeof(MainWindow).GetMethod("ExtractSelectionAsync", flags)!.Invoke(window, new object[] { target, true })!);
            Check(tool.Calls == 1 && File.Exists(Path.Combine(parent, Path.GetFileNameWithoutExtension(archive), "02.png"))
                && window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible, "Unlocked encrypted-header RAR5 plans exact current-page extraction and preserves reading");
        }
        finally { window.Close(); RarSevenZipContentSource.ClearPasswords(); }
    }
}
