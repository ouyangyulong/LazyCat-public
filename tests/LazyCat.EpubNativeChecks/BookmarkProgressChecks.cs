using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task BookmarkProgressChecks(MainWindow window, EpubReaderView view, string? sample)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var path = sample ?? Program.Fixture("bookmark-progress");
        var store = new EpubBookmarksStore(Path.Combine(Program.Root, "epub-bookmarks.json"));
        var stamp = SourceVersion.Capture(path);
        var gate = (ResourceLoadGate)typeof(EpubReaderView).GetField("counterGate", flags)!.GetValue(view)!;
        using var held = await gate.EnterAsync();
        Task Call(string name, params object[] arguments) =>
            (Task)typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, arguments)!;
        window.Activate();
        await Call("ApplyReadingPreferencesAsync", new ReadingPreferences(Style: PageTurnStyle.Direct));
        await Call("OpenFilePath", path).WaitAsync(TimeSpan.FromSeconds(50));
        var button = window.FindControl<Button>("TextBookmarkButton")!;
        await Wait(() => button.IsEnabled && view.Interaction.CanNavigate, "bookmark button readiness");
        Program.Check(view.TotalPages is null, "The book is readable before full-book page counting finishes");

        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        EpubBookmark? early = null;
        await WaitAsync(async () => (early = (await store.ReadAsync(path)).SingleOrDefault()) is not null
            && button.IsEnabled, "saving an early bookmark");
        var bookmark = early!;
        Program.Check(bookmark.Anchor.RecordedPercent() is null && bookmark.Anchor.Source == stamp,
            "An early bookmark persists its original anchor while progress is unknown");
        Program.Check(await store.RenameAsync(path, bookmark.Id, "原有书签名"), "An early bookmark can be renamed before counting");
        var stale = await store.AddAsync(path, bookmark.Anchor with { Source = stamp with { Modified = stamp.Modified.AddDays(-1) } });
        await Call("LoadEpubBookmarksAsync");

        if (sample is null)
        {
            await view.NavigateAsync(1);
            Program.Check(view.ChapterIndex == 1, "The reader can leave the bookmarked chapter before counting completes");
        }
        var menu = window.FindControl<MenuItem>("BookmarkManagerMenu")!;
        async Task<BookmarkManagerWindow> OpenManager()
        {
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Wait(() => window.OwnedWindows.OfType<BookmarkManagerWindow>().Any(dialog =>
                dialog.IsVisible && dialog.FindControl<ListBox>("BookmarksList")!.Items.Count == 2), "opening the bookmark manager");
            return window.OwnedWindows.OfType<BookmarkManagerWindow>().Single(dialog => dialog.IsVisible);
        }
        static double? Percent(ListBox rows) => (double?)rows.Items[0]!.GetType().GetProperty("Percent")!.GetValue(rows.Items[0]);
        var manager = await OpenManager();
        var list = manager.FindControl<ListBox>("BookmarksList")!;
        Program.Check(Percent(list) is null, "The manager shows pending progress without inventing a number");
        list.SelectedIndex = 0;
        held.Dispose();

        await Wait(() => Percent(list) is not null, "live percentage backfill", sample is null ? 40 : 180);
        var after = (await store.ReadAsync(path)).ToDictionary(item => item.Id);
        var page = view.PageNumberForBookmark(bookmark.Id);
        Program.Check(page is > 0 && view.TotalPages is > 0, "The original bookmark maps to a counted page");
        var expected = (page!.Value - 1) * 100d / view.TotalPages!.Value;
        Program.Check(Math.Abs(Percent(list)!.Value - expected) < .00001 && list.SelectedIndex == 0,
            "An already open manager refreshes the right row and keeps its selection");
        Program.Check(after[bookmark.Id].Anchor.Percent == expected && after[bookmark.Id].Name == "原有书签名"
            && after[bookmark.Id].Anchor.Position == bookmark.Anchor.Position,
            "The percentage is persisted under the original bookmark without changing its name or position");
        Program.Check(after[stale.Bookmark.Id].Anchor.Percent is null && SourceVersion.Capture(path) == stamp,
            "A bookmark from a changed source and the original book are left alone");
        if (sample is null)
            Program.Check(view.CurrentBookPage != page, "The percentage comes from the stored bookmark rather than the current page");

        manager.Close();
        await Task.Delay(150);
        typeof(MainWindow).GetMethod("ShowFolderView", flags)!.Invoke(window, null);
        manager = await OpenManager();
        Program.Check(Percent(manager.FindControl<ListBox>("BookmarksList")!) == expected,
            "A reopened manager shows the percentage after closing the book");
        manager.Close();
    }

    private static Task Wait(Func<bool> condition, string label, int seconds = 20) =>
        WaitAsync(() => Task.FromResult(condition()), label, seconds);

    private static async Task WaitAsync(Func<Task<bool>> condition, string label, int seconds = 20)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            while (!await condition()) await Task.Delay(40, deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        { throw new TimeoutException(label); }
    }
}
