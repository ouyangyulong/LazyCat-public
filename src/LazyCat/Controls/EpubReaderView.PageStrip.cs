using System.Text.Json;
using Avalonia.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    internal bool ScrollPages { get; private set; }
    internal bool ScrollHorizontally { get; private set; }
    internal double ScrollViewportLength => ScrollHorizontally ? Bounds.Width : Bounds.Height;
    private bool? preferPageLeft;
    internal bool Scrolls => Continuous || ScrollPages;
    private LeafLocation? stripLastLeaf;
    private bool stripCanTurnNext;
    private string StripLayoutJson()
    {
        var papers = Enumerable.Range(0, Document?.Spine.Count ?? 0).Select(chapter =>
        {
            var leaf = LeafSizeAt(chapter);
            return new
            {
                width = (int)leaf.Width, height = (int)leaf.Height, slots = SlotsAt(chapter),
                leading = !CanPair(new(chapter, 0), new(chapter, 1)),
                firstRight = PrimaryOnRightAt(new(chapter, 0)),
                pairFromPrevious = chapter > 0 && CanPair(new(chapter - 1, 1), new(chapter, 0))
            };
        });
        return JsonSerializer.Serialize(new
        {
            papers, doublePage = Wide, spreadGap = SpreadGap, pagination = PaginationSettings,
            horizontal = ScrollHorizontally, leftward = Direction.SpineRight, spreadRightToLeft = SpreadRightToLeft,
            number = new { margin = ReadingPageChrome.MinimumMargin, font = ReadingPageChrome.FontSize,
                line = ReadingPageChrome.LineHeight, clearance = ReadingPageChrome.Clearance,
                dark = ReadingPageChrome.DarkInk, light = ReadingPageChrome.LightInk }
        });
    }

    private Task ShowStripPageAsync(int page, CancellationToken token, int? targetChapter = null)
    {
        if (engine is not { } lease || !ready) return Task.CompletedTask;
        var chapter = targetChapter ?? ChapterIndex;
        var web = lease.Value;
        return WithStripChapterAsync(web, chapter, token, async () =>
        {
            if (await InvokePageScriptAsync(web, $"window.__lazycatStrip.finish({chapter},null,null,false,{page})", token) != "true")
                throw new IOException("无法定位滚动区中的页面。");
            await ReadVisibleStripPageAsync(web, token);
        });
    }

    private async Task ReadVisibleStripPageAsync(NativeWebView web, CancellationToken token)
    {
        var version = generation;
        var document = Document;
        while (PageRetryRemaining > 0)
        {
            var json = await InvokePageScriptAsync(web, "JSON.stringify(window.__lazycatStrip.state())", token);
            token.ThrowIfCancellationRequested();
            if (document is null || !IsCurrent(web, document) || version != generation) throw new OperationCanceledException();
            if (!string.IsNullOrEmpty(json) && json != "null")
            {
                using var state = JsonDocument.Parse(json);
                if (TrackStripPage(state.RootElement)) return;
            }
            await Task.Delay(35, token);
        }
        throw new TimeoutException("等候分页内容载入超时。");
    }

    private bool TrackStripPage(JsonElement state)
    {
        if (!ScrollPages || Document is not { } document || !stripReady || sourceInvalid) return false;
        if (state.GetProperty("key").GetString() != PaginationKey) return false;
        var chapter = state.GetProperty("index").GetInt32();
        if (chapter < 0 || chapter >= document.Spine.Count) return false;
        var paper = LeafSizeAt(chapter);
        if (state.GetProperty("width").GetInt32() != (int)paper.Width || state.GetProperty("height").GetInt32() != (int)paper.Height) return false;
        var before = (ChapterIndex, PageIndex, PageCount, stripLastLeaf, stripCanTurnNext);
        ChapterIndex = chapter;
        PageIndex = state.GetProperty("page").GetInt32();
        PageCount = state.GetProperty("count").GetInt32();
        stripLastLeaf = state.GetProperty("last") is { ValueKind: JsonValueKind.Object } last
            ? new LeafLocation(last.GetProperty("chapter").GetInt32(), last.GetProperty("page").GetInt32()) : null;
        LastVisiblePageIndex = stripLastLeaf is { } companion && companion.Chapter == chapter ? companion.Page : PageIndex;
        DisplayPages = SlotsAt(chapter);
        stripCanTurnNext = state.GetProperty("next").GetBoolean();
        IsImagePage = state.GetProperty("image").GetBoolean();
        if (state.GetProperty("position") is { ValueKind: JsonValueKind.Object } point)
            stablePosition = ReadPositionDetails(point, document.Spine[chapter], document);
        TrackBookPages(state);
        if (before != (ChapterIndex, PageIndex, PageCount, stripLastLeaf, stripCanTurnNext)) ViewChanged?.Invoke();
        return true;
    }

    private async Task TurnStripAsync(int direction)
    {
        if (!ready || engine is not { } lease || Document is not { } document) return;
        var web = lease.Value;
        var version = generation;
        var state = await web.InvokeReadingScript($"window.__lazycatStrip.turn({direction})");
        // A prefetched page can publish immediately. Unready pages still publish
        // from the strip after loading.
        if (generation != version || !IsCurrent(web, document) || state is null or "" or "null") return;
        using var snapshot = JsonDocument.Parse(state);
        TrackStripPage(snapshot.RootElement);
    }

    private Task SyncStripPageNumbersAsync()
    {
        if (!ready || !stripReady || engine is not { } lease || Document is not { } document)
            return paperNumberUpdates.WhenIdle;
        var web = lease.Value;
        var index = bookPageIndex;
        var identity = $"{generation}/{LayoutKey}/{index?.Revision}/{Appearance.UseSourcePageLabels}";
        if (paperNumberIdentity == identity) return paperNumberUpdates.WhenIdle;
        paperNumberIdentity = identity;
        return paperNumberUpdates.Replace(async token =>
        {
            try
            {
                var values = index is null ? null : Enumerable.Range(0, document.Spine.Count)
                    .Select(chapter => new { start = index.PageAt(chapter, 0) + 1, count = index.ChapterCount(chapter) }).ToArray();
                var labels = new Dictionary<string, string>();
                if (index is not null && Appearance.UseSourcePageLabels)
                    for (var chapter = 0; chapter < document.Spine.Count; chapter++)
                        foreach (var marker in document.SourcePagesAt(chapter))
                            if (marker.SourcePageLabel is { Length: > 0 } label && index.PageForTarget(marker.Target) is { } page)
                                labels.TryAdd($"{chapter}:{page - (index.PageAt(chapter, 0) + 1)}", label);
                if (!IsCurrent(web, document) || paperNumberIdentity != identity) return;
                var input = JsonSerializer.Serialize(new { values, labels, key = PaginationKey });
                await web.InvokeReadingScript("((s)=>window.__lazycatStrip.numbers(s.values,s.labels,s.key))(" + input + ")", token);
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (paperNumberIdentity == identity) paperNumberIdentity = null;
                System.Diagnostics.Trace.WriteLine("Scrolled EPUB page numbers: " + error.Message);
            }
        });
    }
}
