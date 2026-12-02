using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class BookmarkAssociationTestWindow(string fixture, EpubBookmarksStore? store = null,
        TextBookmarksStore? text = null, PdfBookmarksStore? pdf = null)
        : MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")), locationProvider: () => [],
            epubBookmarks: store, textBookmarks: text, pdfBookmarks: pdf)
    {
        internal string? Selection { get; set; }

        protected override Task<string?> PickBookmarkBookAsync(Window owner, string oldPath, CancellationToken token) =>
            Task.FromResult(Selection);
    }

    private static void CheckBookmarkAssociation(string fixture, string? sampleStore = null, string? originalPath = null, string? movedPath = null)
    {
        var storage = Path.Combine(fixture, "bookmarks.json");
        if (sampleStore is not null) File.Copy(sampleStore, storage);
        var store = new EpubBookmarksStore(storage);
        var old = originalPath ?? Path.Combine(Directory.CreateDirectory(Path.Combine(fixture, "old")).FullName, "移走的书.epub");
        var moved = movedPath ?? Path.Combine(fixture, "新位置.epub");
        var wrong = Path.Combine(fixture, "相似但不是原书.epub");
        const string passage = "A long and verifiable original paragraph that identifies the saved reading position.";
        WriteBook(wrong, passage.Replace("original", "different"));
        Guid? destinationId = null;
        string? offline = null;
        if (sampleStore is null)
        {
            WriteBook(old, passage);
            using (var book = EpubDocument.OpenAsync(old, default).GetAwaiter().GetResult())
            {
                var chapter = book.Spine[0];
                var stamp = SourceVersion.Capture(old);
                EpubBookmarkAnchor Anchor(int paragraph, string after) => new(
                    new(chapter, 0, 0, DomPath: $"{paragraph - 1}/0", Cfi: book.CreateCfi(chapter, $"/4/{paragraph * 2}/1:0"),
                        After: after, PublicationId: book.Identifier, PackagePath: book.PackagePath),
                    stamp, $"书签 {paragraph}");
                foreach (var (n, after) in new[] { (1, "封面"), (2, passage), (3, "插图") })
                    Pump(store.AddAsync(old, Anchor(n, after)));
                if (OperatingSystem.IsMacOS())
                {
                    offline = Path.Combine("/Volumes", $"LazyCat-Offline-{Guid.NewGuid():N}", "不在线.epub");
                    Pump(store.AddAsync(offline, Anchor(2, passage)));
                }
                var prior = store.AddAsync(moved, Anchor(2, passage));
                Pump(prior);
                destinationId = prior.Result.Bookmark.Id;
            }
            File.Move(old, moved);
            File.SetLastWriteTimeUtc(moved, File.GetLastWriteTimeUtc(moved).AddHours(1));
        }

        var original = store.ReadAsync(old).GetAwaiter().GetResult();
        Check(original.Count == 3 && !File.Exists(old) && File.Exists(moved),
            "The original path is absent, three bookmark records exist, and the new file is readable");
        var destinationStamp = SourceVersion.Capture(moved);
        var before = File.ReadAllBytes(storage);

        var window = new BookmarkAssociationTestWindow(fixture, store)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            window.FindControl<MenuItem>("BookmarkManagerMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(() => window.OwnedWindows.OfType<BookmarkManagerWindow>().Any(dialog =>
                dialog.IsVisible && dialog.FindControl<ListBox>("BooksList")!.Items.Count > 0));
            var manager = window.OwnedWindows.OfType<BookmarkManagerWindow>().Single();
            var list = manager.FindControl<ListBox>("BooksList")!;
            var associate = manager.FindControl<Button>("AssociateBookButton")!;
            var count = manager.FindControl<TextBlock>("BookmarkCount")!;
            var notice = manager.FindControl<TextBlock>("Notice")!;
            object Book(string path) => list.Items.Cast<object>().Single(item =>
                (string)item.GetType().GetProperty("Path")!.GetValue(item)! == path);
            ReadingTargetStatus State(object item) => (ReadingTargetStatus)item.GetType().GetProperty("LocationStatus")!.GetValue(item)!;
            if (offline is not null)
            {
                var unavailable = Book(offline);
                list.SelectedItem = unavailable;
                Check(State(unavailable) == ReadingTargetStatus.Unavailable && !associate.IsVisible,
                    "An unmounted volume shows temporary unavailability instead of enabling reassociation");
            }
            var missing = Book(old);
            list.SelectedItem = missing;
            Check(State(missing) == ReadingTargetStatus.Invalid && associate.IsVisible && count.Text == "共 3 个书签",
                "The missing book retains its rows and shows the reassociation action beside the count");
            Layout(manager, 720, 440);
            var header = (Grid)count.Parent!;
            Check(Math.Abs(associate.TranslatePoint(new Point(associate.Bounds.Width, 0), header)!.Value.X - header.Bounds.Width) < 1,
                "The Reassociate button reaches the right edge of the bookmark header");
            using (var screenshot = new RenderTargetBitmap(new PixelSize(720, 440)))
            {
                screenshot.Render(manager);
                screenshot.Save(Path.Combine(fixture, "bookmark-association-before.png"));
            }

            void Pick(string? path)
            {
                window.Selection = path;
                associate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitUntil(() => associate.IsEnabled, 60000);
            }
            Pick(null);
            Check(File.ReadAllBytes(storage).SequenceEqual(before), "Cancelling the picker leaves the original records intact");
            Pick(wrong);
            Check(notice.IsVisible && associate.IsVisible && File.ReadAllBytes(storage).SequenceEqual(before),
                "A wrong publication or mismatched text is rejected without writing records");

            Pick(moved);
            Check(!associate.IsVisible && State(list.SelectedItem!) == ReadingTargetStatus.None
                && ReferenceEquals(list.SelectedItem, Book(moved)),
                "Successful reassociation selects the valid new path and clears the missing-file action");
            var reassociated = store.ReadAsync(moved).GetAwaiter().GetResult();
            Check(store.ReadAsync(old).GetAwaiter().GetResult().Count == 0
                && reassociated.Count == original.Count + (destinationId.HasValue ? 1 : 0)
                && original.All(bookmark => reassociated.Single(item => item.Id == bookmark.Id)
                    == bookmark with { Anchor = bookmark.Anchor with { Source = destinationStamp } }),
                "All original IDs, names, positions and percentages survive the atomic path change");
            if (destinationId is { } priorId)
                Check(reassociated.Any(bookmark => bookmark.Id == priorId), "Existing destination bookmarks are retained");
            Check(SourceVersion.Capture(moved) == destinationStamp, "The new book file itself remains unchanged");
            manager.Close();
        }
        finally { window.Close(); }
    }

    private static void CheckOtherBookmarkAssociations(string fixture)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var textStore = new TextBookmarksStore(Path.Combine(fixture, "text.json"));
        var pdfStore = new PdfBookmarksStore(Path.Combine(fixture, "pdf.json"));
        var oldText = Path.Combine(fixture, "原文本.txt");
        var newText = Path.Combine(fixture, "新路径文本.txt");
        var badText = Path.Combine(fixture, "不同内容.txt");
        var encoding = Encoding.GetEncoding("gb18030");
        var passage = string.Concat(Enumerable.Repeat("这是原文件里的文本。", 20));
        File.WriteAllText(oldText, passage, encoding);
        File.WriteAllText(badText, new string('另', passage.Length), encoding);
        using (var text = TextDocument.OpenAsync(oldText, "gb18030", default).GetAwaiter().GetResult())
        {
            var anchor = text.CaptureBookmarkAsync(4, default);
            Pump(anchor);
            Pump(textStore.AddAsync(oldText, anchor.Result!));
        }
        var savedText = textStore.ReadAsync(oldText).GetAwaiter().GetResult().Single();
        File.Move(oldText, newText);
        File.SetLastWriteTimeUtc(newText, File.GetLastWriteTimeUtc(newText).AddHours(1));
        var oldPdf = Path.Combine(fixture, "原文件.pdf");
        var newPdf = Path.Combine(fixture, "新路径.pdf");
        var badPdf = Path.Combine(fixture, "不同页数.pdf");
        File.Move(SchedulingPdf(fixture, 4), oldPdf);
        File.Move(SchedulingPdf(fixture, 1), badPdf);
        using (var wrong = File.OpenWrite(badPdf)) wrong.SetLength(new FileInfo(oldPdf).Length);
        var prior = pdfStore.AddAsync(oldPdf, new(2, SourceVersion.Capture(oldPdf)));
        Pump(prior);
        File.Move(oldPdf, newPdf);
        File.SetLastWriteTimeUtc(newPdf, File.GetLastWriteTimeUtc(newPdf).AddHours(1));
        var oldLocked = Path.Combine(fixture, "原密码文件.pdf");
        var newLocked = Path.Combine(fixture, "新路径密码文件.pdf");
        File.WriteAllBytes(oldLocked, PdfPasswordFixture());
        Pump(pdfStore.AddAsync(oldLocked, new(0, SourceVersion.Capture(oldLocked), 1)));
        File.Move(oldLocked, newLocked);

        var window = new BookmarkAssociationTestWindow(fixture, text: textStore, pdf: pdfStore)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            window.FindControl<MenuItem>("BookmarkManagerMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(() => window.OwnedWindows.OfType<BookmarkManagerWindow>().Any(dialog =>
                dialog.IsVisible && dialog.FindControl<ListBox>("BooksList")!.Items.Count == 3));
            var manager = window.OwnedWindows.OfType<BookmarkManagerWindow>().Single();
            var list = manager.FindControl<ListBox>("BooksList")!;
            var associate = manager.FindControl<Button>("AssociateBookButton")!;
            var notice = manager.FindControl<TextBlock>("Notice")!;
            void Select(string path) => list.SelectedItem = list.Items.Cast<object>().Single(item =>
                (string)item.GetType().GetProperty("Path")!.GetValue(item)! == path);
            void Pick(string path)
            {
                Check(associate.IsVisible && associate.IsEnabled, "The missing bookmark format offers association");
                window.Selection = path;
                associate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Window ConfirmWindow()
            {
                WaitUntil(() => manager.OwnedWindows.Any(dialog => dialog.IsVisible && dialog.Title == "确认关联 PDF"), 30000);
                return manager.OwnedWindows.Single(dialog => dialog.IsVisible && dialog.Title == "确认关联 PDF");
            }
            void Accept(Window dialogue) => ((StackPanel)dialogue.Content!).Children.OfType<StackPanel>().Single()
                .Children.OfType<Button>().Single(button => button.Name == "ConfirmPdfAssociationButton")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Select(oldText);
            Pick(badText);
            WaitUntil(() => associate.IsEnabled, 15000);
            Check(notice.Text!.Contains("原文") && textStore.ReadAsync(oldText).GetAwaiter().GetResult().Single() == savedText,
                "A same-length TXT with different content fails the original-offset check");
            Pick(newText);
            WaitUntil(() => associate.IsEnabled && !associate.IsVisible, 15000);
            var newSaved = textStore.ReadAsync(newText).GetAwaiter().GetResult().Single();
            Check(textStore.ReadAsync(oldText).GetAwaiter().GetResult().Count == 0
                && newSaved == savedText with { Anchor = savedText.Anchor with { ModifiedTicks = File.GetLastWriteTimeUtc(newText).Ticks } },
                "TXT association uses the saved GB18030 encoding and preserves the byte position and bookmark");

            Select(oldPdf);
            Pick(badPdf);
            WaitUntil(() => associate.IsEnabled, 15000);
            Check(notice.Text!.Contains("无法对应原书签")
                && pdfStore.ReadAsync(oldPdf).GetAwaiter().GetResult().Count == 1
                && !manager.OwnedWindows.Any(dialog => dialog.IsVisible),
                "A same-length PDF without the bookmarked page is rejected before confirmation");
            Pick(newPdf);
            var confirmation = ConfirmWindow();
            Check(pdfStore.ReadAsync(oldPdf).GetAwaiter().GetResult().Count == 1
                && pdfStore.ReadAsync(newPdf).GetAwaiter().GetResult().Count == 0,
                "PDF keeps the original association until the user confirms the new path");
            confirmation.Close(false);
            WaitUntil(() => associate.IsEnabled, 10000);
            Check(associate.IsVisible && pdfStore.ReadAsync(oldPdf).GetAwaiter().GetResult().Count == 1,
                "Cancelling PDF confirmation leaves its original record available");
            Pick(newPdf);
            confirmation = ConfirmWindow();
            using (var image = new RenderTargetBitmap(new PixelSize(460, Math.Max(200, (int)Math.Ceiling(confirmation.ClientSize.Height)))))
            {
                image.Render(confirmation);
                image.Save(Path.Combine(fixture, "pdf-association-confirmation.png"));
            }
            Accept(confirmation);
            WaitUntil(() => associate.IsEnabled && !associate.IsVisible, 15000);
            var newPdfBookmark = pdfStore.ReadAsync(newPdf).GetAwaiter().GetResult().Single();
            Check(pdfStore.ReadAsync(oldPdf).GetAwaiter().GetResult().Count == 0
                && newPdfBookmark == prior.Result.Bookmark with { Anchor = new(2, SourceVersion.Capture(newPdf), 4) },
                "Confirmed PDF association preserves the physical page and fills a legacy missing page count");

            Select(oldLocked);
            Pick(newLocked);
            WaitUntil(() => manager.OwnedWindows.Any(dialog => dialog.IsVisible && dialog.Title == "PDF 密码"), 15000);
            var password = manager.OwnedWindows.Single(dialog => dialog.IsVisible && dialog.Title == "PDF 密码");
            var passwordContent = (StackPanel)password.Content!;
            passwordContent.Children.OfType<TextBox>().Single().Text = PdfFixturePassword;
            var buttons = passwordContent.Children.OfType<StackPanel>().Single();
            buttons.Children.OfType<Button>().Single(button => button.IsDefault)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Accept(ConfirmWindow());
            WaitUntil(() => associate.IsEnabled && !associate.IsVisible, 15000);
            Check(pdfStore.ReadAsync(oldLocked).GetAwaiter().GetResult().Count == 0
                && pdfStore.ReadAsync(newLocked).GetAwaiter().GetResult().Single().Anchor.PageIndex == 0,
                "Encrypted PDF uses the existing password dialog before verification and confirmation");
            manager.Close();
        }
        finally { window.Close(); }
    }

    private static void WriteBook(string path, string text)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string contents)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(contents);
        }
        Add("META-INF/container.xml", "<container><rootfiles><rootfile full-path='book.opf'/></rootfiles></container>");
        Add("book.opf", "<package unique-identifier='id'><metadata><identifier id='id'>association-fixture</identifier><title>书签关联测试</title></metadata><manifest><item id='text' href='chapter.xhtml' media-type='application/xhtml+xml'/></manifest><spine><itemref idref='text'/></spine></package>");
        Add("chapter.xhtml", $"<html><head/><body><p>封面</p><p>{text}</p><p>插图</p></body></html>");
    }
}
