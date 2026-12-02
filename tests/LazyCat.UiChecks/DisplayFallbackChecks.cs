using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class DisplayFailureSource : IContentSource
    {
        public Exception? Failure;
        public int Reads;
        private readonly LocalContentSource local = new();
        public bool CanHandle(ContentLocation location) => location.IsLocal;
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false)
            => local.ListAsync(location, token, directoriesOnly);
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token)
        { Reads++; token.ThrowIfCancellationRequested(); return Failure is null ? local.OpenReadAsync(location, token) : Task.FromException<Stream>(Failure); }
        public ContentLocation? GetParent(ContentLocation location) => local.GetParent(location);
    }
    private sealed class DisplayIssueProperties : IFilePropertyReader
    {
        public Task<FilePropertySnapshot> ReadAsync(ContentItem item, CancellationToken token)
            => Task.FromResult(new FilePropertySnapshot(item, new Dictionary<PropertyField, string> { [PropertyField.Name] = item.Name }));
    }
    private static void CheckDisplayFallback(string fixture)
    {
        CheckRetiredFormats(fixture);
        ContentDisplayIssues.Clear();
        byte[] imageBytes;
        using (var pixels = new SkiaSharp.SKBitmap(20, 30))
        using (var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100)) imageBytes = encoded.ToArray();
        var path = Path.Combine(fixture, "image.png"); File.WriteAllBytes(path, imageBytes);
        var location = ContentLocation.Local(path);
        Check(ContentDisplayIssues.AccessReason(new IOException("Unknown failure")) == "文件读取失败。", "Unknown I/O does not claim permissions, occupation, or missing media");
        if (OperatingSystem.IsWindows())
        {
            Check(ContentDisplayIssues.AccessReason(new IOException("Localized sharing error", unchecked((int)0x80070020))) == "文件被占用。", "Windows sharing violations identify file occupation without matching localized text");
            Check(ContentDisplayIssues.AccessReason(new IOException("Localized disconnected drive", unchecked((int)0x8007048f))) == "文件找不到。", "Disconnected drives identify missing files");
        }
        Check(ContentDisplayIssues.PasswordReason(location, new InvalidDataException("Encrypted checksum mismatch")) == "文件读取失败。", "Unverified encrypted checksum failure does not claim archive damage");
        Check(ContentDisplayIssues.Reason(location, new ArchiveEncryptedException()) == "文件已加密。", "Missing credentials are identified as encrypted without guessing damage");
        Check(ContentDisplayIssues.PasswordReason(location, new ICSharpCode.SharpZipLib.Zip.ZipException("Invalid password")) == "密码错误，请重试。", "Explicit password rejection permits retry");
        Check(PropertyFields.Rows(new(new(location, "image.png", false, null), new Dictionary<PropertyField, string> { [PropertyField.Name] = "image.png", [PropertyField.Resolution] = "" }))
            .All(row => row.Field != PropertyField.Resolution && row.Field != PropertyField.Duration), "Absent and empty metadata do not create property rows");
        var source = new DisplayFailureSource();
        var decoder = new ImagePageDecoder(new ContentSources(source));
        foreach (var (error, expected) in new (Exception, string)[]
        {
            (new NotSupportedException("Unsupported local codec"), "暂不支持此格式"),
            (new UnauthorizedAccessException("fixture"), "权限"),
            (new IOException("fixture"), "文件读取失败"),
            (new InvalidDataException("fixture"), "图片无法解析"),
            (new OutOfMemoryException("Simulated; no large allocation"), "内存"),
            (new FileNotFoundException("fixture"), "文件找不到")
        })
        {
            source.Failure = error;
            var pending = decoder.DecodeAsync(location, default); Pump(pending);
            using var bitmap = pending.Result;
            Check(FilePlaceholderPages.IsPlaceholder(bitmap) && FilePlaceholderPages.FileName(bitmap) == "image.png",
                error.GetType().Name + ": failed local image renders a fixed-size native file type icon");
            Check(ContentDisplayIssues.Get(location, ContentDisplayScope.Reading)?.Contains(expected) == true,
                error.GetType().Name + ": failure retains its actual cause");
        }
        source.Failure = null;
        var retry = decoder.DecodeAsync(location, default); Pump(retry);
        using (var bitmap = retry.Result) Check(!FilePlaceholderPages.IsPlaceholder(bitmap)
            && ContentDisplayIssues.Get(location, ContentDisplayScope.Reading) is null, "Successful retry clears the old reading issue");
        ContentDisplayIssues.Set(location, ContentDisplayScope.Preview, "Preview-only fixture", ContentDisplayIssues.Capture(location));
        Check(ContentDisplayIssues.Get(location, ContentDisplayScope.Reading) is null, "Thumbnail failures never masquerade as a reading failure");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-10));
        Check(ContentDisplayIssues.Get(location, ContentDisplayScope.Preview) is null, "Replacing the file metadata invalidates an old display notice");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel(); var pending = decoder.DecodeAsync(location, cancelled.Token);
            try { Pump(pending); } catch (OperationCanceledException) { }
            Check(pending.IsCanceled && ContentDisplayIssues.Get(location, ContentDisplayScope.Reading) is null,
                "Cancelled requests never create a failure icon or failure notice");
        }
        using (var cache = new ReadingPageCache(decoder))
        {
            source.Failure = new UnauthorizedAccessException("fixture");
            var failed = cache.ReadAsync(location, new(800, 600), default); Pump(failed);
            using (var lease = failed.Result) Check(FilePlaceholderPages.IsPlaceholder(lease.Bitmap), "Cache exposes failure icon at the current page position");
            source.Failure = null;
            var recovered = cache.ReadAsync(location, new(800, 600), default); Pump(recovered);
            using (var lease = recovered.Result) Check(!FilePlaceholderPages.IsPlaceholder(lease.Bitmap), "Transient failures retry without a file timestamp change");
        }
        var archive = Path.Combine(fixture, "mixed.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var output = zip.CreateEntry("01.png").Open()) output.Write(imageBytes);
            using (var writer = new StreamWriter(zip.CreateEntry("02.png").Open())) writer.Write("Invalid image with valid ZIP CRC");
            zip.CreateEntry("03 nested.rar");
            var huge = imageBytes.ToArray();
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(huge.AsSpan(16, 4), 10001);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(huge.AsSpan(20, 4), 10001);
            var crc = new ICSharpCode.SharpZipLib.Checksum.Crc32(); crc.Update(new ArraySegment<byte>(huge, 12, 17));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(29, 4), (uint)crc.Value);
            using (var output = zip.CreateEntry("04.png").Open()) output.Write(huge);
        }
        var archiveDecoder = new ImagePageDecoder(new ContentSources(new ZipContentSource()));
        foreach (var (member, expected) in new[] { ("02.png", "图片无法解析"), ("03 nested.rar", "请解压后预览"), ("04.png", "一亿像素") })
        {
            var memberLocation = new ContentLocation(archive, member);
            var pending = archiveDecoder.DecodeAsync(memberLocation, default); Pump(pending);
            using var bitmap = pending.Result;
            Check(FilePlaceholderPages.IsPlaceholder(bitmap) && ContentDisplayIssues.Get(memberLocation, ContentDisplayScope.Reading)?.Contains(expected) == true,
                member + ": archive failure or unsupported member renders its icon with a specific reason");
            Check(ArchiveHealth.DamagedMember(archive) is null, member + ": limits and unsupported image encodings do not mark the archive damaged");
        }
        var broken = Path.Combine(fixture, "broken.png"); File.WriteAllText(broken, "Invalid local image");
        var item = new ContentItem(ContentLocation.Local(broken), "broken.png", false, 19);
        var thumb = new ThumbnailService(new ContentSources(new LocalContentSource())).ReadAsync(item, default); Pump(thumb);
        Check(thumb.Result is null && ContentDisplayIssues.Get(item.Location, ContentDisplayScope.Preview)?.Contains("图片无法解析") == true,
            "Broken local thumbnail returns native-icon fallback with a preview-specific cause");
        var panel = new FilePropertiesPanel(new DisplayIssueProperties());
        Pump(panel.SelectAsync(item));
        Check(panel.FindControl<TextBlock>("PropertyHint")!.Text == ContentDisplayIssues.Get(item.Location, ContentDisplayScope.Preview), "Properties show the specific preview failure without a repeated prefix");
        var other = new ContentItem(location, "image.png", false, imageBytes.Length);
        Pump(panel.SelectAsync(other));
        ContentDisplayIssues.Set(item.Location, ContentDisplayScope.Preview, "Late old item", ContentDisplayIssues.Capture(item.Location));
        Pump(Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }).GetTask());
        Check(panel.FindControl<TextBlock>("PropertyHint")!.Text?.Contains("Late old item") != true, "Late failure notifications cannot overwrite another selection");
        ContentDisplayIssues.Set(location, ContentDisplayScope.Preview, "Live preview failure", ContentDisplayIssues.Capture(location));
        WaitUntil(() => panel.FindControl<TextBlock>("PropertyHint")!.Text?.Contains("Live preview") == true);
        Check(true, "Properties update when thumbnail failure arrives after metadata"); panel.Dispose();

        var unsupported = Path.Combine(fixture, "example.psd"); File.WriteAllText(unsupported, "Unsupported file fixture");
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")), new SortSettingsStore(Path.Combine(fixture, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumbs.json")), themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "playback.json")), windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        object? Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(window, args);
        Bitmap? Current() => (Bitmap?)typeof(MainWindow).GetField("bitmap", flags)!.GetValue(window);
        try
        {
            Pump((Task)Call("OpenFilePath", unsupported)!);
            WaitUntil(() => FilePlaceholderPages.FileName(Current()) == "example.psd");
            Check(!window.OwnedWindows.Any() && window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,
                "Explicit unsupported local-file opening displays its icon page without a modal dialog");
            WaitUntil(() => window.FindControl<FilePropertiesPanel>("PropertiesPanel")!.FindControl<TextBlock>("PropertyHint")!.Text?.Contains("暂不支持此格式") == true);
            Check(true, "Unsupported local-file reason appears in properties");
            Call("ShowFolderView");
            var grid = window.FindControl<FileGrid>("FileList")!;
            var entries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", flags)!.GetValue(window)!;
            grid.Select(entries.Single(entry => entry.Location.Matches(location)));
            Pump((Task)Call("OpenSelectedEntry")!);
            WaitUntil(() => Current() is not null && !FilePlaceholderPages.IsPlaceholder(Current()));
            Check(((ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!).Pages.All(page => FileFormats.CanReadInternally(page.Name)),
                "Returning from an unsupported local page restores ordinary image-only folder reading");
            Pump((Task)Call("OpenFilePath", archive)!);
            var reading = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
            reading.Select(new(archive, "04.png")); Call("ShowPage");
            WaitUntil(() => FilePlaceholderPages.FileName(Current()) == "04.png");
            Layout(window, 1100, 800);
            Check(window.FindControl<Image>("PageImage")!.Width == FilePlaceholderPages.Width,
                "Resource-limited image uses the fixed icon layout");
            WaitUntil(() => window.FindControl<FilePropertiesPanel>("PropertiesPanel")!.FindControl<TextBlock>("PropertyHint")!.Text?.Contains("一亿像素") == true);
            using var preview = new RenderTargetBitmap(new PixelSize(1100, 800)); preview.Render((Control)window.Content!);
            preview.Save(Path.Combine(fixture, "unreadable-icon-properties.png"));
            var damagedEpub = Path.Combine(fixture, "damaged.epub");
            File.WriteAllText(damagedEpub, "not an EPUB");
            Pump((Task)Call("OpenFilePath", damagedEpub)!);
            WaitUntil(() => FilePlaceholderPages.FileName(Current()) == "damaged.epub");
            Check(!window.FindControl<EpubReaderView>("EpubView")!.IsVisible && window.OwnedWindows.Count() == 0,
                "A document opening failure uses the same type icon without a modal");
        }
        finally { window.Close(); }
        using (var pixels = new SkiaSharp.SKBitmap(2, 3))
        using (var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(Path.Combine(fixture, "dimensions.bmp"), encoded.ToArray());
        CheckDamagedArchive(fixture);
        CheckReadingModes(fixture);
    }

    private static void CheckRealDisplayFallback(string fixture, string sevenZip, string zip)
    {
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")), new SortSettingsStore(Path.Combine(fixture, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumbs.json")), themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "playback.json")), windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var open = typeof(MainWindow).GetMethod("OpenFilePath", flags)!;
        var show = typeof(MainWindow).GetMethod("ShowPage", flags)!;
        var reading = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
        Bitmap? Current() => (Bitmap?)typeof(MainWindow).GetField("bitmap", flags)!.GetValue(window);
        try
        {
            foreach (var (path, index, expected) in new[] { (sevenZip, 1, "请解压后预览"), (zip, 0, "请解压后预览") })
            {
                var info = new FileInfo(path); var size = info.Length; var modified = info.LastWriteTimeUtc;
                Pump((Task)open.Invoke(window, [path])!);
                if (index != 0) { reading.MoveTo(index); show.Invoke(window, null); }
                var target = reading.Current!.Location;
                WaitUntil(() => FilePlaceholderPages.FileName(Current()) == Path.GetFileName(target.MemberPath));
                var properties = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
                WaitUntil(() => properties.FindControl<TextBlock>("PropertyHint")!.Text?.Contains(expected) == true);
                Check(FilePlaceholderPages.IsPlaceholder(Current()) && !window.OwnedWindows.Any(), Path.GetExtension(path) + ": real limited page renders its native icon without a modal dialog");
                Check(properties.FindControl<TextBlock>("PropertyHint")!.Text!.Contains(expected), Path.GetExtension(path) + ": properties explain the actual existing resource limit");
                Check(ArchiveHealth.DamagedMember(path) is null, Path.GetExtension(path) + ": resource limits do not produce a damaged-archive badge");
                info.Refresh(); Check(info.Length == size && info.LastWriteTimeUtc == modified, Path.GetExtension(path) + ": real sample length and modification time unchanged");
            }
        }
        finally { window.Close(); }
    }
}
