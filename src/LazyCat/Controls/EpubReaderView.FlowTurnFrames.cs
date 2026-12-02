using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private sealed record FlowTurnLayout(PreparedTurnLayout View, EpubPageIndex? PageIndex);
    private readonly record struct FlowTurnGroup(LeafLocation First, LeafLocation? Second);
    private readonly record struct FlowTurnLeafKey(LeafLocation Location, bool Left);
    private sealed record FlowTurnIdentity(string Signature, Color Paper, string PaperNumber, int ChapterPages, EpubReadingPosition? Anchor);
    private sealed record FlowChapterCount(int Pages, EpubReadingPosition? Anchor);
    private sealed record PreparedFlowTurn(FlowTurnLayout Layout, FlowTurnGroup Group,
        FlowTurnIdentity Primary, FlowTurnIdentity? Companion);

    private readonly Dictionary<FlowTurnLeafKey, PreparedTurnLeaf<FlowTurnIdentity>> flowTurnLeaves = [];
    private readonly Dictionary<int, FlowChapterCount> flowTurnChapterCounts = [];
    private readonly HashSet<int> flowTurnUnsupported = [];
    private FlowTurnLayout? flowTurnLayout;
    private FlowTurnGroup? flowTurnWindow;
    private long flowTurnFrameHits;

    private FlowTurnLayout? CurrentFlowTurnLayout() => !Scrolls && !webFindOpen && !TextSelectionActive && CurrentTurnLayout() is { } layout
        ? new(layout, bookPageIndex) : null;
    private bool IsFlowChapter(int chapter) => Document?.PresentationAt(chapter).Layout == EpubLayout.Reflowable;
    private FlowTurnGroup VisibleFlowGroup => new(FirstLeaf, secondLeaf);

    private void ClearFlowTurnFrames()
    {
        if (flowTurnLayout is not null) turnFramePrefetchWork.Cancel();
        flowTurnLayout = null;
        flowTurnWindow = null;
        foreach (var leaf in flowTurnLeaves.Values) leaf.Dispose();
        flowTurnLeaves.Clear();
        flowTurnChapterCounts.Clear();
        flowTurnUnsupported.Clear();
    }

    private void ScheduleFlowTurnFrames(EpubResourceServer currentServer, int direction)
    {
        if (!OperatingSystem.IsWindows() || !usePreparedTurnFrames || !TurnAnimationEnabled || !Interaction.CanNavigate
            || ResourceBudget.Shared.UnderPressure || CurrentFlowTurnLayout() is not { } layout) return;
        var group = VisibleFlowGroup;
        if (flowTurnLayout != layout) ClearFlowTurnFrames();
        if (flowTurnWindow == group) return;
        foreach (var stale in flowTurnChapterCounts.Keys.Where(chapter => Math.Abs(chapter - group.First.Chapter) > 3).ToArray())
            flowTurnChapterCounts.Remove(stale);
        flowTurnUnsupported.RemoveWhere(chapter => Math.Abs(chapter - group.First.Chapter) > 3);
        flowTurnLayout = layout;
        flowTurnWindow = group;
        _ = turnFramePrefetchWork.Replace(token => WarmFlowTurnFramesAsync(layout, group, currentServer, direction, token));
    }

    private bool FlowTurnCanPublish(FlowTurnLayout layout) => flowTurnLayout == layout && CurrentFlowTurnLayout() == layout
        && !ResourceBudget.Shared.UnderPressure;

    private int? PreparedFlowCount(int chapter) => flowTurnChapterCounts.TryGetValue(chapter, out var count)
        && flowTurnLayout is { } layout && FlowTurnCanPublish(layout) && count.Anchor == chapterAnchors.GetValueOrDefault(chapter)
        ? count.Pages : null;

    private FlowTurnLeafKey FlowLeafKey(FlowTurnGroup group, bool peer)
    {
        var onRight = PrimaryOnRightAt(group.First);
        return new(peer ? group.Second!.Value : group.First, group.Second is not null && onRight == peer);
    }

    private async Task WarmFlowTurnFramesAsync(FlowTurnLayout layout, FlowTurnGroup current, EpubResourceServer currentServer,
        int direction, CancellationToken token)
    {
        EpubResourceServer? origin = null;
        TurnFrameHost? host = null;
        try
        {
            await Task.Delay(350, token);
            if (!CanWarm()) return;
            using var priority = ContentWorkScheduler.Use(ContentWorkPriority.Prefetch);
            var loadedChapter = -1;
            int? loadedCount = null;

            async Task<int?> LoadChapter(int chapter)
            {
                token.ThrowIfCancellationRequested();
                if (!CanWarm() || flowTurnUnsupported.Contains(chapter) || !IsFlowChapter(chapter)) return null;
                if (chapter == loadedChapter) return loadedCount;
                loadedChapter = -1;
                host ??= new TurnFrameHost(LeafSizeAt(chapter));
                if (host.Scale != layout.View.Scale) return null;
                origin ??= new EpubResourceServer(layout.View.Document, ContentWorkPriority.Prefetch, currentServer.ComicPrefetch);
                var web = host.Web;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                if (!await host.NavigateAsync(origin.Url(layout.View.Document.Spine[chapter]), LeafSizeAt(chapter), token)
                    || await web.InvokeReadingScript("document.documentElement.getAttribute('data-lazycat-rendered')", token) != "ready") return null;
                var loadedAt = watch.ElapsedMilliseconds;
                await WaitViewportAsync(web, chapter, token);
                await web.InvokeReadingScript(CommonReadingBridge + ";" + PaginationScript, token);
                await ConfigurePaginationAsync(web, token);
                await ApplyAppearanceAsync(web, false, token:token);
                var anchor = chapterAnchors.GetValueOrDefault(chapter);
                var restore = anchor is null ? "" : "window.__lazycatPages.restoreStart(" + PointJson(anchor) + ");";
                await web.InvokeReadingScript("window.__lazycatPages.initial(false);" + restore
                    + "document.documentElement.setAttribute('data-lazycat-visible','true');true", token);
                var settled = false;
                for (var attempt = 0; attempt < 60 && CanWarm(); attempt++)
                {
                    if (await web.InvokeReadingScript("window.__lazycatPages.state().settled", token) == "true") { settled = true; break; }
                    await Task.Delay(25, token);
                }
                if (!settled) return null;
                var pages = await web.InvokeReadingScript("window.__lazycatPages.layout().count", token);
                if (!int.TryParse(pages, out var count) || count < 1 || await ReadFlowTurnSignatureAsync(web, token) is null)
                {
                    token.ThrowIfCancellationRequested();
                    if (CanWarm()) flowTurnUnsupported.Add(chapter);
                    return null;
                }
                if (!CanWarm() || !SourceMatches(layout.View.Document) || anchor != chapterAnchors.GetValueOrDefault(chapter)) return null;
                loadedChapter = chapter;
                loadedCount = count;
                flowTurnChapterCounts[chapter] = new(count, anchor);
                System.Diagnostics.Trace.WriteLine($"EPUB flow prefetch chapter={chapter} document={loadedAt}ms layout={watch.ElapsedMilliseconds-loadedAt}ms pages={count}");
                return count;
            }

            async Task<int?> Count(int chapter) => KnownChapterPageCount(chapter) ?? await LoadChapter(chapter);
            var next = await FlowNeighborAsync(current, direction, Count);
            var prior = await FlowNeighborAsync(current, -direction, Count);
            var groups = new List<FlowTurnGroup>(3) { current };
            if (next is { } forward) groups.Add(forward);
            if (prior is { } backward) groups.Add(backward);
            var keys = groups.Where(EligibleGroup).SelectMany(group => group.Second is null
                ? new[] { FlowLeafKey(group, false) } : new[] { FlowLeafKey(group, false), FlowLeafKey(group, true) }).Distinct().ToArray();
            if (!CanWarm() || keys.Length > ReadingPrefetchWindow.MaximumPages) return;

            foreach (var stale in flowTurnLeaves.Keys.Where(key => !keys.Contains(key)).ToArray())
            { flowTurnLeaves[stale].Dispose(); flowTurnLeaves.Remove(stale); }
            foreach (var key in keys)
            {
                token.ThrowIfCancellationRequested();
                if (!CanWarm()) break;
                var location = key.Location;
                var anchor = chapterAnchors.GetValueOrDefault(location.Chapter);
                if (flowTurnLeaves.TryGetValue(key, out var old))
                {
                    if (FlowLeafIsCurrent(key, old.Identity)) continue;
                    flowTurnLeaves.Remove(key);
                    old.Dispose();
                }
                if (await LoadChapter(location.Chapter) is not { } count || location.Page >= count
                    || KnownChapterPageCount(location.Chapter) is { } known && known != count) continue;
                var web = host!.Web;
                var paper = await ReadPaperColorAsync(web, token);
                await web.InvokeReadingScript($"window.__lazycatPages.show({location.Page});true", token);
                var paperNumber = PaperNumberPayload(location, key.Left, paper);
                await ApplyPaperNumberAsync(web, paperNumber, token);
                if (!await WaitForFlowPaintAsync(web, token)) continue;
                var revision = await web.InvokeReadingScript("window.__lazycatFrameRevision.read(false)", token);
                var signature = await ReadFlowTurnSignatureAsync(web, token);
                if (signature is null) continue;
                var spread = PaperSizeAt(location.Chapter);
                var scale = Math.Min(2, 2040 / Math.Max(spread.Width, spread.Height));
                ResourceLease<WebPageSnapshot>? frame = await WindowsWebPageSnapshot.CaptureTurnLeafAsync(web, token, scale, false);
                try
                {
                    if (!CanWarm() || token.IsCancellationRequested || !SourceMatches(layout.View.Document)) return;
                    if (await web.InvokeReadingScript("window.__lazycatFrameRevision.read(false)", token) != revision) continue;
                    token.ThrowIfCancellationRequested();
                    if (!CanWarm()) return;
                    var identity = new FlowTurnIdentity(signature, paper, paperNumber, count, anchor);
                    if (!FlowLeafIsCurrent(key, identity)) continue;
                    if (flowTurnLeaves.Count + RetainedTurnPages >= ReadingPrefetchWindow.MaximumPages) ClearRetainedTurnFrame();
                    flowTurnLeaves.Add(key, new(frame, identity, LeafSizeAt(location.Chapter)));
                    frame = null;
                    System.Diagnostics.Trace.WriteLine($"EPUB flow frame prefetched chapter={location.Chapter} page={location.Page}");
                }
                finally { frame?.Dispose(); }
            }

            bool EligibleGroup(FlowTurnGroup group) => IsFlowChapter(group.First.Chapter)
                && (group.Second is { } peer ? IsFlowChapter(peer.Chapter) : SlotsAt(group.First.Chapter) == 1);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine("EPUB flow frame prefetch: " + error.Message); }
        finally
        {
            try { host?.Dispose(); }
            finally { origin?.Dispose(); }
        }

        bool CanWarm() => Interaction.CanNavigate && VisibleFlowGroup == current && FlowTurnCanPublish(layout);
    }

    // Use the same next-page, previous-page and pairing rules as foreground turns,
    // but allow the isolated loader to count an adjacent chapter without moving the reader.
    private async Task<FlowTurnGroup?> FlowNeighborAsync(FlowTurnGroup current, int direction, Func<int, Task<int?>> count)
    {
        async Task<LeafLocation?> Before(LeafLocation page) => page.Page > 0 ? page with { Page = page.Page - 1 }
            : page.Chapter > 0 && await count(page.Chapter - 1) is { } pages ? new(page.Chapter - 1, pages - 1) : null;
        if (direction < 0)
        {
            if (await Before(current.First) is not { } last) return null;
            if (SlotsAt(last.Chapter) == 1) return new(last, null);
            return await Before(last) is { } prior && CanPair(prior, last) ? new(prior, last) : null;
        }
        var tail = current.Second ?? current.First;
        if (await count(tail.Chapter) is not { } tailCount || NextLocation(tail, tailCount) is not { } first) return null;
        if (SlotsAt(first.Chapter) == 1) return new(first, null);
        return await count(first.Chapter) is { } pagesAtFirst && NextLocation(first, pagesAtFirst) is { } second && CanPair(first, second)
            ? new(first, second) : null;
    }

    private static bool SourceMatches(EpubDocument document) => SourceVersion.Capture(document.Path)
        == new SourceVersion(true, document.SourceLength, document.SourceModifiedUtc);

    private static Task<string?> ReadFlowTurnSignatureAsync(NativeWebView web, CancellationToken token) => web.InvokeReadingScript(
        FrameRevisionScript + ";" + FlowTurnSignatureScript, token);

    private static async Task<bool> WaitForFlowPaintAsync(NativeWebView web, CancellationToken token)
    {
        await web.InvokeReadingScript("window.__lazycatFlowPaint=false;requestAnimationFrame(()=>requestAnimationFrame(()=>window.__lazycatFlowPaint=true));true", token);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (await web.InvokeReadingScript("window.__lazycatFlowPaint", token) == "true") return true;
            await Task.Delay(20, token);
        }
        return false;
    }

    private bool FlowLeafIsCurrent(FlowTurnLeafKey key, FlowTurnIdentity identity)
    {
        var chapter = key.Location.Chapter;
        return identity.Anchor == chapterAnchors.GetValueOrDefault(chapter)
            && (KnownChapterPageCount(chapter) is not { } count || identity.ChapterPages == count)
            && identity.PaperNumber == PaperNumberPayload(key.Location, key.Left, identity.Paper);
    }

    private (ResourceLease<WebPageTurnFrame>? Frame, PreparedFlowTurn? Target) BorrowFlowTurnFrame(FlowTurnGroup group)
    {
        if (flowTurnLayout is not { } layout || !FlowTurnCanPublish(layout) || !SourceMatches(layout.View.Document)) return default;
        var chapter = group.First.Chapter;
        var size = pageSurface.Bounds.Size;
        var paired = group.Second is not null;
        if (DisplayPages != (paired ? 2 : 1) || size != PaperSizeAt(chapter)) return default;
        var viewport = LeafSizeAt(chapter);
        PreparedTurnLeaf<FlowTurnIdentity>? Find(bool peer)
        {
            var key = FlowLeafKey(group, peer);
            return flowTurnLeaves.TryGetValue(key, out var cached) && cached.Viewport == viewport
                && FlowLeafIsCurrent(key, cached.Identity) ? cached : null;
        }
        if (Find(false) is not { } primary) return default;
        var companion = paired ? Find(true) : null;
        if (paired && companion is null) return default;
        var borrowed = new List<(IImage Image, Rect Bounds, IDisposable Owner)>(DisplayPages);
        try
        {
            var onRight = PrimaryOnRightAt(group.First);
            borrowed.Add((primary.Image, TurnLeafBounds(size, paired, onRight), primary.Borrow()));
            if (companion is not null) borrowed.Add((companion.Image, TurnLeafBounds(size, true, !onRight), companion.Borrow()));
            var frame = WebPageTurnFrame.WrapWindowsLeaves(size, primary.Identity.Paper, SnapshotGutter(size), borrowed);
            borrowed.Clear();
            return (frame, new(layout, group, primary.Identity, companion?.Identity));
        }
        catch (ResourceLimitException) { return default; }
        finally { foreach (var leaf in borrowed) leaf.Owner.Dispose(); }
    }

    private (ResourceLease<WebPageTurnFrame>? Frame, PreparedFlowTurn? Target) BorrowPreparedFlowTarget(LeafLocation first)
    {
        if (flowTurnLeaves.Count == 0) return default;
        if (SlotsAt(first.Chapter) == 1) return BorrowFlowTurnFrame(new(first, null));
        if (forcedSolo || KnownChapterPageCount(first.Chapter) is not { } count
            || NextLocation(first, count) is not { } second || !CanPair(first, second)) return default;
        return BorrowFlowTurnFrame(new(first, second));
    }

    private async Task<bool> MatchesFlowTurnAsync(PreparedFlowTurn target, CancellationToken token)
    {
        bool MatchesLayout() => VisibleFlowGroup == target.Group && CurrentFlowTurnLayout() == target.Layout;
        async Task<bool> MatchesLeaf(NativeWebView web, FlowTurnIdentity expected)
        {
            var value = await ReadFlowTurnSignatureAsync(web, token);
            if (value == expected.Signature) return true;
            if (value is not null)
            {
                using var actual = JsonDocument.Parse(value);
                using var saved = JsonDocument.Parse(expected.Signature);
                var fields = actual.RootElement.EnumerateArray().Zip(saved.RootElement.EnumerateArray()).Select((pair, index) =>
                    pair.First.GetRawText() == pair.Second.GetRawText() ? -1 : index).Where(index => index >= 0);
                System.Diagnostics.Trace.WriteLine("EPUB flow frame changed fields=" + string.Join(',', fields));
            }
            return false;
        }
        if (!MatchesLayout() || engine is not { } primary)
        {
            System.Diagnostics.Trace.WriteLine($"EPUB flow frame changed group={VisibleFlowGroup != target.Group} layout={CurrentFlowTurnLayout() != target.Layout}");
            return false;
        }
        try
        {
            await RefreshPaperNumbersAsync().WaitAsync(token);
            if (!MatchesLayout() || !await MatchesLeaf(primary.Value, target.Primary) || !MatchesLayout()) return false;
            return target.Companion is null || peerEngine is { } peer
                && await MatchesLeaf(peer.Value, target.Companion) && MatchesLayout();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            System.Diagnostics.Trace.WriteLine("EPUB flow frame verification: " + error.Message);
            return false;
        }
    }

    private async Task<ResourceLease<WebPageTurnFrame>?> BorrowVisibleFlowTurnFrameAsync(CancellationToken token)
    {
        var (frame, target) = BorrowFlowTurnFrame(VisibleFlowGroup);
        if (frame is null || target is null) return null;
        try
        {
            if (!await MatchesFlowTurnAsync(target, token)) return null;
            flowTurnFrameHits++;
            var result = frame;
            frame = null;
            return result;
        }
        finally { frame?.Dispose(); }
    }

    private const string FlowTurnSignatureScript = """
        (()=>{
          if(window.__lazycatFrameRevision.read(null)==='-1'||getSelection()?.isCollapsed===false||!window.__lazycatPages.ready())return null;
          const s=window.__lazycatPages.state(),n=document.querySelector('[data-lazycat-page-number]');
          if(!s.settled||s.image)return null;
          const fonts=Array.from(document.fonts||[],f=>f.status);
          if(fonts.includes('error'))return null;
          const content=(document.body?.outerHTML||'')+Array.from(document.querySelectorAll('style:not(#lazycat-reader-pointer)'),e=>e.textContent).join('\n');
          if(content.length>524288)return null;
          let a=2166136261,b=5381;
          for(let i=0;i<content.length;i++){const c=content.charCodeAt(i);a=Math.imul(a^c,16777619);b=Math.imul(b,33)^c}
          return JSON.stringify([s.index,s.count,s.key,s.width,s.height,s.leading,s.anchor,scrollX,scrollY,
            a,b,location.hash,window.__lazycat.paperColor(),n?.textContent,n?.getAttribute('style'),fonts]);
        })()
        """;
}
