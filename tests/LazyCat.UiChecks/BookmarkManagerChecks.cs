using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckBookmarkManager(string fixture)
    {
        CheckBookmarkDirectoryMigration(Path.Combine(fixture, "migration"));
        static T Value<T>(object row, string property) => (T)row.GetType().GetProperty(property)!.GetValue(row)!;
        var text = new TextBookmarksStore(Path.Combine(fixture, "text.json"));
        var epub = new EpubBookmarksStore(Path.Combine(fixture, "epub.json"));
        var pdf = new PdfBookmarksStore(Path.Combine(fixture, "pdf.json"));
        var pdfPath = SchedulingPdf(fixture, 4);
        var textPath = Path.Combine(fixture, "散文与短篇.txt");
        var epubPath = Path.Combine(fixture, "电子书阅读示例.epub");
        var mobiPath = Path.Combine(fixture, "长篇小说.mobi");
        var emptyPath = Path.Combine(fixture, "已删除全部书签.txt");
        var version = SourceVersion.Capture(pdfPath);
        Pump(pdf.AddAsync(pdfPath, new(2, version)));
        Pump(pdf.AddAsync(pdfPath, new(3, version, 4)));
        var bookmark = text.AddAsync(textPath, new(25, 100, 0, 65001, "前", "锚", "后"));
        Pump(bookmark);
        Pump(text.RenameAsync(textPath, bookmark.Result.Bookmark.Id, "第二章 · 写给读者"));
        var removed = text.AddAsync(emptyPath, bookmark.Result.Bookmark.Anchor);
        Pump(removed);
        Pump(text.DeleteAsync(emptyPath, removed.Result.Bookmark.Id));
        var legacy = epub.AddAsync(epubPath, new(new("chapter.xhtml", 0, 0), version, "37.5%"));
        Pump(legacy);
        Pump(epub.RenameAsync(epubPath, legacy.Result.Bookmark.Id, "旧版书签"));
        Pump(epub.AddAsync(mobiPath, new(new("chapter.xhtml", 0, 0), version, "书签")));

        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")),
            locationProvider: () => [], textBookmarks: text, epubBookmarks: epub, pdfBookmarks: pdf)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var launcher = new BookmarkDirectoryProbe();
        typeof(MainWindow).GetField("launcher", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, launcher);
        window.Show();
        try
        {
            var entry = window.FindControl<MenuItem>("BookmarkManagerMenu")!;
            BookmarkManagerWindow Open()
            {
                entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                WaitUntil(() => window.OwnedWindows.OfType<BookmarkManagerWindow>().Any(dialog => dialog.IsVisible));
                var dialog = window.OwnedWindows.OfType<BookmarkManagerWindow>().Single();
                WaitUntil(() => dialog.FindControl<TextBlock>("EmptyMessage")!.Text != "正在读取书签…");
                return dialog;
            }
            var manager = Open();
            var books = manager.FindControl<ListBox>("BooksList")!;
            var saved = manager.FindControl<ListBox>("BookmarksList")!;
            var count = manager.FindControl<TextBlock>("BookmarkCount")!;
            Check(books.Items.Count == 4 && books.Items.Cast<object>().All(book => Value<string>(book, "Path") != emptyPath),
                "The manager lists only books with saved bookmarks across the existing stores");
            void Select(string path) => books.SelectedItem = books.Items.Cast<object>().Single(book => Value<string>(book, "Path") == path);
            Select(textPath);
            var row = saved.Items.Cast<object>().Single();
            Check(count.Text == "共 1 个书签" && Value<int>(row, "Number") == 1
                && Value<string>(row, "Name") == "第二章 · 写给读者" && Value<string>(row, "Position") == "25%",
                "TXT displays the bookmark number, saved name and source percentage");
            Select(epubPath);
            row = saved.Items.Cast<object>().Single();
            Check(Value<string>(row, "Name") == "旧版书签" && Value<string>(row, "Position") == "37.5%",
                "A renamed legacy EPUB bookmark uses its original stored percentage");
            Select(mobiPath);
            Check(Value<string>(saved.Items.Cast<object>().Single(), "Position") == "—",
                "Unknown electronic-book positions do not invent a percentage");
            Select(pdfPath);
            WaitUntil(() => saved.Items.Cast<object>().Any(item => Value<int>(item, "Number") == 1 && Value<string>(item, "Position") == "50%"));
            Check(count.Text == "共 2 个书签" && saved.Items.Cast<object>().Select(item => Value<string>(item, "Position")).SequenceEqual(["50%", "75%"]),
                "PDF uses verified page counts for legacy and newly saved physical pages");
            var directory = manager.FindControl<Button>("BookmarkDirectoryButton")!;
            Check(Path.GetFileName(ReadingBookmarkStorage.DirectoryPath) == "Bookmarks"
                && manager.FindControl<TextBlock>("BookmarkDirectoryText")!.Text == ReadingBookmarkStorage.DirectoryPath
                && Equals(ToolTip.GetTip(directory), ReadingBookmarkStorage.DirectoryPath),
                "The footer exposes the real bookmark folder and its complete path");
            directory.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => launcher.Opened is not null);
            var physical = (string)typeof(FileTransfer).GetMethod("Physical", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, [ReadingBookmarkStorage.DirectoryPath])!;
            Check(launcher.Opened == ContentLocation.Local(physical),
                "Clicking the footer opens the bookmark folder itself through the same launcher as the cache field");

            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                manager.RequestedThemeVariant = theme;
                Layout(manager, 720, 440);
                using var image = new RenderTargetBitmap(new PixelSize(720, 440));
                image.Render(manager);
                image.Save(Path.Combine(fixture, $"bookmark-manager-{theme}.png"));
            }
            manager.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(!manager.IsVisible, "Escape closes the bookmark manager");

            File.WriteAllText(Path.Combine(fixture, "pdf.json"), "{broken");
            manager = Open();
            Check(manager.FindControl<ListBox>("BooksList")!.Items.Count == 3
                && manager.FindControl<TextBlock>("Notice")!.Text == "无法读取PDF书签。",
                "An unreadable store preserves the entries from other formats and reports the failure");
            manager.Close();
            Check(File.ReadAllText(Path.Combine(fixture, "pdf.json")) == "{broken", "The manager never rewrites a damaged bookmark file");
        }
        finally { window.Close(); }
    }

    private static void CheckBookmarkDirectoryMigration(string fixture)
    {
        var directory = Path.Combine(fixture, "Bookmarks");
        var book = Path.Combine(fixture, "book");
        var source = new SourceVersion(true, 100, DateTime.UnixEpoch);
        var text = new TextBookmarkAnchor(10, 100, 0, 65001, "前", "锚", "后");
        var root = ProjectStorage.FindRoot(AppContext.BaseDirectory);
        Check(root is not null, "Project discovery uses the executable location");
        var projectRoot = OperatingSystem.IsWindows() ? root : null;
        Check(ProjectStorage.DirectoryPath == projectRoot
            && ReadingBookmarkStorage.DirectoryPath == Path.Combine(projectRoot ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Book"), "Bookmarks")
            && ThumbnailDiskCache.DefaultDirectory == Path.Combine(projectRoot ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Book"), "Cache", "Previews-v1"),
            "Windows project builds use project data and macOS uses the existing user profile");
        var previous = Path.Combine(fixture, "previous.txt.json");
        var imported = Path.Combine(directory, "imported.txt.json");
        var originalAdd = new TextBookmarksStore(previous).AddAsync(book, text);
        Pump(originalAdd);
        var projectStore = new TextBookmarksStore(imported) { PreviousPath = previous };
        var projectRead = projectStore.ReadAsync(book);
        Pump(projectRead);
        Check(projectRead.Result.Single() == originalAdd.Result.Bookmark
            && File.ReadAllBytes(imported).SequenceEqual(File.ReadAllBytes(previous)),
            "Project bookmarks import the previous profile once and retain the original data");
        CheckMigration<TextBookmark,TextBookmarkAnchor>("txt-bookmarks.json", path => new TextBookmarksStore(path), text);
        CheckMigration<EpubBookmark,EpubBookmarkAnchor>("epub-bookmarks.json", path => new EpubBookmarksStore(path),
            new(new("chapter.xhtml", 0, 0), source, "37.5%", 37.5));
        CheckMigration<PdfBookmark,PdfBookmarkAnchor>("pdf-bookmarks.json", path => new PdfBookmarksStore(path), new(1, source, 4));

        var original = Path.Combine(fixture, "occupied.txt.json");
        var destination = Path.Combine(directory, "occupied.txt.json");
        var oldStore = new TextBookmarksStore(original);
        var newStore = new TextBookmarksStore(destination);
        Pump(oldStore.AddAsync(book, text));
        var existing = newStore.AddAsync(book, text with { Position = 25 });
        Pump(existing);
        var preserved = File.ReadAllBytes(original);
        var read = Attach(newStore, original).ReadAsync(book);
        Pump(read);
        Check(read.Result.Single() == existing.Result.Bookmark && File.ReadAllBytes(original).SequenceEqual(preserved),
            "A prior destination keeps priority while its legacy file is left intact");

        var blocked = Path.Combine(fixture, "blocked");
        File.WriteAllText(blocked, "occupied");
        var retry = Attach(new TextBookmarksStore(Path.Combine(blocked, "bookmarks.json")), original);
        try { Pump(retry.ReadAsync(book)); throw new Exception("The blocked directory allowed migration"); }
        catch (IOException)
        {
            Check(File.ReadAllBytes(original).SequenceEqual(preserved), "A directory error preserves the original bookmark file");
        }
        File.Delete(blocked);
        var recovered = retry.ReadAsync(book);
        Pump(recovered);
        Check(recovered.Result.Count == 1 && !File.Exists(original), "The next access retries the migration after the directory becomes available");

        void CheckMigration<TBookmark,TAnchor>(string file, Func<string,ReadingBookmarksStore<TBookmark,TAnchor>> create, TAnchor anchor)
            where TBookmark : ReadingBookmark<TAnchor>
        {
            var original = Path.Combine(fixture, file);
            var destination = Path.Combine(directory, file);
            var add = create(original).AddAsync(book, anchor);
            Pump(add);
            var bytes = File.ReadAllBytes(original);
            var first = Attach(create(destination), original).ReadAsync(book);
            var second = Attach(create(destination), original).ReadAsync(book);
            Pump(Task.WhenAll(first, second));
            Check(!File.Exists(original) && File.ReadAllBytes(destination).SequenceEqual(bytes)
                && first.Result.SequenceEqual([add.Result.Bookmark]) && second.Result.SequenceEqual(first.Result),
                $"{file} migrates intact and concurrent readers see the same record");
        }

        static ReadingBookmarksStore<TBookmark,TAnchor> Attach<TBookmark,TAnchor>(ReadingBookmarksStore<TBookmark,TAnchor> store, string path)
            where TBookmark : ReadingBookmark<TAnchor>
        {
            typeof(ReadingBookmarksStore<TBookmark,TAnchor>).GetProperty("LegacyPath", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(store, path);
            return store;
        }
    }

    private sealed class BookmarkDirectoryProbe : IPlatformFileLauncher
    {
        public ContentLocation? Opened { get; private set; }
        public void Open(ContentLocation location) => Opened = location;
        public Task RevealAsync(ContentLocation location) => throw new InvalidOperationException("The folder should be opened directly.");
    }
}
