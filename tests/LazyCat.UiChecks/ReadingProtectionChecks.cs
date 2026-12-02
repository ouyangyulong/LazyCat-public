using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckReadingProtection(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "local")).FullName;
        byte[] image;
        using (var pixels = new SkiaSharp.SKBitmap(20, 30))
        using (var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100)) image = encoded.ToArray();
        var first = Path.Combine(area, "01.png"); File.WriteAllBytes(first, image);
        var second = Path.Combine(area, "02.png"); File.WriteAllBytes(second, image);
        var document = Path.Combine(area, "notes.txt"); File.WriteAllText(document, "Unrelated file");
        var archive = Path.Combine(fixture, "book.cbz");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        using (var entry = zip.CreateEntry("01.png").Open()) entry.Write(image);
        var other = Path.Combine(fixture, "other.zip"); File.Copy(archive, other);
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")), new SortSettingsStore(Path.Combine(fixture, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumbs.json")), themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "playback.json")), windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        object? Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(window, args);
        T Field<T>(string field) => (T)typeof(MainWindow).GetField(field, flags)!.GetValue(window)!;
        var viewer = window.FindControl<ScrollViewer>("ImageViewer")!;
        var session = Field<ReadingSession>("reading");
        void Open(string path)
        {
            Pump((Task)Call("OpenFilePath", path)!);
            WaitUntil(() => viewer.IsVisible && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
                && window.FindControl<Avalonia.Controls.Image>("PageImage")!.Source is not null);
        }
        bool Writable(string path)
        {
            try { using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete); return true; }
            catch (IOException) { return false; }
        }
        window.Show();
        try
        {
            using (var reader = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Open(archive);
                Check(!window.OwnedWindows.Any() && viewer.IsVisible, "Another read-only application can coexist with archive reading protection");
                if (OperatingSystem.IsWindows())
                {
                    Check(!Writable(archive), "Archive reading holds protection after decoding finishes");
                    try { File.Move(archive, archive + ".moved"); throw new Exception("Reading archive was moved"); }
                    catch (IOException) { Check(true, "Protected archive cannot be moved externally"); }
                    try { File.Delete(archive); throw new Exception("Reading archive was deleted"); }
                    catch (IOException) { Check(true, "Protected archive cannot be deleted externally"); }
                }
                Pump((Task)Call("ReturnFromReading")!);
            }
            Check(Writable(archive) && !viewer.IsVisible, "Returning to archive browsing releases the persistent handle");
            using (var writer = new FileStream(archive, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                Open(archive);
                Check(viewer.IsVisible && !window.OwnedWindows.Any() && window.FindControl<TextBlock>("StatusText")!.Text == "阅读中",
                    "Failed protection acquisition silently continues normal reading beside an existing writer");
                Pump((Task)Call("ReturnFromReading")!);
            }
            Open(archive); Open(other);
            Check(Writable(archive), "Switching archives releases the previous container");
            if (OperatingSystem.IsWindows()) Check(!Writable(other), "Switching archives protects the new container");
            Open(first);
            Check(Writable(other), "Switching from an archive to local reading releases archive protection");
            // Drain ordinary metadata and decode requests so this checks persistent protection, not transient I/O.
            Pump(window.FindControl<FilePropertiesPanel>("PropertiesPanel")!.PauseReadAsync());
            WaitUntil(() => Writable(first) && Writable(second) && Writable(document));
            Check(true, "Local images and unrelated documents have no persistent reading lock");
            var renamed = Path.Combine(area, "renamed.png"); File.Move(first, renamed);
            File.Delete(second);
            var added = Path.Combine(area, "new.png"); File.WriteAllBytes(added, image);
            var displayed = window.FindControl<Avalonia.Controls.Image>("PageImage")!.Source;
            Pump((Task)Call("RefreshCurrentDirectory")!);
            Check(viewer.IsVisible && session.Pages.Count == 2 && session.Pages[0].Location.FilePath == first
                && ReferenceEquals(displayed, window.FindControl<Avalonia.Controls.Image>("PageImage")!.Source),
                "External rename, removal and addition do not rebuild local reading or replace its displayed image");
            session.MoveTo(1); Call("ShowPage");
            WaitUntil(() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
                && window.FindControl<Avalonia.Controls.Image>("PageImage")!.Source is Avalonia.Media.Imaging.Bitmap bitmap
                && FilePlaceholderPages.IsPlaceholder(bitmap));
            Check(session.Pages.Count == 2 && !window.OwnedWindows.Any()
                && window.FindControl<TextBlock>("StatusText")!.Text == "阅读中",
                "Reading an externally removed page shows its file icon without a change prompt or page-sequence refresh");
            var beforeReturn = Field<List<FileEntry>>("currentEntries");
            Pump((Task)Call("ReturnFromReading")!);
            var entries = Field<List<FileEntry>>("currentEntries");
            Check(ReferenceEquals(beforeReturn, entries) && entries.Any(entry => entry.Name == "01.png")
                && entries.All(entry => entry.Name != "new.png"), "Leaving reading preserves the original directory list despite external changes");
            Pump((Task)Call("RefreshCurrentDirectory")!);
            entries = Field<List<FileEntry>>("currentEntries");
            Check(!viewer.IsVisible && entries.Any(entry => entry.Name == "renamed.png") && entries.Any(entry => entry.Name == "new.png")
                && entries.All(entry => entry.Name is not ("01.png" or "02.png")), "Explicit preview refresh applies external changes together");
            Open(archive);
            typeof(MainWindow).GetField("fileOperations", flags)!.SetValue(window, new FileOperations(new FailingTrash(new IOException("Synthetic failure"))));
            var target = new FileEntry(new(ContentLocation.Local(archive), Path.GetFileName(archive), false, new FileInfo(archive).Length));
            var failed = (Task)Call("DeleteTargetAsync", target)!;
            WaitUntil(() => window.OwnedWindows.Any());
            window.OwnedWindows.Single().Close(); Pump(failed);
            if (OperatingSystem.IsWindows()) Check(!Writable(archive), "Failed application deletion restores reading protection");
            typeof(MainWindow).GetField("fileOperations", flags)!.SetValue(window, new FileOperations(new TestTrash(Path.Combine(fixture, "trash"))));
            Pump((Task)Call("DeleteTargetAsync", target)!);
            Check(!File.Exists(archive) && !viewer.IsVisible, "Application deletion releases its own protection and returns to browsing");
            Open(other);
        }
        finally { window.Close(); }
        Check(Writable(other), "Closing the window releases archive protection");
    }
}
