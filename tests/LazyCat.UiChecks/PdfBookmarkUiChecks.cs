using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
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
    private static void CheckPdfBookmarksUi(string fixture)
    {
        var path = SchedulingPdf(fixture, 4);
        var original = File.ReadAllBytes(path);
        var saved = Path.Combine(fixture, "pdf-bookmarks.json");
        var store = new PdfBookmarksStore(saved);
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")),
            locationProvider: () => [], pdfBookmarks: store,
            sortSettings: new SortSettingsStore(Path.Combine(fixture, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumb.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "play.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethods(flags)
            .Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(window, args);
        var reading = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
        var panel = (ReadingBookmarksPanel<PdfBookmark>)typeof(MainWindow).GetField("pdfBookmarksPanel", flags)!.GetValue(window)!;
        var button = window.FindControl<Button>("TextBookmarkButton")!;
        var appearance = window.FindControl<Button>("TextAppearanceButton");
        var reader = window.FindControl<Grid>("ReaderArea")!;
        var actions = window.FindControl<StackPanel>("ReadingActions")!;
        bool Idle() => ((ReaderInteractionState)typeof(MainWindow).GetProperty("ReaderInteraction", flags)!.GetValue(window)!).CanNavigate
            && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible;
        void Open(string source) { Pump((Task)Call("OpenOffice", ContentLocation.Local(source))!, 30000); WaitUntil(Idle, 30000); Layout(window, 1500, 1000); }
        void Go(int page) { Call("GoToReadingPage", page); WaitUntil(Idle, 30000); Layout(window, 1500, 1000); }
        void Toggle() => Pump((Task)Call("TogglePdfBookmarkAsync")!, 30000);
        try
        {
            window.Show(); Layout(window, 1500, 1000); reading.DoublePage = false; Open(path);
            WaitUntil(() => button.IsEnabled, 10000);
            Check(button.IsVisible && button.IsEnabled && appearance is null && actions.IsVisible,
                "PDF offers page bookmarks without a font button");
            var root = (Control)window.Content!;
            Check(button.TranslatePoint(new Point(36, 0), root)!.Value.X < reader.TranslatePoint(default, root)!.Value.X,
                "PDF bookmark actions occupy a separate gutter outside the page viewport");
            Toggle();
            Check(panel.Items.Count == 1 && panel.Items[0].Anchor.PageIndex == 0 && panel.PageNumber(panel.Items[0]) == 1,
                "Adding a PDF bookmark persists the physical source page and displays a one-based page number");
            var first = panel.Items[0];
            var source = SourceVersion.Capture(path);
            Pump(store.AddAsync(path, new(0, source)));
            Check(store.ReadAsync(path).GetAwaiter().GetResult().Single().Anchor.PageCount == 4,
                "Adding the same PDF page twice retains its original page count without duplicating the bookmark");
            Go(2); Toggle();
            Check(panel.Items.Count == 2 && panel.Items.Any(b => b.Anchor.PageIndex == 2), "PDF bookmarks can be added on another page");
            var third = panel.Items.Single(b => b.Anchor.PageIndex == 2);
            panel.List.SelectedItem = first; panel.BeginRename(); panel.RenameInput.Text = "开始阅读";
            typeof(ReadingBookmarksPanel<PdfBookmark>).GetMethod("CommitRename", flags)!.Invoke(panel, null);
            WaitUntil(() => panel.Items.Any(b => b.Id == first.Id && b.Name == "开始阅读") && button.IsEnabled, 10000);
            Check(panel.Items.Single(b => b.Id == first.Id).Name == "开始阅读", "PDF bookmark names use the shared rename editor");
            panel.List.SelectedItem = panel.Items.Single(b => b.Id == first.Id);
            typeof(ReadingBookmarksPanel<PdfBookmark>).GetMethod("DeleteSelected", flags)!.Invoke(panel, null);
            WaitUntil(() => panel.Items.Count == 1 && button.IsEnabled, 10000);
            Check(panel.Items[0].Id == third.Id, "The shared list deletes only the selected PDF bookmark");
            Go(0);
            panel.List.SelectedItem = third;
            panel.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            WaitUntil(() => reading.Index == 2 && Idle(), 30000);
            Check(reading.Index == 2, "Enter on a PDF bookmark jumps through the existing page navigation path");
            Toggle(); Check(panel.Items.Count == 0, "The current PDF bookmark button removes a unique visible bookmark");
            Go(0); Toggle(); Go(1); Toggle();
            reading.MixedPages = false; reading.DoublePage = true; Go(0);
            WaitUntil(() => reading.SpreadEnd > reading.SpreadStart && Idle(), 30000);
            var count = panel.Items.Count; Toggle();
            Check(panel.Items.Count == count && count == 2, "A spread with two PDF bookmarks requires choosing the bookmark to remove");
            reading.DoublePage = false; Go(3);
            var modified = File.GetLastWriteTimeUtc(path);
            File.SetLastWriteTimeUtc(path, modified.AddMinutes(1));
            Toggle(); Check(panel.Items.Count == 2, "A changed PDF source cannot receive bookmarks for the stale open document");
            File.SetLastWriteTimeUtc(path, modified);
            Call("ShowFolderView"); Layout(window, 1500, 1000);
            Check(!actions.IsVisible && !button.IsVisible && panel.Items.Count == 0, "Leaving PDF clears bookmark UI and releases the action gutter");
            Open(path); WaitUntil(() => button.IsEnabled && panel.Items.Count == 2, 10000);
            Check(panel.Items.Count == 2 && new PdfBookmarksStore(saved).ReadAsync(path).GetAwaiter().GetResult().Count == 2,
                "Reopening PDF reloads bookmarks from the on-disk store");
            using (var shot = new RenderTargetBitmap(new PixelSize((int)root.Bounds.Width, (int)root.Bounds.Height)))
            { shot.Render(root); shot.Save(Path.Combine(fixture, "reader-pdf.png")); }
            Call("ShowFolderView");
            var text = Path.Combine(fixture, "gutter.txt"); File.WriteAllText(text, new string('文', 3000)); Open(text);
            var textView = window.FindControl<TextReaderView>("TextView")!;
            WaitUntil(() => !textView.Surface.IsLoading && textView.Interaction.CanNavigate, 30000); Layout(window, 1500, 1000);
            Check(appearance is null && button.IsVisible && button.TranslatePoint(new Point(36, 0), root)!.Value.X
                < textView.TranslatePoint(default, root)!.Value.X, "TXT reserves its bookmark gutter while typography lives in settings");
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme; Pump(Task.Delay(80)); Layout(window, 1500, 1000);
                WaitUntil(() => button.IsEnabled && textView.Interaction.CanNavigate, 30000);
                foreach (var action in new[] { button })
                {
                    byte[] Pixels()
                    {
                        using var image = new RenderTargetBitmap(new PixelSize(36, 36)); image.Render(action);
                        using var data = new MemoryStream(); image.Save(data); return data.ToArray();
                    }
                    ((IPseudoClasses)action.Classes).Set(":pointerover", false); var before = Pixels();
                    ((IPseudoClasses)action.Classes).Set(":pointerover", true); Pump(Task.Delay(60));
                    Check(before.SequenceEqual(Pixels()), $"{action.Name} keeps identical hover colors in {theme}");
                    ((IPseudoClasses)action.Classes).Set(":pointerover", false);
                }
                using var shot = new RenderTargetBitmap(new PixelSize((int)root.Bounds.Width, (int)root.Bounds.Height));
                shot.Render(root); shot.Save(Path.Combine(fixture, $"reader-gutter-{theme}.png"));
            }
            var status = window.FindControl<TextBlock>("StatusText")!;
            status.Text = "文件数量、阅读状态与错误提示";
            Check(!status.IsVisible && window.FindControl<Border>("ReadingFooter")!.IsVisible,
                "Bottom-left notices stay hidden while page controls remain available");
            Call("ShowFolderView");
            Check(!status.IsVisible && !actions.IsVisible, "Browsing also hides bottom-left notices and does not reserve reading action space");
            Pump((Task)Call("OpenDirectory", ContentLocation.Local(fixture), null, false, null, true, true)!, 30000);
            window.FindControl<TextBox>("SearchInput")!.Text = "gutter";
            WaitUntil(() => status.IsVisible && status.Text == "正在搜索…", 10000);
            Check(status.IsVisible && status.Text == "正在搜索…", "Search debounce retains the bottom-left search hint");
            Pump((Task)Call("SearchCurrentDirectory")!, 30000);
            Check(status.IsVisible && status.Text!.Contains("搜索"), "Completed search retains its result summary");
            status.Text = "普通提示";
            Check(!status.IsVisible, "An unrelated status update cannot appear while viewing search results");
            Call("UpdateBrowsingStatus");
            Check(status.IsVisible, "Selecting search results can restore the search summary");
            Pump((Task)Call("ReturnFromSearch")!, 30000);
            Check(!status.IsVisible, "Leaving search hides the bottom-left hint again");
        }
        finally { window.Close(); }
        Check(original.SequenceEqual(File.ReadAllBytes(path)), "Bookmark actions never modify the source PDF");
        var moved = Path.Combine(fixture, "moved.pdf"); File.Move(path, moved);
        Pump(store.ApplyPathChangeAsync(path, moved, false));
        Check(store.ReadAsync(moved).GetAwaiter().GetResult().Count == 2 && store.ReadAsync(path).GetAwaiter().GetResult().Count == 0,
            "PDF bookmarks follow file path changes through the shared store");
        File.WriteAllText(saved, "broken-json");
        try { store.AddAsync(moved, new(3, SourceVersion.Capture(moved))).GetAwaiter().GetResult(); }
        catch (System.Text.Json.JsonException) { }
        Check(File.ReadAllText(saved) == "broken-json", "A damaged PDF bookmark store is preserved instead of overwritten");
    }

    private sealed class BookmarkFocusCheckApp : App
    {
        internal static string Fixture = "";

        protected override MainWindow CreateMainWindow() => new(new RecentFilesStore(Path.Combine(Fixture, "recent.json")),
            locationProvider: () => [], windowSettings: new WindowSettingsStore(Path.Combine(Fixture, "window.json")));

        public override void OnFrameworkInitializationCompleted()
        {
            base.OnFrameworkInitializationCompleted();
            var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var window = (MainWindow)desktop.MainWindow!;
            window.Opened += async (_, _) =>
            {
                try { await CheckBookmarkFocusAsync(window, Fixture); desktop.Shutdown(0); }
                catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); }
            };
        }
    }

    private static async Task CheckBookmarkFocusAsync(MainWindow window, string fixture)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var reading = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
        var button = window.FindControl<Button>("TextBookmarkButton")!;
        var reader = window.FindControl<Grid>("ReaderArea")!;
        var pdf = SchedulingPdf(fixture, 4);
        var glyph = window.FindControl<Avalonia.Controls.Shapes.Path>("TextBookmarkGlyph")!;
        var interaction = typeof(MainWindow).GetProperty("ReaderInteraction", flags)!;
        var loading = window.FindControl<Border>("ReadingLoadingIndicator")!;
        await Task.Delay(250);
        window.Activate();
        await (Task)typeof(MainWindow).GetMethod("OpenOffice", flags)!.Invoke(window, [ContentLocation.Local(pdf)])!;
        await WaitFor(() => button.IsVisible && button.IsEnabled, "The PDF reader and its bookmark action are ready");
        window.Activate();
        await WaitFor(() => window.IsActive, "The PDF window is active for keyboard input");
        await CheckToggle("PDF", true);
        await TurnPdfPage(Key.Right, 1, "The first arrow key after adding a PDF bookmark turns the page");
        await TurnPdfPage(Key.Left, 0, "The reader can return to the bookmarked PDF page by keyboard");
        await CheckToggle("PDF", false);

        var text = Path.Combine(fixture, "bookmark-focus.txt");
        await File.WriteAllTextAsync(text, string.Concat(Enumerable.Repeat("书签焦点测试与正文内容。\n", 500)));
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [text])!;
        var textView = window.FindControl<TextReaderView>("TextView")!;
        window.FindControl<TabControl>("SidebarTabs")!.SelectedIndex = 2;
        await WaitFor(() => textView.IsVisible && textView.Interaction.CanNavigate && button.IsEffectivelyVisible && button.IsEnabled,
            "The TXT reader and its bookmark action are ready");
        await CheckToggle("TXT", true);
        await CheckToggle("TXT", false);

        async Task TurnPdfPage(Key key, int page, string description)
        {
            ((InputElement)window.FocusManager!.GetFocusedElement()!).RaiseEvent(new KeyEventArgs
                { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            await WaitFor(() => reading.Index == page && !loading.IsVisible
                && ((ReaderInteractionState)interaction.GetValue(window)!).CanLeave, description);
        }

        async Task CheckToggle(string format, bool adding)
        {
            if (!window.IsActive) window.Activate();
            await WaitFor(() => window.IsActive, $"The {format} reader is active before invoking the bookmark action");
            Check(button.Focus(), $"The {format} bookmark action accepts keyboard focus");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => button.IsEnabled && glyph.Classes.Contains("bookmarked") == adding,
                $"The {format} bookmark action completes (adding: {adding})");
            await WaitFor(() => reader.IsKeyboardFocusWithin,
                $"The {format} bookmark action returns focus to the reader (adding: {adding})");
        }

        static async Task WaitFor(Func<bool> condition, string description)
        {
            for (var attempt = 0; attempt < 400 && !condition(); attempt++) await Task.Delay(25);
            Check(condition(), description);
        }
    }
}
