using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private readonly LatestWorkQueue findPainting = new();
    private bool webFindOpen;
    private (string Query, int Chapter, int Occurrence, int Page, int Direction, string Layout)? webFindHit;

    internal bool CanFindText => ready && !sourceInvalid && Document is not null && Interaction.CanNavigate;

    internal async Task<ResourceLease<int[]>> CountFindChaptersAsync(string query, CancellationToken token)
    {
        if (Document is not { } document || !EnsureSourceCurrent()) throw new OperationCanceledException();
        using var priority = ContentWorkScheduler.Use(ContentWorkPriority.Background);
        using var service = new EpubResourceServer(document, ContentWorkPriority.Background, textMeasurement: true);
        var web = new NativeWebView();
        using var host = ResourceLease<Window>.Create(() => new Window
        {
            Name = "EpubFindMeasurementWindow", Content = web,
            Width = Math.Max(100, readingAreaSize.Width - 16), Height = Math.Max(100, readingAreaSize.Height - 16),
            MinWidth = 0, MinHeight = 0, SystemDecorations = SystemDecorations.None,
            ShowInTaskbar = false, ShowActivated = false, Opacity = 0, Position = new PixelPoint(-20000, -20000)
        }, window => window.Close(), "epub-find-native-estimate", 64L << 20);
        web.EnvironmentRequested += ReadingWebViewEnvironment.Configure;
        web.NavigationStarted += (_, e) =>
        {
            if (e.Request?.ToString() != "about:blank" && service.BookPath(e.Request) is null) e.Cancel = true;
        };
        web.NewWindowRequested += (_, e) => e.Handled = true;
        Uri? expected = null;
        TaskCompletionSource<bool>? loaded = null;
        web.NavigationCompleted += (_, e) =>
        {
            if (e.Request?.AbsoluteUri == expected?.AbsoluteUri) loaded?.TrySetResult(e.IsSuccess);
        };

        host.Value.Show();
        ReadingWebViewEnvironment.HideMeasurementWindow(host.Value);
        host.Value.UpdateLayout();
        var countLease = ResourceLease<int[]>.Create(() => new int[document.Spine.Count], _ => { },
            "epub-find-counts", 64L + document.Spine.Count * sizeof(int));
        try
        {
            var counts = countLease.Value;
            for (var chapter = 0; chapter < counts.Length; chapter++)
            {
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(Document, document) || !EnsureSourceCurrent()) throw new OperationCanceledException();
                // Raster-only spine entries have no document text layer.
                if (EpubResourceServer.ResourceTypeFor(document, document.Spine[chapter])?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true) continue;
                var paper = LeafSizeAt(chapter);
                web.Width = paper.Width;
                web.Height = paper.Height;
                web.Measure(paper);
                web.Arrange(new Rect(paper));
                host.Value.UpdateLayout();
                loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
                expected = new UriBuilder(service.Url(document.Spine[chapter])) { Query = "lazycat-find=" + chapter }.Uri;
                web.Navigate(expected);
                if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15), token)) throw new IOException("无法读取章节正文。");
                var result = await web.InvokeReadingScript(ReadingWebFind.Script + ";" + ReadingWebFind.Search(query), token);
                counts[chapter] = ReadingWebFind.Parse(result).Count;
            }
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Document, document) || !EnsureSourceCurrent()) throw new OperationCanceledException();
            return countLease;
        }
        catch { countLease.Dispose(); throw; }
    }

    internal async Task<ReadingWebFind.ReadResult> FindStartAsync(string query, CancellationToken token)
    {
        if (engine is not { } leaf || Document is not { } document) throw new OperationCanceledException();
        var chapter = ChapterIndex;
        var position = CapturePosition();
        var point = position?.DomPath is { } dom && document.IndexOf(position.ChapterPath) == chapter
            ? new { dom, character = position.CharacterOffset } : null;
        var command = Scrolls
            ? "JSON.stringify(window.__lazycatStrip.evaluate(" + chapter + ",w=>w.__lazycatFind.read("
                + ReadingWebFind.Serialize(query) + ",-1," + ReadingWebFind.Serialize(point) + ",true)))"
            : ReadingWebFind.Search(query, point: point, fromViewport: true);
        var json = await leaf.Value.InvokeReadingScript(command, token);
        return json is null or "null" ? new(0, 0, null) : ReadingWebFind.Parse(json);
    }

    internal async Task<bool> ShowFindMatchAsync(string query, int chapter, int occurrence, int direction, CancellationToken token)
    {
        var found = false;
        await ScheduleNavigation(async pending =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, pending);
            var navigationToken = linked.Token;
            if (Document is not { } document || engine is not { } leaf) return;
            var origin = (ChapterIndex, PageIndex);
            var web = leaf.Value;
            if (!Scrolls)
            {
                if (ChapterIndex != chapter) await NavigateCoreAsync(chapter, null, navigationToken, true);
                if (!IsCurrent(web, document) || ChapterIndex != chapter) return;
                var point = ReadingWebFind.Parse(await web.InvokeReadingScript(ReadingWebFind.Search(query, occurrence), navigationToken)).Point;
                if (point is not null && int.TryParse(await web.InvokeReadingScript("window.__lazycatPages.pageForPosition("
                    + ReadingWebFind.Serialize(point) + ")", navigationToken), out var page))
                {
                    await ShowPageAsync(page, navigationToken);
                    await RefreshPeerAsync(navigationToken);
                    navigationToken.ThrowIfCancellationRequested();
                    webFindHit = (query, chapter, occurrence, page, direction, LayoutKey);
                    found = true;
                }
                else await RestoreUsablePageAsync(origin, navigationToken);
            }
            else
            {
                await WithStripChapterAsync(web, chapter, navigationToken, async () =>
                {
                    var input = ReadingWebFind.Serialize(new { query, occurrence });
                    var json = await web.InvokeReadingScript("JSON.stringify(window.__lazycatStrip.evaluate(" + chapter
                        + ",w=>{const p=" + input + ";return w.__lazycatFind.read(p.query,p.occurrence)}))", navigationToken);
                    if (json is null or "null" || ReadingWebFind.Parse(json).Point is not { } point) return;
                    var encoded = ReadingWebFind.Serialize(point);
                    var page = 0;
                    if (ScrollPages)
                    {
                        var result = await web.InvokeReadingScript("window.__lazycatStrip.evaluate(" + chapter
                            + ",w=>w.__lazycatPages.pageForPosition(" + encoded + "))", navigationToken);
                        if (!int.TryParse(result, out page)) return;
                    }
                    found = await web.InvokeReadingScript($"window.__lazycatStrip.finish({chapter},null,{encoded},false)", navigationToken) == "true";
                    if (!found) return;
                    navigationToken.ThrowIfCancellationRequested();
                    webFindHit = (query, chapter, occurrence, page, direction, LayoutKey);
                    if (ScrollPages) await ReadVisibleStripPageAsync(web, navigationToken);
                    else
                    {
                        ChapterIndex = chapter;
                        stablePosition = new(document.Spine[chapter], 0, point.Character, DomPath: point.Dom);
                    }
                });
                if (!found && ChapterIndex != origin.ChapterIndex)
                    await NavigateCoreAsync(origin.ChapterIndex, null, navigationToken, true);
            }
            navigationToken.ThrowIfCancellationRequested();
            if (found && IsCurrent(web, document))
            {
                await PaintWebFindAsync();
                ViewChanged?.Invoke();
            }
        });
        token.ThrowIfCancellationRequested();
        return found;
    }

    internal bool TextSelectionActive { get; private set; }

    internal async Task<string?> ReadSelectedTextAsync(Point? anchor)
    {
        var document = Document;
        var version = generation;
        if (!ready || document is null || !EnsureSourceCurrent()) return null;
        var leaves = VisibleLeaves().OrderByDescending(leaf => anchor is { } point
                && this.TranslatePoint(point, leaf.Web) is { } local && new Rect(leaf.Web.Bounds.Size).Contains(local))
            .ThenByDescending(leaf => leaf.Web.IsKeyboardFocusWithin);
        foreach (var (web, _, _) in leaves)
        {
            if (!web.IsEffectivelyVisible || MacWebPageSnapshot.IsContentHidden(web)) continue;
            var text = await web.InvokeReadingScript(ReadingWebFind.SelectedText);
            if (!ReferenceEquals(Document, document) || generation != version || !ready || !EnsureSourceCurrent()) return null;
            if (!string.IsNullOrEmpty(text)) return text;
        }
        return null;
    }

    internal Task SetTextSelectionAsync(bool enabled)
    {
        TextSelectionActive = enabled;
        return PaintWebFindAsync();
    }

    internal Task ResetFindAsync(bool open)
    {
        webFindOpen = open;
        webFindHit = null;
        return PaintWebFindAsync();
    }

    private (int Min, int Max)? FindPageRange(int chapter, int hitChapter, int hitPage, int direction)
    {
        if (bookPageIndex is { } index)
        {
            var center = index.PageAt(hitChapter, hitPage);
            var selected = ReadingPrefetchWindow.Select(index.Count, center, center, direction);
            var chapterStart = index.PageAt(chapter, 0);
            var start = Math.Max(chapterStart, selected.Min());
            var end = Math.Min(chapterStart + index.ChapterCount(chapter) - 1, selected.Max());
            return start <= end ? (start - chapterStart, end - chapterStart) : null;
        }
        if (chapter != hitChapter) return null;
        var pages = Math.Max(hitPage + 1, KnownChapterPageCount(chapter) ?? PageCount);
        var nearby = ReadingPrefetchWindow.Select(pages, hitPage, hitPage, direction);
        return (nearby.Min(), nearby.Max());
    }

    private IEnumerable<int> FindScopeChapters(int chapter, int page, int direction)
    {
        if (bookPageIndex is not { } index) return [chapter];
        var center = index.PageAt(chapter, page);
        return ReadingPrefetchWindow.Select(index.Count, center, center, direction)
            .Select(number => index.Locate(number).Chapter).Distinct();
    }

    private Task PaintWebFindAsync() => findPainting.Replace(async token =>
    {
        if (engine is not { } leaf || Document is not { } document || !ready) return;
        var open = webFindOpen;
        var selection = TextSelectionActive;
        var hit = webFindHit;
        var web = leaf.Value;
        try
        {
            if (hit is { } saved && saved.Layout != LayoutKey && !Continuous)
            {
                // Resolve the hit with the current layout before enabling selection on other chapters.
                var input = ReadingWebFind.Serialize(new { query = saved.Query, occurrence = saved.Occurrence });
                const string resolve = "w=>{const hit=INPUT,p=w.__lazycatFind.read(hit.query,hit.occurrence).point;return p?w.__lazycatPages.pageForPosition(p):-1}";
                var expression = resolve.Replace("INPUT", input, StringComparison.Ordinal);
                string? page = null;
                if (ScrollPages)
                    page = await web.InvokeReadingScript("window.__lazycatStrip.evaluate(" + saved.Chapter + "," + expression + ")", token);
                else if (ChapterIndex == saved.Chapter)
                    page = await web.InvokeReadingScript("(" + expression + ")(window)", token);
                if (int.TryParse(page, out var number) && number >= 0)
                {
                    token.ThrowIfCancellationRequested();
                    hit = (saved.Query, saved.Chapter, saved.Occurrence, number, saved.Direction, LayoutKey);
                    webFindHit = hit;
                }
                else hit = null;
            }
            var state = hit is { } match ? new
            {
                query = match.Query, chapter = match.Chapter, occurrence = match.Occurrence, direction = match.Direction,
                scopes = ScrollPages ? FindScopeChapters(match.Chapter, match.Page, match.Direction)
                    .Select(ch => (Chapter: ch, Range: FindPageRange(ch, match.Chapter, match.Page, match.Direction)))
                    .Where(item => item.Range is not null)
                    .ToDictionary(item => item.Chapter, item => new { pageMin = item.Range!.Value.Min, pageMax = item.Range.Value.Max }) : null
            } : null;
            if (Scrolls)
            {
                await web.InvokeReadingScript("window.__lazycatStrip.find?.(" + (open ? "true" : "false") + ","
                    + ReadingWebFind.Serialize(state) + "," + (selection ? "true" : "false") + ");true", token);
                return;
            }

            await PaintLeaf(web, ChapterIndex);
            if (peerEngine is { } peer && secondLeaf is { } other) await PaintLeaf(peer.Value, other.Chapter);
            async Task PaintLeaf(NativeWebView view, int chapter)
            {
                if (!ReferenceEquals(Document, document) || token.IsCancellationRequested) return;
                var range = hit is { } target ? FindPageRange(chapter, target.Chapter, target.Page, target.Direction) : null;
                var settings = range is { } bounds ? new { pageMin = bounds.Min, pageMax = bounds.Max } : null;
                await view.InvokeReadingScript("window.__lazycatFind?.setOpen(" + (open ? "true" : "false") + ");"
                    + "window.__lazycatFind?.mark(" + ReadingWebFind.Serialize(hit?.Query) + ","
                    + (hit is { } selected && selected.Chapter == chapter ? selected.Occurrence : -1)
                    + "," + ReadingWebFind.Serialize(settings) + ");window.__lazycatFind?.setSelection(" +
                    (selection ? "{bounds:()=>({top:0,bottom:innerHeight})}" : "null") + ");true", token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine("EPUB search paint: " + error.Message); }
    });

    private (int Chapter, int Page, LeafLocation? Peer, int Generation, string Layout, object? Index)? findPaintIdentity;
    private void ScheduleWebFindPaint()
    {
        if ((!webFindOpen && !TextSelectionActive) || !ready) return;
        var identity = (ChapterIndex, PageIndex, secondLeaf, generation, LayoutKey, (object?)bookPageIndex);
        if (identity == findPaintIdentity) return;
        findPaintIdentity = identity;
        _ = PaintWebFindAsync();
    }
}
