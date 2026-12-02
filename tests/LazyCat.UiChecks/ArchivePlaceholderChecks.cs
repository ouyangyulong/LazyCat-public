using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class UnreadPlaceholderSource : IContentSource
    {
        public int Reads;
        public bool CanHandle(ContentLocation location) => !location.IsLocal;
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false)
            => Task.FromResult<IReadOnlyList<ContentItem>>([]);
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token)
        { Reads++; throw new Exception("Unsupported member content was opened"); }
        public ContentLocation? GetParent(ContentLocation location) => null;
    }

    private static void CheckArchivePlaceholders(string fixture)
    {
        var archive = Path.Combine(fixture, "mixed.zip");
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create))
        {
            using var pixels = new SkiaSharp.SKBitmap(20, 30);
            using var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            foreach (var member in new[] { "01.png", "02 文档.pdf", "03 内层.rar", "04 演示.ppt", "sub/05.txt", "sub/06.png" })
            {
                using var output = zip.CreateEntry(member).Open();
                if (member.EndsWith(".png")) data.SaveTo(output);
                else { using var writer = new StreamWriter(output); writer.Write("Not an image or a valid nested archive"); }
            }
            zip.CreateEntry("empty/");
        }
        var hash = SHA256.HashData(File.ReadAllBytes(archive));
        var source = new ZipContentSource();
        var items = source.ReadingItemsAsync(ZipContentSource.Root(archive), default); Pump(items);
        Check(items.Result.Count == 6 && items.Result.Any(item => item.Name.EndsWith(".rar"))
            && items.Result.All(item => !item.IsDirectory), "Archive reading includes unsupported files and descendants, excluding directories");
        var local = new ReadingSession();
        local.Open(ContentLocation.Local(fixture), [new(ContentLocation.Local(Path.Combine(fixture, "local.pdf")), "local.pdf", false, null)]);
        Check(local.Pages.Count == 0, "Ordinary local-folder reading still filters unsupported files");
        var unread = new UnreadPlaceholderSource();
        var decoder = new ImagePageDecoder(new ContentSources(unread));
        var pending = decoder.DecodeAsync(new ContentLocation(archive, "03 内层.rar"), default); Pump(pending);
        using (var rendered = pending.Result)
        {
            Check(unread.Reads == 0 && FilePlaceholderPages.IsPlaceholder(rendered), "Nested archives render an icon without opening, decrypting or recursively reading their content");
            Check(FilePlaceholderPages.FileName(rendered) == "03 内层.rar", "Placeholder identifies the exact filename");
            Check(rendered.Size.Width == rendered.PixelSize.Width && rendered.Size.Height == rendered.PixelSize.Height,
                "Placeholder image uses the full source rectangle without DPI cropping");
            rendered.Save(Path.Combine(fixture, "nested-placeholder.png"));
        }
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            try { Pump(decoder.DecodeAsync(new ContentLocation(archive, "04 演示.ppt"), cancellation.Token)); throw new Exception("Cancelled placeholder completed"); }
            catch (OperationCanceledException) { Check(unread.Reads == 0, "Cancelled placeholders release resources without member reads"); }
        }
        var recording = new RecordingExtractionTool();
        var parent = Directory.CreateDirectory(Path.Combine(fixture, "extract-destination")).FullName;
        var window = new ExtractionPickerWindow(fixture, "placeholder", () => recording)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000), ExtractionFolder = parent };
        window.Show();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Get(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        var session = (ReadingSession)Get("reading")!;
        Bitmap? Current() => (Bitmap?)Get("bitmap");
        void WaitPage(int index) => WaitUntil(() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
            && Get("displayedPageNumbers") is ValueTuple<int, int, int, int> shown && shown.Item1 == index
            && window.FindControl<TextBox>("PageJumpInput")!.Text == (index + 1).ToString() && Current() is not null);
        try
        {
            Pump((Task)Call("OpenFilePath", archive)!); WaitPage(0);
            Layout(window, 1100, 800);
            Check(session.Pages.Count == 6 && !FilePlaceholderPages.IsPlaceholder(Current()), "Mixed archive starts on its image and counts all file pages");
            Call("Move", 1); WaitPage(1);
            Check(FilePlaceholderPages.FileName(Current()) == "02 文档.pdf" && ArchiveHealth.DamagedMember(archive) is null,
                "Animated next-page navigation displays unsupported documents without damage or decoding errors");
            var image = window.FindControl<Image>("PageImage")!;
            foreach (var mode in Enum.GetValues<ReadingZoomMode>())
            {
                typeof(MainWindow).GetField("customZoomFactor", flags)!.SetValue(window, 8d);
                Call("SelectZoomMode", mode); WaitPage(1); Layout(window, 1100, 800);
                Check(image.Width == FilePlaceholderPages.Width && image.Height == FilePlaceholderPages.Height,
                    mode + ": placeholder stays at its fixed size without enlargement or stretch");
            }
            Check(!(bool)typeof(MainWindow).GetProperty("CanRotatePage", flags)!.GetValue(window)!, "Image rotation is disabled on unsupported file placeholders");
            session.Select(new ContentLocation(archive, "03 内层.rar")); Call("ShowPage"); WaitPage(2);
            var target = (FileEntry)Call("ReadingOperationTarget", new object?[] { null })!;
            var selected = (ContentItem[])Call("ArchiveMemberSelection", target)!;
            Check(selected.Single().Location.MemberPath == "03 内层.rar", "Reading extraction selects the nested archive represented by the placeholder");
            Pump((Task)Call("ExtractSelectionAsync", target, true)!);
            Check(File.Exists(Path.Combine(parent, "mixed", "03 内层.rar")) && session.Index == 2,
                "Nested archive extraction from reading preserves the current page");
            session.DoublePage = true; session.MoveTo(0); Call("ShowPage"); WaitPage(0);
            Layout(window, 1100, 800);
            Check(!FilePlaceholderPages.IsPlaceholder(Current()) && !window.FindControl<Image>("SecondPageImage")!.IsVisible
                && window.FindControl<Border>("VacantPage")!.IsVisible, "A portrait before a file placeholder receives its own white partner");
            Call("Move", 1); WaitPage(1); Layout(window, 1100, 800);
            var placeholder = window.FindControl<Image>("PageImage")!;
            Check(FilePlaceholderPages.IsPlaceholder(Current()) && session.Group == new ReadingGroup(1, 1)
                && !window.FindControl<Border>("VacantPage")!.IsVisible && placeholder.Width == FilePlaceholderPages.Width,
                "A non-image placeholder remains an independent fixed-size group in double-page mode");
            var reader = window.FindControl<Grid>("ReaderArea")!;
            var origin = placeholder.TranslatePoint(default, reader)!.Value;
            target = (FileEntry)Call("ReadingOperationTarget", new Point(origin.X + placeholder.Bounds.Width / 2, origin.Y + placeholder.Bounds.Height / 2))!;
            Check(((ContentItem[])Call("ArchiveMemberSelection", target)!).Single().Location.MemberPath == "02 文档.pdf",
                "Long-press targeting identifies the independent placeholder page");
            session.RightToLeft = true; Call("ShowPage"); WaitPage(1);
            Layout(window, 1100, 800);
            Check(session.Group == new ReadingGroup(1, 1) && !window.FindControl<Image>("SecondPageImage")!.IsVisible,
                "Right-to-left reading preserves the independent placeholder group");
            var finalOrigin = placeholder.TranslatePoint(default, reader)!.Value;
            Check(finalOrigin.X >= -1 && finalOrigin.X + placeholder.Bounds.Width <= reader.Bounds.Width + 1,
                "The fixed-size placeholder remains within the reader after the layout direction changes");
            using (var preview = new RenderTargetBitmap(new PixelSize(1100, 800)))
            { preview.Render((Control)window.Content!); preview.Save(Path.Combine(fixture, "mixed-reading.png")); }
            var only = Path.Combine(fixture, "only-files.zip");
            using (var zip = new ZipArchive(File.Create(only), ZipArchiveMode.Create)) zip.CreateEntry("inner.7z");
            session.DoublePage = false; Pump((Task)Call("OpenFilePath", only)!); WaitPage(0);
            Check(FilePlaceholderPages.FileName(Current()) == "inner.7z" && window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,
                "An archive containing only unsupported files still opens a readable placeholder page");
            Check(ArchiveHealth.DamagedMember(archive) is null && SHA256.HashData(File.ReadAllBytes(archive)).SequenceEqual(hash),
                "Placeholder browsing neither marks unsupported members as damaged nor modifies the source archive");
        }
        finally { window.Close(); }
    }
}
