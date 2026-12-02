using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static class KindleChecks
{
    public static async Task<int> RunAsync(string directory)
    {
        var paths = Directory.GetFiles(directory).Where(FileFormats.IsKindleBook).OrderBy(path => path).ToArray();
        Program.Check(paths.Any(path => Path.GetExtension(path) == ".azw3") &&
            paths.Any(path => Path.GetExtension(path) == ".mobi"), "Both Kindle variants have real samples");
        var thumbnail = new ThumbnailService(new ContentSources());
        var properties = new FilePropertyReader();
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var token = deadline.Token;
            var source = SourceVersion.Capture(path);
            var item = new ContentItem(ContentLocation.Local(path), name, false, null);
            var metadata = await properties.ReadAsync(item, token);
            Program.Check(metadata.Values[PropertyField.Type] == $"{Path.GetExtension(path)[1..].ToUpperInvariant()} · 电子书",
                $"Inspector type identifies the original ebook: {name}");
            using var book = await EpubDocument.OpenAsync(path, token);
            Program.Check(book.Path == path && book.SourceLength == source.Length && book.SourceModifiedUtc == source.Modified,
                $"Original identity: {name}");
            Program.Check(book.Chapters.Count > 0 && book.Spine.Count > 0, $"Reading order and contents: {name}");

            using var server = new EpubResourceServer(book);
            using var client = new HttpClient();
            using var response = await client.GetAsync(server.Url(book.Spine[0]), token);
            Program.Check(response.IsSuccessStatusCode, $"Local WebView resource: {name}");
            using var cover = await thumbnail.ReadAsync(item, token);
            var issue = ContentDisplayIssues.Get(ContentLocation.Local(path), ContentDisplayScope.Preview);
            Program.Check(cover is not null && cover.PixelSize.Width > 0, $"Cover thumbnail: {name} {issue}");
            Program.Check(SourceVersion.Capture(path) == source, $"Source stays read-only: {name}");
        }
        Console.WriteLine($"Kindle checks passed: {Program.Count}");
        return 0;
    }
}

public partial class DesktopChecks
{
    private static async Task KindleDesktopChecks(MainWindow window, EpubReaderView view, Func<NativeWebView> web,
        string source, PageTurnStyle style)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        Task Call(string method, params object[] args) =>
            ((Task)typeof(MainWindow).GetMethod(method, flags)!.Invoke(window, args)!).WaitAsync(TimeSpan.FromSeconds(30));
        var path = Path.GetFullPath(source);
        var store = new EpubBookmarksStore(Path.Combine(Program.Root, "epub-bookmarks.json"));

        window.Activate();
        await Call("ApplyReadingPreferencesAsync", new ReadingPreferences(Style: style));
        await Call("OpenFilePath", path);
        await view.WaitForLayoutAsync().WaitAsync(TimeSpan.FromSeconds(20));
        var book = view.Document ?? throw new InvalidOperationException("Kindle sample did not open in the main window.");
        Program.Check(view.IsVisible && book.Path == path, "Kindle reading opens from the main window");
        if (book.HasReflowableReadingContent)
            Program.Check(window.Title == ProductIdentity.Name && window.FindControl<FilePropertiesPanel>("PropertiesPanel")!
                    .FindControl<TextBlock>("ReadingConstraintText")!.Text?.EndsWith(
                        "若书籍未使用规范化语义标记，可能会影响部分内容的阅读体验", StringComparison.Ordinal) == true,
                "Flowable Kindle books use the shared reflow notice and stable product title");
        var scrolling = style is PageTurnStyle.ContinuousScroll or PageTurnStyle.HorizontalScroll;
        if (!scrolling)
        {
            var target = book.Chapters.First(chapter => chapter.Target.Length != 0).Target;
            await view.NavigateTargetAsync(target).WaitAsync(TimeSpan.FromSeconds(20));
            Program.Check(book.IndexOf(target) == view.ChapterIndex, "Converted directory target opens the correct chapter");

            for (var chapter = 0; view.PageCount < 3 && chapter < book.Spine.Count; chapter++)
                await view.NavigateAsync(chapter).WaitAsync(TimeSpan.FromSeconds(20));
            Program.Check(view.PageCount >= 3, "A chapter has enough pages to check turning");
        }

        try
        {
            await WaitForStripAsync(() => Task.FromResult(view.Interaction.CanTurn && view.CanTurnNext), "next page ready");
        }
        catch (TimeoutException)
        {
            Console.WriteLine($"Chapter {view.ChapterIndex}, page {view.PageIndex}/{view.PageCount}, retry {view.CanRetryPage}, {view.Interaction}");
            Console.WriteLine(await web().InvokeReadingScript("""
                JSON.stringify({
                    shell: !!window.__lazycatStrip, status: window.__lazycatStrip?.status(0),
                    size: [innerWidth, innerHeight],
                    frames: Array.from(document.querySelectorAll('iframe')).map(frame => ({
                        ready: frame.contentDocument?.readyState,
                        marker: frame.contentDocument?.documentElement?.getAttribute('data-lazycat-rendered'),
                        pages: !!frame.contentWindow?.__lazycatPages,
                    }))
                })
                """));
            throw;
        }
        var page = (view.ChapterIndex, view.PageIndex);
        await view.TurnAsync(1).WaitAsync(TimeSpan.FromSeconds(20));
        await WaitForStripAsync(() => Task.FromResult(page != (view.ChapterIndex, view.PageIndex)),
            $"page advances from {page}", attempts: 440);
        Program.Check(view.IsVisible && view.Document == book, $"Kindle turn uses {style}");
        if (scrolling) return;

        await WaitForStripAsync(() => Task.FromResult(view.CanBookmark && view.Interaction.CanNavigate &&
            (bool)typeof(MainWindow).GetField("epubBookmarksLoaded", flags)!.GetValue(window)!), "Kindle bookmark ready");
        await Call("ToggleEpubBookmarkAsync");
        var bookmark = (await store.ReadAsync(path, default)).Single();
        Program.Check(bookmark.Anchor.Source == SourceVersion.Capture(path), "Bookmark is saved against the original Kindle file");

        typeof(MainWindow).GetMethod("ShowFolderView", flags)!.Invoke(window, null);
        await Call("OpenFilePath", path);
        await view.WaitForLayoutAsync().WaitAsync(TimeSpan.FromSeconds(20));
        await view.FirstPageAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Program.Check(await view.TryRestorePositionAsync(bookmark.Anchor.Position, default).WaitAsync(TimeSpan.FromSeconds(20)) &&
            view.CapturePosition()?.ChapterPath == bookmark.Anchor.Position.ChapterPath,
            "Bookmark restores after converting the original file again");
        Program.Check(await web().InvokeReadingScript("document.body.textContent.trim().length>0") == "true",
            "Native WebView renders text after reopening");
    }
    private static async Task KindleOpeningChecks(MainWindow window, EpubReaderView view, string sample, bool wide)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var path = Path.GetFullPath(sample);
        var directory = ContentLocation.Local(Path.GetDirectoryName(path)!);
        var location = ContentLocation.Local(path);
        var openDirectory = typeof(MainWindow).GetMethod("OpenDirectory", flags, null,
            [typeof(ContentLocation), typeof(ContentLocation), typeof(bool), typeof(int?), typeof(bool), typeof(bool)], null)!;
        var openSelected = typeof(MainWindow).GetMethod("OpenSelectedEntry", flags)!;
        var session = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
        var loading = window.FindControl<Border>("ReadingLoadingIndicator")!;
        var options = WindowSettingsStore.ForCurrentUser().Load();
        window.Width = options.Width;
        window.Height = options.Height;
        window.FindControl<TextReaderView>("TextView")!.SetAppearance(TextAppearanceSettingsStore.ForCurrentUser().Load());
        window.Activate();

        Program.Check(await (Task<bool>)openDirectory.Invoke(window, [directory, location, false, null, false, true])!,
            "Open sample directory and select the MOBI");
        session.DoublePage = wide;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var opened = (Task)openSelected.Invoke(window, null)!;
        while (!opened.IsCompleted && elapsed.Elapsed < TimeSpan.FromSeconds(35))
        {
            await Task.Delay(500);
            if (elapsed.ElapsedMilliseconds % 2000 < 550)
                Console.WriteLine($"OPEN {elapsed.Elapsed.TotalSeconds:F1}s: loading={loading.IsVisible} document={view.Document is not null} retry={view.CanRetryPage} page={view.PageIndex + 1}/{view.PageCount} {view.Interaction}");
        }
        await opened.WaitAsync(TimeSpan.FromSeconds(1));
        Program.Check(view.Document?.Path == path && view.CanBookmark && !view.CanRetryPage && !loading.IsVisible,
            $"First readable page clears the loading indicator ({elapsed.Elapsed.TotalSeconds:F1}s)");
        var web = view.GetVisualDescendants().OfType<NativeWebView>().Single(child => child.Name == "EpubPrimary");
        Program.Check(await web.InvokeReadingScript("document.documentElement.hasAttribute('data-lazycat-visible')") == "true",
            "The primary page is visible in the native WebView");
        Program.Check(view.Wide == wide && view.DisplayPages == (wide ? 2 : 1),
            "The opening layout matches the requested number of pages");
    }
}
