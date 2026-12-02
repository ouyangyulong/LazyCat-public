using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;
using SkiaSharp;

internal static partial class Program
{
    private static void CheckZipMemberDeletion(string area)
    {
        const string archiveName = "漫画.zip";
        var path = Path.Combine(area, archiveName);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var (name, size) in new[] { ("01.png", new PixelSize(25, 60)), ("02.png", new PixelSize(61, 25)),
                ("03.png", new PixelSize(25, 60)), ("04.png", new PixelSize(25, 60)) })
            {
                using var image = new SKBitmap(size.Width, size.Height);
                image.Erase(SKColors.Teal);
                using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
                using var output = zip.CreateEntry(name).Open();
                encoded.SaveTo(output);
            }
            using var hidden = new StreamWriter(zip.CreateEntry("__MACOSX/保留.txt").Open());
            hidden.Write("preserve hidden members");
        }

        if (OperatingSystem.IsMacOS()) ZipFixtureAttribute("-w", "com.lazycat.archive-delete-check", "preserved", path);

        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            new SortSettingsStore(Path.Combine(area, "sort.json")), accessErrors: new RecordingAccessErrors(),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")),
            pageTurnStyles: new PageTurnStyleStore(null),
            extractionToolProvider: OperatingSystem.IsWindows() ? null : () => new RecordingExtractionTool())
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var type = typeof(MainWindow);
            var grid = window.FindControl<FileGrid>("FileList")!;
            var viewer = window.FindControl<ScrollViewer>("ImageViewer")!;
            var reader = window.FindControl<Grid>("ReaderArea")!;
            var notice = window.FindControl<Border>("ArchiveDeletionNotice")!;
            var session = (ReadingSession)type.GetField("reading", flags)!.GetValue(window)!;
            var openFolder = type.GetMethod("OpenDirectory", flags, null, [typeof(string), typeof(string)], null)!;
            var context = type.GetMethod("ShowFileContextMenu", flags)!;
            var currentTarget = type.GetMethod("CurrentOperationTarget", flags)!;

            FileEntry Entry(string name) => ((IEnumerable<FileEntry>)type.GetField("currentEntries", flags)!.GetValue(window)!)
                .Single(entry => entry.Name == name);
            void ClickDelete(Control host, FileEntry target, bool confirm, bool expectFailure = false, bool close = false, bool folder = false, bool multiple = false)
            {
                context.Invoke(window, [host, target]);
                var options = host.ContextMenu!.Items.ToArray();
                var extraction = options.OfType<MenuItem>().Single(item => item.Header as string == "提取");
                var delete = extraction.Items.OfType<MenuItem>().Single(item => item.Header as string == "永久删除");
                Check(delete.IsEnabled && !options.OfType<MenuItem>().Any(item => item.Header as string == "永久删除"),
                    "Permanent deletion is nested under extraction");
                var speed = Array.FindIndex(options, item => item is MenuItem { Header: "播放速度" });
                if (speed >= 0) Check(options[speed + 1] is Separator && ReferenceEquals(options[speed + 2], extraction),
                    "Reading extraction follows the playback speed and separator");
                delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (multiple || folder)
                {
                    WaitUntil(() => window.OwnedWindows.Any(owned => owned.Title == "永久删除"));
                    var dialog = window.OwnedWindows.Single(owned => owned.Title == "永久删除");
                    Check(dialog.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == (folder ? "删除包内文件夹将同时删除其中的所有内容，且无法恢复。" : "压缩包内删除文件无法恢复")),
                        "Multi-delete shows the requested warning");
                    if (close) dialog.Close();
                    else dialog.GetVisualDescendants().OfType<Button>().Single(button => (string?)button.Content == (confirm ? "确认" : "取消"))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else Check(!window.OwnedWindows.Any(), "Single deletion starts without a warning window");
                if (confirm && !close)
                {
                    var progressBar = window.FindControl<ProgressBar>("ArchiveDeletionProgressBar")!;
                    var labels = notice.GetVisualDescendants().OfType<TextBlock>()
                        .Where(label => label.IsEffectivelyVisible).Select(label => label.Text).ToArray();
                    Check(notice.IsVisible && !notice.IsHitTestVisible && reader.Children.Contains(notice)
                        && progressBar.GetVisualAncestors().Contains(notice)
                        && labels.SequenceEqual(new[] { $"{progressBar.Value:0}%" })
                        && progressBar.Value is >= 0 and <= 100,
                        $"The reading area shows a non-interactive progress bar with only its percentage (visible={notice.IsVisible}, label={string.Join(" / ", labels)}, value={progressBar.Value})");
                }
                if (expectFailure)
                {
                    WaitUntil(() => window.OwnedWindows.Any(owned => owned.Title == "无法删除包内文件"));
                    window.OwnedWindows.Single(owned => owned.Title == "无法删除包内文件").Close();
                }
                try
                {
                    WaitUntil(() => !window.OwnedWindows.Any() && !(bool)type.GetField("fileOperationBusy", flags)!.GetValue(window)!
                        && !notice.IsVisible || !expectFailure && window.OwnedWindows.Any(owned => owned.Title == "无法删除包内文件"), 15000);
                }
                catch (TimeoutException error)
                {
                    throw new TimeoutException($"Archive deletion stalled: {window.FindControl<TextBlock>("StatusText")!.Text}, "
                        + $"{window.FindControl<TextBlock>("ArchiveDeletionNoticeText")!.Text}", error);
                }
                if (!expectFailure && type.GetField("fileOperationError", flags)!.GetValue(window) is string unexpected)
                    throw new InvalidOperationException(unexpected);
                Check(!notice.IsVisible, "The deletion progress bar is dismissed after the operation");
            }

            Pump((Task)openFolder.Invoke(window, [area, null])!);
            Layout(window);
            var before = Entry(archiveName);
            grid.RefreshVisibleEntries();
            WaitUntil(() => before.Thumbnail is not null);
            Check(before.Thumbnail!.PixelSize.Height > before.Thumbnail.PixelSize.Width, "The original cover is the first portrait page");
            Pump((Task)type.GetMethod("OpenFilePath", flags)!.Invoke(window, [path])!);
            WaitUntil(() => window.FindControl<Image>("PageImage")!.Source is not null);
            ClickDelete(reader, (FileEntry)currentTarget.Invoke(window, null)!, confirm: true);
            Check(viewer.IsVisible && session.Current?.Name == "02.png" && session.Pages.Count == 3,
                "The next page remains in reading mode after deleting the cover");
            using (var edited = ZipFile.OpenRead(path))
                Check(edited.GetEntry("01.png") is null && edited.GetEntry("__MACOSX/保留.txt") is not null,
                    "Only the selected member is removed, including when hidden members are present");

            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            WaitUntil(() => grid.IsVisible);
            var location = (ContentLocation)type.GetField("currentDirectory", flags)!.GetValue(window)!;
            Check(!location.IsLocal && location.FilePath == path, "Escape opens the preview inside the same archive");
            grid.SelectAll();
            // Keep the new cover while deleting the other selected pages.
            grid.ToggleSelection(Entry("02.png"));
            var unchanged = File.ReadAllBytes(path);
            ClickDelete(grid, Entry("03.png"), confirm: false, multiple: true);
            Check(File.ReadAllBytes(path).SequenceEqual(unchanged) && grid.SelectedEntries.Count == 2,
                "Cancelling multi-delete preserves the archive and selection");
            ClickDelete(grid, Entry("03.png"), confirm: false, close: true, multiple: true);
            Check(File.ReadAllBytes(path).SequenceEqual(unchanged) && grid.SelectedEntries.Count == 2,
                "Closing the warning preserves the archive and selection");
            ClickDelete(grid, Entry("03.png"), confirm: true, multiple: true);
            Check(grid.IsVisible && Entry("02.png") is not null && session.Pages.Count == 1,
                "Multi-delete updates the preview while keeping its archive open");

            Pump((Task)type.GetMethod("NavigateToParent", flags)!.Invoke(window, null)!);
            Layout(window);
            grid.RefreshVisibleEntries();
            var after = Entry(archiveName);
            WaitUntil(() => after.Thumbnail is not null);
            Check(after.Thumbnail!.PixelSize.Width > after.Thumbnail.PixelSize.Height,
                "Returning to the parent reloads the cover from the updated archive");

            if (OperatingSystem.IsMacOS())
                Check(ZipFixtureAttribute("-p", "com.lazycat.archive-delete-check", path) == "preserved",
                    "Replacing the archive retains its macOS extended attributes");

            Pump((Task)type.GetMethod("ApplyReadingPreferencesAsync", flags)!.Invoke(window,
                [new ReadingPreferences(Style: PageTurnStyle.ContinuousScroll)])!);
            Pump((Task)type.GetMethod("OpenFilePath", flags)!.Invoke(window, [path])!);
            var strip = window.FindControl<ReadingPageStrip>("PageStrip")!;
            WaitUntil(() => strip.IsVisible && strip.GetVisualDescendants().OfType<Image>().Any(image => image.Source is not null));
            Layout(window);
            var leaf = strip.GetVisualDescendants().OfType<Image>().First(image => image.Source is not null);
            var point = leaf.TranslatePoint(new Point(leaf.Bounds.Width / 2, 10), reader)!.Value;
            var begin = type.GetMethod("BeginReadingPointer", flags)!;
            Check((bool)begin.Invoke(window, [point, MouseButton.Right, true])!,
                "Continuous ZIP reading admits the existing right-button hold gesture");
            type.GetMethod("CancelReadingPan", flags)!.Invoke(window, null);
            var stripTarget = (FileEntry)type.GetMethod("ReadingOperationTarget", flags)!.Invoke(window, [point])!;
            ClickDelete(reader, stripTarget, confirm: true);
            Check(grid.IsVisible && session.Pages.Count == 0 && File.Exists(path),
                "Continuous reading deletes the visible member and returns to archive preview");

            Pump((Task)type.GetMethod("ApplyReadingPreferencesAsync", flags)!.Invoke(window, [new ReadingPreferences()])!);
            var nested = Path.Combine(area, "nested.zip");
            using (var zip = ZipFile.Open(nested, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(zip.CreateEntry("隐式目录/最后.txt").Open());
                writer.Write("last");
            }
            Pump((Task)type.GetMethod("OpenFilePath", flags)!.Invoke(window, [nested])!);
            Pump((Task)type.GetMethod("ReturnFromReading", flags)!.Invoke(window, null)!);
            var only = Entry("最后.txt");
            grid.Select(only);
            var original = File.ReadAllBytes(nested);
            File.SetLastWriteTimeUtc(nested, File.GetLastWriteTimeUtc(nested).AddMinutes(-1));
            ClickDelete(grid, only, confirm: true, expectFailure: true);
            Check(File.ReadAllBytes(nested).SequenceEqual(original), "A changed source is rejected without overwriting it");

            Pump((Task)type.GetMethod("RefreshCurrentDirectory", flags)!.Invoke(window, null)!);
            only = Entry("最后.txt");
            grid.Select(only);
            ClickDelete(grid, only, confirm: true);
            location = (ContentLocation)type.GetField("currentDirectory", flags)!.GetValue(window)!;
            using var empty = ZipFile.OpenRead(nested);
            Check(grid.IsVisible && location.Matches(ZipContentSource.Root(nested)) && empty.Entries.Count == 0,
                "Deleting the last member leaves a valid empty ZIP and returns to its root");

            var folderArchive = Path.Combine(area, "folders.zip");
            using (var zip = ZipFile.Open(folderArchive, ZipArchiveMode.Create))
                foreach (var name in new[] { "目录/", "目录/显式空目录/", "目录/子目录/文件.txt", "目录/.hidden", "目录2/保留.txt" })
                    zip.CreateEntry(name);
            var openArchiveGrid = type.GetMethod("OpenDirectory", flags, null,
                [typeof(ContentLocation), typeof(ContentLocation), typeof(bool), typeof(int?), typeof(bool), typeof(bool)], null)!;
            Pump((Task)openArchiveGrid.Invoke(window, [ZipContentSource.Root(folderArchive), null, false, null, false, true])!);
            var folder = Entry("目录");
            grid.Select(folder);
            var originalFolderZip = File.ReadAllBytes(folderArchive);
            ClickDelete(grid, folder, confirm: false, folder: true);
            Check(File.ReadAllBytes(folderArchive).SequenceEqual(originalFolderZip), "Cancelling one folder deletion leaves the archive unchanged");
            ClickDelete(grid, folder, confirm: true, folder: true);
            using var folderResult = ZipFile.OpenRead(folderArchive);
            Check(folderResult.Entries.Select(item => item.FullName).SequenceEqual(new[] { "目录2/保留.txt" }),
                "Folder deletion removes explicit directories, nested files and hidden descendants while preserving similarly named siblings");
        }
        finally { window.Close(); }
        CheckSelectiveZipRewrite(area);
    }

    private static void CheckSelectiveZipRewrite(string area)
    {
        var legacy = Path.Combine(area, "selective-legacy-zip64.zip");
        const string kept = "保留条目.txt";
        const string comment = "archive comment";
        var dropped = new byte[1024 * 1024];
        new Random(42).NextBytes(dropped);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("zh-CN");
        try
        {
            using (var file = File.Create(legacy))
            using (var zip = new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(new ZipNonSeekingOutput(file),
                ICSharpCode.SharpZipLib.Zip.StringCodec.FromCodePage(936).WithForcedLegacyEncoding())
                { UseZip64 = ICSharpCode.SharpZipLib.Zip.UseZip64.On })
            {
                zip.SetComment(comment);
                zip.PutNextEntry(new ICSharpCode.SharpZipLib.Zip.ZipEntry("discard.bin") { IsUnicodeText = false });
                zip.Write(dropped);
                zip.PutNextEntry(new ICSharpCode.SharpZipLib.Zip.ZipEntry(kept) { IsUnicodeText = false });
                zip.WriteByte(42);
            }
            Check(ZipNames.Read(legacy, default).Names.SequenceEqual(new[] { "discard.bin", kept }), "The fixture exposes the original legacy names");
            Pump(DeleteArchiveFixture(legacy, "discard.bin"), 15000);
            using var edited = new ICSharpCode.SharpZipLib.Zip.ZipFile(legacy,
                ICSharpCode.SharpZipLib.Zip.StringCodec.FromCodePage(936));
            var entry = edited[0];
            using var keptData = edited.GetInputStream(entry);
            Check(edited.Count == 1 && edited.ZipFileComment == comment && entry.Name == kept && keptData.ReadByte() == 42
                && (entry.Flags & (int)ICSharpCode.SharpZipLib.Zip.GeneralBitFlags.Descriptor) != 0
                && new FileInfo(legacy).Length < 1024,
                "The replacement preserves the legacy name, ZIP64 descriptor and comment while omitting the large deleted payload");
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }

        var many = Path.Combine(area, "selective-zip64-directory.zip");
        using (var archive = ZipFile.Open(many, ZipArchiveMode.Create))
            for (var index = 0; index <= ushort.MaxValue; index++) archive.CreateEntry($"{index}.txt");
        var progress = new List<ArchiveMemberDeletion.Progress>();
        Pump(ArchiveMemberDeletion.DeleteAsync(many, ArchiveMemberDeletion.Revision.Capture(many),
            new Dictionary<string, bool> { ["0.txt"] = false }, default, new Progress<ArchiveMemberDeletion.Progress>(progress.Add)), 30000);
        WaitUntil(() => progress.LastOrDefault().Stage == ArchiveMemberDeletion.Stage.Replacing);
        Check(progress.Select(update => update.Stage).Distinct().SequenceEqual(new[]
            {
                ArchiveMemberDeletion.Stage.Preparing, ArchiveMemberDeletion.Stage.Rewriting,
                ArchiveMemberDeletion.Stage.Verifying, ArchiveMemberDeletion.Stage.Replacing
            }) && progress.Any(update => update is { Stage: ArchiveMemberDeletion.Stage.Rewriting, Percent: > 0 and < 100 }),
            "ZIP64 deletion reports measured rewrite progress and ordered verification and replacement stages");
        using (var archive = ZipFile.OpenRead(many))
            Check(archive.Entries.Count == ushort.MaxValue && archive.GetEntry("0.txt") is null && archive.GetEntry("65535.txt") is not null,
                "The ZIP64 directory keeps the full surviving entry count and valid offsets");

        var corrupt = Path.Combine(area, "selective-failure.zip");
        using (var archive = ZipFile.Open(corrupt, ZipArchiveMode.Create))
            foreach (var name in new[] { "kept.txt", "damaged.txt", "discard.txt" })
                using (var output = archive.CreateEntry(name).Open()) output.WriteByte(42);

        long corruptOffset;
        using (var archive = new ICSharpCode.SharpZipLib.Zip.ZipFile(corrupt)) corruptOffset = archive[1].Offset;
        using (var file = File.OpenWrite(corrupt))
        {
            file.Position = corruptOffset;
            file.WriteByte(0);
        }
        var before = File.ReadAllBytes(corrupt);
        try
        {
            Pump(DeleteArchiveFixture(corrupt, "discard.txt"), 15000);
            throw new Exception("An invalid retained entry unexpectedly replaced the original archive.");
        }
        catch (IOException)
        {
            Check(File.ReadAllBytes(corrupt).SequenceEqual(before)
                && !Directory.EnumerateFiles(area, ".book-*.archive.tmp").Any(),
                "A failure after writing a retained member leaves the source intact and removes the partial output");
        }
    }

    private sealed class ZipNonSeekingOutput(Stream output) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => output.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
    }

    private static string ZipFixtureAttribute(params string[] arguments)
    {
        var options = new ProcessStartInfo("/usr/bin/xattr") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) options.ArgumentList.Add(argument);
        using var process = Process.Start(options)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException(error);
        return output.Trim();
    }
}
