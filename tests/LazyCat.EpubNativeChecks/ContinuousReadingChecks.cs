using System.IO.Compression;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task ContinuousEpubChecks(MainWindow window, EpubReaderView view, Func<NativeWebView> web)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var apply = typeof(MainWindow).GetMethod("ApplyReadingPreferencesAsync", flags)!;
        Task SetMode(bool continuous) => (Task)apply.Invoke(window,
            [continuous ? new ReadingPreferences(ReadingMode.Unpaginated, PageTurnStyle.ContinuousScroll) : new ReadingPreferences()])!;
        Task<string?> Script(string expression) => web().InvokeReadingScript(expression);
        async Task WaitFor(Func<Task<bool>> done)
        {
            for (var i = 0; i < 150; i++) { if (await done()) return; await Task.Delay(20); }
            throw new TimeoutException("Continuous EPUB");
        }
        const string paragraphTop = """
            (()=>{const frame=document.querySelector('iframe[src$="/a.xhtml"]');
            return frame.getBoundingClientRect().top+frame.contentDocument.getElementById('p80').getBoundingClientRect().top})()
            """;
        const string scroll = "document.getElementById('reader-scroll')";
        if (Program.SamplePath is { } sample && OperatingSystem.IsMacOS())
        {
            await SetMode(true);
            await (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [sample])!;
            await view.WaitForLayoutAsync();
            window.Activate();
            view.FocusReading();
            await Task.Delay(250);
            for (var chapter = view.ChapterIndex; chapter < Math.Min(view.Document!.Spine.Count, 3); chapter++)
            {
                await view.NavigateAsync(chapter);
                double Offset(string? value) => double.Parse(value!, System.Globalization.CultureInfo.InvariantCulture);
                var initial = Offset(await Script(scroll+".scrollTop"));
                var prior = initial;
                for (var move = 0; move < 10; move++)
                {
                    NativeScrollInput.ScrollMac(web(), -120, precise: true);
                    await Task.Delay(110);
                    var current = Offset(await Script(scroll+".scrollTop"));
                    if (current + 1 < prior) throw new InvalidOperationException($"Scrolled backward from {prior} to {current} at chapter {chapter}");
                    prior = current;
                }
                Program.Check(prior > initial, $"The real EPUB continues scrolling from chapter {chapter + 1}");
            }
            view.Clear();
            return;
        }
        window.RequestedThemeVariant = ThemeVariant.Light;
        await SetMode(true);
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [FrameFixture()])!;
        await view.WaitForLayoutAsync();
        var overlay = view.GetVisualDescendants().OfType<PageTurnOverlay>().Single();
        var readingUri = web().Source;
        Program.Check(view.DisplayPages == 1 && view.TotalPages is null && !view.IsCountingBookPages
            && await Script("!!window.__lazycatStrip && document.getElementById('reader-scroll').scrollHeight>innerHeight*3") == "true",
            "EPUB opens as a single-width strip without pagination");
        var readerArea = window.FindControl<Grid>("ReaderArea")!;
        string ExpectedBackdrop()
        {
            var color = ((ISolidColorBrush)readerArea.Background!).Color;
            return $"rgb({color.R}, {color.G}, {color.B})";
        }
        Task<string?> Backdrop() => Script("getComputedStyle(document.body).backgroundColor");
        Program.Check(await Backdrop() == ExpectedBackdrop(), "EPUB chapter spacing uses the light reader area background");
        await WaitFor(async () => await Script("window.__lazycatStrip.status(1)==='ready'") == "true");
        if (OperatingSystem.IsMacOS())
        {
            window.Activate();
            view.FocusReading();
            NativeScrollInput.ScrollMac(web(), -3, precise: false);
            await WaitFor(async () => await Script(scroll+".scrollTop>10") == "true");
            var line = await Script(scroll+".scrollTop");
            NativeScrollInput.ScrollMac(web(), -120, precise: true);
            await WaitFor(async () => await Script(scroll+".scrollTop>"+line) == "true");
            Program.Check(!overlay.IsVisible, "Native mouse-wheel and pixel scroll drive the continuous viewport");
            await Script(scroll+".scrollTop=0;true");
        }
        await Script("document.querySelector('iframe').contentDocument.body.dispatchEvent(new WheelEvent('wheel',{deltaY:280,bubbles:true,cancelable:true}));true");
        await WaitFor(async () => await Script(scroll+".scrollTop>10") == "true");
        Program.Check(view.ChapterIndex == 0 && !overlay.IsVisible, "A wheel event over an embedded chapter scrolls the shared view");
        await Script(scroll+".scrollTop=document.querySelectorAll('section')[1].getBoundingClientRect().top+"+scroll+".scrollTop-innerHeight/2;true");
        await WaitFor(async () => await Script("Array.from(document.querySelectorAll('section')).map(e=>e.getBoundingClientRect()).filter(p=>p.top<innerHeight && p.bottom>0).length===2") == "true");
        Program.Check(await Script("document.querySelectorAll('section')[1].offsetTop-document.querySelectorAll('section')[0].offsetTop-document.querySelectorAll('iframe')[0].clientHeight===8") == "true",
            "The viewport shows the ending and start of neighboring chapters separated by paper spacing");
        view.ScrollBy(500);
        await WaitFor(() => Task.FromResult(view.ChapterIndex == 1));
        Program.Check(web().Source == readingUri && !overlay.IsVisible, "Scrolling crosses a chapter boundary without navigation or animation");
        var tree = window.FindControl<TreeView>("DocumentContentsTree")!;
        var contents = ((IEnumerable<MainWindow.DocumentContentsItem>)tree.ItemsSource!).ToArray();
        Program.Check(contents[1].IsCurrentChapter, "The contents follows the top chapter during scrolling");
        await view.NavigateAsync(0, "p80");
        Program.Check(await Script("Math.abs("+paragraphTop+")<24") == "true", "A contents fragment locates its paragraph in the strip");
        await WaitFor(() => Task.FromResult(contents[0].Children[0].IsCurrentChapter));
        var contentsButton = window.FindControl<Button>("SidebarContentsButton")!;
        typeof(MainWindow).GetMethod("SidebarSectionClick", flags)!.Invoke(window, [contentsButton, new Avalonia.Interactivity.RoutedEventArgs()]);
        await view.WaitForLayoutAsync();
        await WaitFor(() => Task.FromResult(contents[0].IsExpanded && tree.GetVisualDescendants().OfType<Border>()
            .Any(row => row.Classes.Contains("current-chapter") && ReferenceEquals(row.DataContext, contents[0].Children[0]))));
        Program.Check(!contents[0].IsCurrentChapter && !contents[1].IsCurrentChapter, "The contents expands and highlights just the active section");
        typeof(MainWindow).GetMethod("ToggleSidebar", flags)!.Invoke(window, null);
        await view.WaitForLayoutAsync();
        await view.NavigateAsync(0, "p80");
        var bookmark = await view.CaptureDetailedPositionAsync() ?? throw new InvalidOperationException("No continuous EPUB position");
        view.SetAppearance(view.Appearance with { Size = 20 });
        await view.WaitForLayoutAsync();
        Program.Check(!view.CanRetryPage && await Script("Math.abs("+paragraphTop+")<42") == "true",
            "A font change reflows the strip around its paragraph");
        await view.TurnAsync(1);
        Program.Check(view.ChapterIndex == 1 && !overlay.IsVisible && web().Source == readingUri,
            "Next chapter locates its paper in the same view");
        Program.Check(await view.TryRestorePositionAsync(bookmark) && view.ChapterIndex == 0
            && await Script("Math.abs("+paragraphTop+")<42") == "true", "A bookmark restores its paragraph across chapter boundaries");
        await SetMode(false);
        await view.WaitForLayoutAsync();
        // WebView2 publishes the restored page after its layout task completes.
        await WaitFor(async () => view.PageIndex > 0
            && await Script("!!window.__lazycatPages && !window.__lazycatStrip") == "true");
        Program.Check(view.PageIndex > 0 && await Script("!!window.__lazycatPages && !window.__lazycatStrip") == "true",
            "Switching to paginated EPUB keeps the source paragraph");
        await SetMode(true);
        Program.Check(view.DisplayPages == 1 && await Script(scroll+".scrollTop>100") == "true",
            "Switching back keeps the scrolled source position");
        window.RequestedThemeVariant = ThemeVariant.Dark;
        await view.WaitForLayoutAsync();
        Program.Check(await Backdrop() == ExpectedBackdrop(), "EPUB chapter spacing follows a live switch to the dark reader background");
        view.SetAppearance(view.Appearance with { DarkBackground = "#242D38" });
        await view.WaitForLayoutAsync();
        Program.Check(await Backdrop() == ExpectedBackdrop() && await Script(
            "(()=>{const f=document.querySelector('iframe');return f.contentWindow.getComputedStyle(f.contentDocument.body).backgroundColor})()") == "rgb(36, 45, 56)",
            "A custom paper color applies to chapter contents without recoloring the backdrop");
        await view.NavigateAsync(0, "p80");
        var addAt80 = await view.CaptureDetailedPositionAsync() ?? throw new InvalidOperationException("Missing first bookmark anchor");
        var toggle = typeof(MainWindow).GetMethod("ToggleEpubBookmarkAsync", flags)!;
        Task Toggle() => (Task)toggle.Invoke(window, null)!;
        var button = window.FindControl<Button>("TextBookmarkButton")!;
        var glyph = window.FindControl<Control>("TextBookmarkGlyph")!;
        var store = (EpubBookmarksStore)typeof(MainWindow).GetField("epubBookmarks", flags)!.GetValue(window)!;
        var doc = view.Document!;
        await WaitFor(() => Task.FromResult(button.IsEnabled));
        await Toggle();
        await WaitFor(() => Task.FromResult(glyph.Classes.Contains("bookmarked")));
        view.ScrollBy(-90);
        await WaitFor(async () => await Script(paragraphTop+" > 45") == "true");
        Program.Check(glyph.Classes.Contains("bookmarked"), "A visible bookmark stays marked away from the top of the viewport");
        await Toggle();
        Program.Check((await store.ReadAsync(doc.Path)).Count == 0, "A single visible bookmark is removed by the toolbar action");
        await view.NavigateAsync(0, "p82");
        var addAt82 = await view.CaptureDetailedPositionAsync() ?? throw new InvalidOperationException("Missing second bookmark anchor");
        var version = new SourceVersion(true, doc.SourceLength, doc.SourceModifiedUtc);
        await store.AddAsync(doc.Path, new(addAt80, version, "First"));
        await store.AddAsync(doc.Path, new(addAt82, version, "Second"));
        await (Task)typeof(MainWindow).GetMethod("LoadEpubBookmarksAsync", flags)!.Invoke(window, null)!;
        await view.NavigateAsync(0, "p78");
        await Toggle();
        Program.Check((await store.ReadAsync(doc.Path)).Count == 2 && window.FindControl<TabControl>("SidebarTabs")!.SelectedIndex == 2,
            "Two visible bookmarks open the list and leave both anchors in place");
        view.Clear();
    }

    private static async Task FixedStripChecks(MainWindow window, EpubReaderView view, Func<NativeWebView> web)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        const int pages = 7;
        var source = Path.Combine(Program.Root, "continuous-fixed.epub");
        using (var archive = ZipFile.Open(source, ZipArchiveMode.Create))
        {
            void Add(string path, string text)
            {
                using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(text);
            }
            Add("META-INF/container.xml", "<container><rootfiles><rootfile full-path='book.opf'/></rootfiles></container>");
            var manifest = string.Concat(Enumerable.Range(0,pages).Select(i=>$"<item id='p{i}' href='p{i}.xhtml' media-type='application/xhtml+xml'/>"));
            var spine = string.Concat(Enumerable.Range(0,pages).Select(i=>$"<itemref idref='p{i}'/>"));
            Add("book.opf", $"<package><metadata><title>Fixed strip</title><meta property='rendition:layout'>pre-paginated</meta></metadata><manifest>{manifest}</manifest><spine>{spine}</spine></package>");
            for (var i=0;i<pages;i++)
                Add($"p{i}.xhtml", "<html xmlns='http://www.w3.org/1999/xhtml'><head><meta name='viewport' content='width=600,height=1200'/></head><body><svg xmlns='http://www.w3.org/2000/svg' width='600' height='1200'/></body></html>");
        }
        await (Task)typeof(EpubReaderView).GetMethod("SetContinuousAsync", flags)!.Invoke(view, [true])!;
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [source])!;
        const string nearFirstSeam = """
            (()=>{const view=document.getElementById('reader-scroll'),next=view.querySelectorAll('section')[1];
            view.scrollTop=next.getBoundingClientRect().top+view.scrollTop-32;return String(view.scrollTop)})()
            """;
        var beforeSeam = await web().InvokeReadingScript(nearFirstSeam);
        view.ScrollBy(95);
        await Task.Delay(450);
        Program.Check(view.ChapterIndex == 1 && await web().InvokeReadingScript(
            "document.getElementById('reader-scroll').scrollTop>="+beforeSeam+"+90") == "true",
            "Mounting the next fixed-layout chapter preserves the offset across the seam");
        await view.NavigateAsync(3);
        Program.Check(view.ChapterIndex == 3
            && await web().InvokeReadingScript("document.querySelectorAll('iframe').length===3 && !document.querySelector(`iframe[src$='/p0.xhtml']`)") == "true",
            "A fixed-layout jump keeps only the target and nearby chapter frames mounted");
        Program.Check(await web().InvokeReadingScript("(()=>{const f=document.querySelector(`iframe[src$='/p3.xhtml']`);return Math.abs(f.clientHeight-f.clientWidth*2)<2})()") == "true",
            "A fixed-layout chapter scales its authored canvas to strip width");
        await view.NavigateAsync(5);
        Program.Check(view.ChapterIndex == 5 && await web().InvokeReadingScript("document.querySelectorAll('iframe').length===3 && !document.querySelector(`iframe[src$='/p3.xhtml']`)") == "true",
            "Moving the strip window discards offscreen chapter frames");
        view.Clear();
    }
}
