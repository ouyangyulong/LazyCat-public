using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using LazyCat.Services;
using LazyCat.Core;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    public bool Continuous { get; private set; }
    private bool stripReady;
    private Guid[] visibleScrollBookmarks = [];
    internal IReadOnlyList<Guid> VisibleScrollBookmarks => visibleScrollBookmarks;
    internal string? ContinuousContentsTarget { get; private set; }

    private static string SerializeStripContents(EpubDocument document)
    {
        var entries = new List<(int Chapter, string Target, string Fragment)>();
        void Collect(IEnumerable<EpubChapter> chapters)
        {
            foreach (var chapter in chapters)
            {
                if (chapter.SourcePageLabel is not null) continue;
                var target = chapter.Target;
                var separator = target.IndexOf('#');
                if (separator >= 0 && EpubDocument.CfiFragment(target) is null)
                {
                    var index = document.IndexOf(target);
                    if (index >= 0) entries.Add((index, target, Uri.UnescapeDataString(target[(separator + 1)..])));
                }
                Collect(chapter.Children);
            }
        }
        Collect(document.Chapters);
        return JsonSerializer.Serialize(entries.GroupBy(entry => entry.Chapter).ToDictionary(group => group.Key,
            group => group.Select(entry => new { target = entry.Target, fragment = entry.Fragment })));
    }

    private string StripBackgroundJson()
    {
        if (Background is not ISolidColorBrush brush) return JsonSerializer.Serialize("transparent");
        var color = brush.Color;
        var alpha = (byte)Math.Round(color.A * brush.Opacity);
        return JsonSerializer.Serialize($"#{color.R:x2}{color.G:x2}{color.B:x2}{alpha:x2}");
    }

    private Task<string?> ApplyStripAppearanceAsync(NativeWebView web, CancellationToken token, bool reflow = true) =>
        InvokePageScriptAsync(web, "window.__lazycatStrip.appearance(" + ReadingAppearanceJson() + "," + StripBackgroundJson()
            + (ScrollPages ? "," + StripLayoutJson() + "," + (reflow ? "true" : "false") : "") + ")", token);

    internal Task SetContinuousAsync(bool continuous) => SetReadingModeAsync(continuous, false);

    internal Task ApplyReadingPreferencesAsync(ReadingPreferences preferences)
    {
        TurnAnimationEnabled = preferences.Style == PageTurnStyle.Paper && (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows());
        return SetReadingModeAsync(preferences.TextIsUnpaginated, preferences.TextPagesScroll,
            preferences.ScrollHorizontally, preferences.HorizontalLeft);
    }

    internal async Task SetReadingModeAsync(bool continuous, bool scrollPages, bool horizontal = false, bool? leftward = null)
    {
        horizontal &= scrollPages;
        if (Continuous == continuous && ScrollPages == scrollPages && ScrollHorizontally == horizontal
            && preferPageLeft == leftward) return;
        if (Document is not null)
        {
            await absoluteTransition;
            Task layout;
            // A live setting can coincide with a resize queued by the dialog.
            do { layout = layoutTransition; await layout; } while (layout != layoutTransition);
        }
        if (Document is null)
        {
            Continuous = continuous;
            ScrollPages = scrollPages;
            ScrollHorizontally = horizontal;
            preferPageLeft = leftward;
            stripLastLeaf = null;
            stripCanTurnNext = false;
            return;
        }

        await ScheduleNavigation(async token =>
        {
            var position = CapturePosition();
            Continuous = continuous;
            ScrollPages = scrollPages;
            ScrollHorizontally = horizontal;
            preferPageLeft = leftward;
            stripLastLeaf = null;
            stripCanTurnNext = false;
            stripReady = false;
            visibleScrollBookmarks = [];
            ContinuousContentsTarget = null;
            paperNumberUpdates.Cancel();
            paperNumberIdentity = null;
            if (bookPageIndex is null || pageCountKey != LayoutKey || pendingReferenceChapters.Count > 0
                || !continuous && countedWithScrollPages != scrollPages) ClearBookPageNumbers();
            else
            {
                // The paginated geometry remains valid while the chapter view is in use.
                referenceUpdates.Cancel();
                pendingReferenceChapters.Clear();
                lastReferenceMeasure = null;
            }
            ClearBookPrefetch();
            DropPeer();
            forcedSolo = false;
            await NavigateCoreAsync(ChapterIndex, null, token, true);
            if (position is not null) await PlacePositionAsync(position, token);
            if (!Scrolls) await RefreshPeerAsync(token);
        });
    }

    private Task MoveContinuousChapterAsync(int direction)
    {
        if (Document is not { } document || direction == 0) return Task.CompletedTask;
        var target = ChapterIndex + Math.Sign(direction);
        return target >= 0 && target < document.Spine.Count ? NavigateAsync(target) : Task.CompletedTask;
    }

    private async Task NavigateStripAsync(NativeWebView web, EpubDocument document, int chapter, string? fragment, CancellationToken token)
    {
        if (!stripReady)
        {
            ResizePaper(readingAreaSize, false);
            var origin = server!;
            ready = false;
            var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            navigationReady = waiter;
            expectedNavigation = new UriBuilder(origin.ScrollDocument) { Query = "lazycat-strip=" + (++generation) }.Uri;
            try
            {
                web.Stop();
                web.Navigate(expectedNavigation);
                if (!await WaitNavigationReadyAsync(waiter.Task, token)) throw new IOException("连续阅读页面加载失败。");
                var sources = JsonSerializer.Serialize(document.Spine.Select(path => origin.Url(path).AbsoluteUri));
                var common = sources + "," + (ScrollPages ? StripLayoutJson() + "," : "") + ReadingAppearanceJson()
                    + "," + StripBackgroundJson() + "," + JsonSerializer.Serialize(ReadingScrollWindow.WebSettings) + ",";
                var script = ScrollPages ? ReadingWebPageChrome.Script + ";" + PageStripScript + "(" + common + InstallScrollPageScript + ");true"
                    : ChapterStripScript + "(" + common + SerializeStripContents(document) + "," + ScrollFrameInstaller(ImageScript + "(false);" + CfiScript + ";" + ReadingWebFind.Script) + ");true";
                await InvokePageScriptAsync(web, ScrollPointerBridgeScript + ";" + ReadingWebFind.Script + ";" + PointerScript + ";" + script, token);
                stripReady = true;
            }
            finally
            {
                if (ReferenceEquals(navigationReady, waiter)) { navigationReady = null; expectedNavigation = null; }
            }
        }

        await WithStripChapterAsync(web, chapter, token, async () =>
        {
            var hash = JsonSerializer.Serialize(fragment);
            if (await InvokePageScriptAsync(web, $"window.__lazycatStrip.finish({chapter},{hash},null,false)", token) != "true")
                throw new IOException("章节内的目标位置不存在。");
            if (ScrollPages) await ReadVisibleStripPageAsync(web, token);
        });
        ready = true;
        if (ScrollPages)
        {
            pageRetry = null;
            ViewChanged?.Invoke();
            return;
        }
        if (ChapterIndex != chapter) ContinuousContentsTarget = null;
        ChapterIndex = chapter;
        PageIndex = LastVisiblePageIndex = 0;
        PageCount = 1;
        IsImagePage = false;
        stablePosition = await ReadStripPositionAsync(web, chapter, token);
        await RefreshContinuousBookmarksAsync(token);
        pageRetry = null;
        ViewChanged?.Invoke();
    }

    private async Task LoadStripChapterAsync(NativeWebView web, int chapter, CancellationToken token)
    {
        await InvokePageScriptAsync(web, $"window.__lazycatStrip.open({chapter});true", token);
        while (PageRetryRemaining > 0)
        {
            var status = await InvokePageScriptAsync(web, $"window.__lazycatStrip.status({chapter})", token);
            if (status == "ready") return;
            if (status == "failed") throw new IOException("章节资源加载失败。");
            await Task.Delay(35, token);
        }
        throw new TimeoutException("等候章节载入超时。");
    }

    private async Task<EpubReadingPosition?> ReadStripPositionAsync(NativeWebView web, int chapter, CancellationToken token)
    {
        var document = Document;
        var json = await InvokePageScriptAsync(web, $"JSON.stringify(window.__lazycatStrip.point({chapter}))", token);
        if (document is null || !IsCurrent(web,document) || string.IsNullOrEmpty(json) || json == "null") return null;
        using var data = JsonDocument.Parse(json);
        return ReadPositionDetails(data.RootElement, document.Spine[chapter], document);
    }

    private async Task WithStripChapterAsync(NativeWebView web, int chapter, CancellationToken token, Func<Task> place)
    {
        try
        {
            await LoadStripChapterAsync(web,chapter,token);
            await place();
        }
        finally
        {
            if (engine?.Value == web && stripReady)
            {
                try { await web.InvokeReadingScript("window.__lazycatStrip.cancel();true", timeout: TimeSpan.FromSeconds(1)); }
                catch (Exception error) when (error is OperationCanceledException or TimeoutException or InvalidOperationException) { }
            }
        }
    }

    private async Task<bool> PlaceStripPositionAsync(EpubReadingPosition position, CancellationToken token)
    {
        if (!ready || !stripReady || engine is not { } lease || Document is not { } document) return false;
        var index = document.IndexOf(position.ChapterPath);
        if (index < 0) return false;
        var web = lease.Value;
        var placed = false;
        await WithStripChapterAsync(web,index,token,async () =>
        {
            var point = PointJson(position);
            if (position.DomPath is null && position.Cfi is not null)
            {
                var cfi = CfiParameters(document, position.Cfi);
                if (cfi is null) return;
                var resolved = await InvokePageScriptAsync(web, $"JSON.stringify(window.__lazycatStrip.resolve({index},{JsonSerializer.Serialize(cfi)}))", token);
                if (string.IsNullOrEmpty(resolved) || resolved == "null") return;
                point = resolved;
            }
            placed = await InvokePageScriptAsync(web, $"window.__lazycatStrip.finish({index},null,{point},false)", token) == "true";
            if (placed && ScrollPages) await ReadVisibleStripPageAsync(web, token);
        });
        if (!placed || !IsCurrent(web,document)) return false;
        if (!ScrollPages) ChapterIndex = index;
        stablePosition = position;
        ViewChanged?.Invoke();
        return true;
    }

    private void TrackStripPosition(JsonElement message)
    {
        if (!Scrolls || !stripReady || !ready || pendingPosition is not null || Document is not { } document) return;
        if (ScrollPages) { TrackStripPage(message); return; }
        if (!message.TryGetProperty("index", out var value) || !value.TryGetInt32(out var index) || index < 0 || index >= document.Spine.Count) return;
        if (!message.TryGetProperty("position", out var point) || point.ValueKind != JsonValueKind.Object) return;
        stablePosition = ReadPositionDetails(point, document.Spine[index], document);
        var bookmarksChanged = message.TryGetProperty("bookmarks", out var bookmarks)
            && ApplyContinuousBookmarkState(bookmarks);
        var target = message.TryGetProperty("contentsTarget", out var contents) && contents.ValueKind == JsonValueKind.String
            ? contents.GetString() : null;
        if (ChapterIndex == index && !bookmarksChanged && ContinuousContentsTarget == target) return;
        ContinuousContentsTarget = target;
        ChapterIndex = index;
        ViewChanged?.Invoke();
    }

    private bool ApplyContinuousBookmarkState(JsonElement state)
    {
        if (!state.TryGetProperty("revision", out var revision) || revision.GetInt32() != bookmarkReferencesRevision
            || !state.TryGetProperty("ids", out var ids) || ids.ValueKind != JsonValueKind.Array) return false;
        var visible = ids.EnumerateArray().Where(id => id.ValueKind == JsonValueKind.String && id.TryGetGuid(out _))
            .Select(id => id.GetGuid()).Where(bookmarkPositions.ContainsKey).ToArray();
        if (visible.SequenceEqual(visibleScrollBookmarks)) return false;
        visibleScrollBookmarks = visible;
        return true;
    }

    internal async Task<bool> RefreshContinuousBookmarksAsync(CancellationToken token = default)
    {
        if (!Continuous || !stripReady || !ready || engine is not { } lease || Document is not { } document) return false;
        var web = lease.Value;
        var revision = bookmarkReferencesRevision;
        try
        {
            var positions = bookmarkPositions.Select(pair => new
            {
                id = pair.Key, chapter = document.IndexOf(pair.Value.ChapterPath), dom = pair.Value.DomPath,
                character = pair.Value.CharacterOffset,
                cfi = pair.Value.DomPath is null ? CfiParameters(document, pair.Value.Cfi) : null
            });
            var json = await web.InvokeReadingScript(
                $"JSON.stringify(window.__lazycatStrip.setBookmarks({revision},{JsonSerializer.Serialize(positions)}))", token);
            if (!IsCurrent(web, document) || !Continuous || revision != bookmarkReferencesRevision || json is null) return false;
            using var state = JsonDocument.Parse(json);
            if (ApplyContinuousBookmarkState(state.RootElement)) ViewChanged?.Invoke();
            return true;
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or TimeoutException or JsonException)
        { return false; }
    }

    private async Task ScrollToStripEndAsync(CancellationToken token)
    {
        if (engine is not { } web || Document is not { } document || !ready) return;
        var last = document.Spine.Count - 1;
        if (ScrollPages) await ShowStripPageAsync(int.MaxValue, token);
        else await InvokePageScriptAsync(web.Value, $"window.__lazycatStrip.finish({last},null,null,true)", token);
    }
}
