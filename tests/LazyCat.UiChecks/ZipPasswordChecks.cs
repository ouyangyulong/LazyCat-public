using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;
using ICSharpCode.SharpZipLib.Zip;

internal static partial class Program
{
    private static void CheckZipPasswords(string fixture)
    {
        ZipPasswords.Clear();
        const string password = "LazyCat-test-密码-2026";
        using var pixels = new SkiaSharp.SKBitmap(20, 30);
        using var png = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var bytes = png.ToArray();
        var source = new ZipContentSource();
        var archives = new List<string>();
        foreach (var aes in new[] { 0, 128, 256 })
        {
            var path = Path.Combine(fixture, $"encrypted-{aes}.zip");
            archives.Add(path);
            using (var zip = new ZipOutputStream(File.Create(path), StringCodec.FromEncoding(System.Text.Encoding.UTF8)
                .WithZipCryptoEncoding(System.Text.Encoding.UTF8)) { Password = password })
            {
                foreach (var name in new[] { "目录/page1.png", "目录/page2.png" })
                {
                    zip.PutNextEntry(new ZipEntry(name) { AESKeySize = aes, IsUnicodeText = true });
                    zip.Write(bytes); zip.CloseEntry();
                }
                zip.Finish();
            }
            var hash = SHA256.HashData(File.ReadAllBytes(path));
            var location = new ContentLocation(path, "目录/page1.png");
            Pump(source.ListAsync(ZipContentSource.Root(path), default));
            Check(source.ListAsync(ZipContentSource.Root(path), default).Result.Single().Name == "目录",
                $"ZIP/{aes}: encrypted archives list Unicode directories without a password");
            var needs = ZipPasswords.NeedsPasswordAsync(path, default); Pump(needs);
            Check(needs.Result, $"ZIP/{aes}: locked archive requires a password");
            try { Pump(source.OpenReadAsync(location, default)); throw new Exception("Locked member unexpectedly read"); }
            catch (ArchiveEncryptedException ex)
            {
                Check(ContentDisplayIssues.Reason(location, ex) == "文件已加密。" && ArchiveHealth.DamagedMember(path) is null,
                    $"ZIP/{aes}: missing passwords show encryption rather than a damage badge");
            }
            var lockedItem = new ContentItem(ContentLocation.Local(path), Path.GetFileName(path), false, new FileInfo(path).Length);
            var lockedPreview = new ThumbnailService(new ContentSources(source)).ReadAsync(lockedItem, default); Pump(lockedPreview);
            Check(lockedPreview.Result is null && ContentDisplayIssues.Get(lockedItem.Location, ContentDisplayScope.Preview) == "文件已加密。",
                $"ZIP/{aes}: locked cover keeps its file icon with the encryption notice");
            try { Pump(ZipPasswords.UnlockAsync(path, "wrong", default)); throw new Exception("Wrong password accepted"); }
            catch (ZipException) { Check(ZipPasswords.Get(path) is null && ArchiveHealth.DamagedMember(path) is null,
                $"ZIP/{aes}: wrong passwords are not cached and do not mark the archive damaged"); }
            Pump(ZipPasswords.UnlockAsync(path, password, default));
            var read = source.OpenReadAsync(location, default); Pump(read);
            using (var stream = read.Result)
            using (var copy = new MemoryStream())
            { stream.CopyTo(copy); Check(copy.ToArray().SequenceEqual(bytes), $"ZIP/{aes}: decrypted image bytes match the original"); }
            var cover = source.OpenCoverAsync(ZipContentSource.Root(path), default); Pump(cover);
            using (var content = cover.Result) Check(content?.Stream.Length == bytes.Length, $"ZIP/{aes}: decrypted cover is available");
            var thumbnails = new ThumbnailService(new ContentSources(source, new LocalContentSource()));
            var thumbnail = thumbnails.ReadAsync(new ContentItem(location, "page1.png", false, bytes.Length), default); Pump(thumbnail);
            using (var image = thumbnail.Result) Check(image is not null, $"ZIP/{aes}: encrypted image thumbnails decode");
            using (var zip = System.IO.Compression.ZipFile.OpenRead(path))
                Check(ZipExtraction.Plan(zip, new ContentLocation(path, "目录"),
                    new[] { new ContentItem(location, "page1.png", false, bytes.Length) }, fixture, false).SequenceEqual(new[] { "目录/page1.png" }),
                    $"ZIP/{aes}: selected encrypted members are accepted for native extraction");
            Check(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(hash), $"ZIP/{aes}: password operations leave the source unchanged");
            File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(10));
            Check(ZipPasswords.Get(path) is null, $"ZIP/{aes}: changing the archive invalidates its session password");
        }
        var tool = InstalledArchiveTool.Find() as InstalledArchiveTool;
        if (tool is not null)
        {
            Check(!tool.CreateCommand(archives[0], fixture, Path.Combine(fixture, "list.txt"), ExtractionConflict.Ask)
                .ArgumentList.Any(arg => arg.StartsWith("-p", StringComparison.Ordinal)),
                "Native extraction requests its own password without receiving LazyCat's password in process arguments");
            var inputPath = Path.Combine(fixture, "native-page.png");
            File.WriteAllBytes(inputPath, bytes);
            foreach (var method in new[] { "ZipCrypto", "AES128", "AES256" })
            {
                var nativePath = Path.Combine(fixture, "native-" + method + ".zip");
                const string nativePassword = "Synthetic123";
                var command = new System.Diagnostics.ProcessStartInfo(tool.Executable)
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var arg in new[] { "a", "-tzip", "-p" + nativePassword, "-mem=" + method, nativePath, inputPath })
                    command.ArgumentList.Add(arg);
                using var process = System.Diagnostics.Process.Start(command)!;
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                Pump(process.WaitForExitAsync(), 30000); Pump(Task.WhenAll(output, error));
                if (process.ExitCode != 0) throw new Exception("Synthetic encrypted archive creation failed");
                Pump(ZipPasswords.UnlockAsync(nativePath, nativePassword, default));
                var read = source.OpenReadAsync(new ContentLocation(nativePath, "native-page.png"), default); Pump(read);
                using var stream = read.Result;
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                Check(copy.ToArray().SequenceEqual(bytes), "7-Zip-created " + method + " images decrypt correctly with the independent reader");
            }
        }
        CheckEncryptedZipDamage(fixture, archives[2], password);
        CheckZipPasswordWindow(fixture, archives[2], password);
    }

    private static void CheckEncryptedZipDamage(string fixture, string healthyArchive, string password)
    {
        var bytes = File.ReadAllBytes(healthyArchive);
        using var metadata = new System.IO.Compression.ZipArchive(new MemoryStream(bytes));
        var compressedSize = checked((int)metadata.Entries[0].CompressedLength);
        const int local = 0; // This synthetic archive starts directly with its first local header.
        var payload = local + 30 + BitConverter.ToUInt16(bytes, local + 26) + BitConverter.ToUInt16(bytes, local + 28);
        // Change only the final authentication byte, retaining the password verifier and compressed content.
        bytes[payload + compressedSize - 1] ^= 0x40;
        var path = Path.Combine(fixture, "encrypted-auth-damaged.zip");
        File.WriteAllBytes(path, bytes);
        try { Pump(ZipPasswords.UnlockAsync(path, "wrong", default)); throw new Exception("Wrong password accepted for damaged fixture"); }
        catch (ZipException) { Check(ArchiveHealth.DamagedMember(path) is null, "Wrong password alone does not infer damage even on an authenticated-corruption fixture"); }
        var read = ZipPasswords.UnlockAsync(path, password, default);
        try { Pump(read); throw new Exception("Encrypted corruption was accepted"); }
        catch (InvalidDataException)
        {
            Check(ArchiveHealth.DamagedMember(path) is not null && ZipPasswords.Get(path) is null,
                "AES authentication damage is tracked without saving credentials");
            Check(ContentDisplayIssues.PasswordReason(new(path, ""), read.Exception!.GetBaseException()) == "当前压缩包已损坏",
                "Confirmed encrypted corruption uses the common damage notice");
        }
        var entry = new FileEntry(new(ContentLocation.Local(path), Path.GetFileName(path), false, bytes.Length));
        Check(entry.IsArchiveDamaged, "Confirmed encrypted corruption enables the existing red cross badge");
    }

    private static void CheckZipPasswordWindow(string fixture, string archive, string password)
    {
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")),
            new SortSettingsStore(Path.Combine(fixture, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumbs.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "playback.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var open = typeof(MainWindow).GetMethod("OpenFilePath", flags)!;
        bool Cached()
        {
            if (FileFormats.IsZip(archive)) return ZipPasswords.Get(archive) is not null;
            var needs = RarSevenZipContentSource.NeedsPasswordAsync(archive, default); Pump(needs); return !needs.Result;
        }
        window.Show();
        try
        {
            Task Open() => (Task)open.Invoke(window, new object[] { archive })!;
            var pending = Open();
            WaitUntil(() => window.OwnedWindows.Any());
            var dialog = window.OwnedWindows.Single();
            var input = dialog.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "ArchivePasswordInput");
            var accept = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == "确定");
            Check(input.PasswordChar != '\0' && !pending.IsCompleted, "A single modal masked password window precedes reading");
            input.Text = "wrong";
            accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => accept.IsEnabled && dialog.GetVisualDescendants().OfType<TextBlock>()
                .Single(control => control.Name == "ArchivePasswordError").Text is "密码错误，请重试。" or "文件读取失败。");
            Check(!pending.IsCompleted && window.OwnedWindows.Count() == 1 && !Cached(),
                "Wrong password stays in the same window for retry");
            Layout(dialog, 420, 280);
            Check(accept.Bounds.Width > 0 && accept.Bounds.Height > 0, "Password confirmation controls remain visible after an error");
            using (var preview = new RenderTargetBitmap(new PixelSize((int)dialog.Bounds.Width, (int)dialog.Bounds.Height)))
            { preview.Render(dialog); preview.Save(Path.Combine(fixture, "password-dialog.png")); }
            input.Text = password;
            accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(pending, 15000);
            WaitUntil(() => window.FindControl<Image>("PageImage")!.Source is not null);
            Check(!window.OwnedWindows.Any() && window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,
                "Correct password opens the normal image reader without extra dialogs");
            var repeated = Open(); Pump(repeated);
            Check(!window.OwnedWindows.Any(), "Reopening the unchanged archive reuses the session password");
            ZipPasswords.Clear(); RarSevenZipContentSource.ClearPasswords();
            pending = Open(); WaitUntil(() => window.OwnedWindows.Any());
            dialog = window.OwnedWindows.Single();
            dialog.Close(); Pump(pending);
            Check(!window.OwnedWindows.Any() && !Cached(),
                "Cancelling the password window completes the request without storing credentials");
            pending = Open(); WaitUntil(() => window.OwnedWindows.Any());
            window.Close(); Pump(pending);
            Check(!Cached(), "Closing LazyCat cancels the password request and clears credentials");
        }
        finally { window.Close(); ZipPasswords.Clear(); RarSevenZipContentSource.ClearPasswords(); }
    }
}
