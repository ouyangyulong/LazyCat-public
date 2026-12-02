using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private readonly LatestWorkQueue turnFramePrefetchWork = new();
    private readonly Dictionary<int, PreparedTurnLeaf<FixedArtwork>> fixedTurnLeaves = new();
    private readonly HashSet<int> fixedTurnUnsupported = [];
    private PreparedTurnLayout? fixedTurnLayout;
    private int[] fixedTurnWindow = [];
    private long fixedTurnFrameHits;

    private sealed record PreparedTurnLayout(EpubDocument Document, string Layout, TextAppearanceSettings Appearance, bool Dark, double Scale);
    private sealed record FixedArtwork(string Path,string Pixels);
    private sealed record PreparedFixedTurn(PreparedTurnLayout Layout, LeafLocation First, LeafLocation? Second,
        FixedArtwork Primary, FixedArtwork? Companion);

    // The cached owner and any active animation have independent references.
    // Only the last release returns the bitmap and its reservation.
    private sealed class PreparedTurnLeaf<T>(ResourceLease<WebPageSnapshot> frame, T identity, Size viewport) : IDisposable
    {
        private int references = 1;
        public IImage Image => frame.Value.Image;
        public T Identity { get; } = identity;
        public Size Viewport { get; } = viewport;
        public IDisposable Borrow() { references++; return new Reference(this); }
        public void Dispose() { if (--references == 0) frame.Dispose(); }

        private sealed class Reference(PreparedTurnLeaf<T> leaf) : IDisposable
        {
            private PreparedTurnLeaf<T>? owner = leaf;
            public void Dispose() { var old = owner; owner = null; old?.Dispose(); }
        }
    }

    private PreparedTurnLayout? CurrentTurnLayout() => Document is { } document && TopLevel.GetTopLevel(this) is { } top
        ? new(document, LayoutKey, Appearance, DarkPaper, top.RenderScaling) : null;

    private void ClearFixedTurnFrames()
    {
        if (fixedTurnLayout is not null) turnFramePrefetchWork.Cancel();
        fixedTurnLayout = null;
        fixedTurnWindow = [];
        foreach (var leaf in fixedTurnLeaves.Values) leaf.Dispose();
        fixedTurnLeaves.Clear();
        fixedTurnUnsupported.Clear();
    }

    private void PauseTurnFramePrefetch()
    {
        turnFramePrefetchWork.Cancel();
        fixedTurnWindow = [];
        flowTurnWindow = null;
    }

    private void ScheduleFixedTurnFrames(EpubResourceServer currentServer, int[] indices, int visible)
    {
        if (!usePreparedTurnFrames || !OperatingSystem.IsWindows() || !TurnAnimationEnabled
            || !Interaction.CanNavigate || ResourceBudget.Shared.UnderPressure || CurrentTurnLayout() is not { } layout) return;

        if (fixedTurnLayout != layout) ClearFixedTurnFrames();
        fixedTurnUnsupported.RemoveWhere(chapter => !indices.Contains(chapter));
        foreach (var chapter in fixedTurnLeaves.Keys.Where(chapter => !indices.Contains(chapter)).ToArray())
        {
            fixedTurnLeaves[chapter].Dispose();
            fixedTurnLeaves.Remove(chapter);
        }
        if (fixedTurnLayout == layout && fixedTurnWindow.SequenceEqual(indices)) return;
        fixedTurnLayout = layout;
        fixedTurnWindow = indices;
        var missing = indices.Skip(visible).Concat(indices.Take(visible))
            .Where(chapter => !fixedTurnLeaves.ContainsKey(chapter)&&!fixedTurnUnsupported.Contains(chapter)).ToArray();
        if (missing.Length == 0) return;
        _ = turnFramePrefetchWork.Replace(token => WarmFixedTurnFramesAsync(layout, currentServer, missing, token));
    }

    private async Task WarmFixedTurnFramesAsync(PreparedTurnLayout layout, EpubResourceServer currentServer, int[] chapters, CancellationToken token)
    {
        try
        {
            await Task.Delay(350, token);
            if (!Interaction.CanNavigate || CurrentTurnLayout() != layout || ResourceBudget.Shared.UnderPressure) return;
            using var priority = ContentWorkScheduler.Use(ContentWorkPriority.Prefetch);
            // Reuse the encoded resource cache, with a separate low-priority
            // loopback listener so browser requests do not use reading priority.
            using var warmServer = new EpubResourceServer(layout.Document,ContentWorkPriority.Prefetch,currentServer.ComicPrefetch);
            using var host = new TurnFrameHost(LeafSizeAt(chapters[0]));
            var web = host.Web;

            foreach (var chapter in chapters)
            {
                token.ThrowIfCancellationRequested();
                if (!Interaction.CanNavigate || CurrentTurnLayout() != layout || fixedTurnLayout != layout
                    || host.Scale != layout.Scale || ResourceBudget.Shared.UnderPressure) break;
                var size = LeafSizeAt(chapter);
                if (!await host.NavigateAsync(warmServer.Url(layout.Document.Spine[chapter]), size, token)) continue;
                await WaitViewportAsync(web,chapter,token);
                await web.InvokeReadingScript(CommonReadingBridge+";"+PaginationScript,token);
                await ConfigurePaginationAsync(web,token);
                await ApplyAppearanceAsync(web,false,token:token);
                await web.InvokeReadingScript("window.__lazycatPages.layout();true",token);
                await WaitForComicImagesAsync(web,token);
                await web.InvokeReadingScript("document.documentElement.setAttribute('data-lazycat-visible','true');true",token);
                var artwork = await IdentifyFixedArtworkAsync(web,warmServer,token);
                if (artwork is null || !await IsStaticFixedRasterAsync(layout.Document,warmServer,artwork.Path,token))
                {
                    token.ThrowIfCancellationRequested();
                    if(fixedTurnLayout==layout)fixedTurnUnsupported.Add(chapter);
                    continue;
                }
                var spread = PaperSizeAt(chapter);
                var scale = Math.Min(2,2040/Math.Max(spread.Width,spread.Height));
                var frame = await WindowsWebPageSnapshot.CaptureTurnLeafAsync(web,token,scale,true);
                if (token.IsCancellationRequested || fixedTurnLayout != layout || CurrentTurnLayout() != layout || ResourceBudget.Shared.UnderPressure
                    || SourceVersion.Capture(layout.Document.Path) != new SourceVersion(true,layout.Document.SourceLength,layout.Document.SourceModifiedUtc))
                { frame.Dispose(); return; }
                if (fixedTurnLeaves.Remove(chapter,out var old)) old.Dispose();
                fixedTurnLeaves.Add(chapter,new(frame,artwork,size));
                System.Diagnostics.Trace.WriteLine($"EPUB fixed frame prefetched chapter={chapter}");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine("EPUB fixed frame prefetch: "+error.Message); }
    }

    private static async Task<FixedArtwork?> IdentifyFixedArtworkAsync(NativeWebView web,EpubResourceServer origin,CancellationToken token)
    {
        var json=await web.InvokeReadingScript(FixedArtworkIdentity,token);
        if (json is null) return null;
        using var identity = JsonDocument.Parse(json);
        if (!Uri.TryCreate(identity.RootElement[0].GetString(),UriKind.Absolute,out var uri)
            || origin.BookPath(uri) is not { } path) return null;
        return new(path,identity.RootElement[1].GetRawText());
    }

    private static async Task<bool> IsStaticFixedRasterAsync(EpubDocument document,EpubResourceServer origin,string path,CancellationToken token)
    {
        var type = EpubResourceServer.ResourceTypeFor(document,path);
        if (type is not ("image/jpeg" or "image/jpg" or "image/png")) return false;
        using var raw = origin.ComicPrefetch.Borrow(path);
        using var loaded = raw is null ? await document.ReadWebResourceAsync(path,token).ConfigureAwait(false) : null;
        var bytes = raw?.Bytes ?? loaded!.Value;
        if (type is "image/jpeg" or "image/jpg") return bytes.Length>=3&&bytes[0]==255&&bytes[1]==216&&bytes[2]==255;
        using var stream = new MemoryStream(bytes,writable:false);
        return bytes.Length>=8&&bytes[0]==137&&bytes.AsSpan(1,7).SequenceEqual("PNG\r\n\x1A\n"u8)
            &&!ApngAnimationDecoder.IsAnimated(stream,token);
    }

    private async Task<ResourceLease<WebPageTurnFrame>?> BorrowFixedTurnFrameAsync(CancellationToken token)
    {
        if (fixedTurnLeaves.Count==0 || server is not { } origin || fixedTurnLayout is not { } layout || CurrentTurnLayout()!=layout
            || ResourceBudget.Shared.UnderPressure || PageIndex!=0) return null;
        var first=FirstLeaf;var second=secondLeaf;
        var borrowed=new List<(IImage Image,Rect Bounds,IDisposable Owner)>();
        try
        {
            var leaves=VisibleLeaves();
            if (leaves.Count!=(second is null?1:2)) return null;
            foreach (var leaf in leaves)
            {
                var position=leaf.Web==engine?.Value?first:second;
                if (position is not { Page:0 } location || !fixedTurnLeaves.TryGetValue(location.Chapter,out var cached)) return null;
                if (await IdentifyFixedArtworkAsync(leaf.Web,origin,token)!=cached.Identity
                    || fixedTurnLayout!=layout || CurrentTurnLayout()!=layout || FirstLeaf!=first || secondLeaf!=second
                    || !fixedTurnLeaves.TryGetValue(location.Chapter,out var current) || !ReferenceEquals(cached,current)) return null;
                borrowed.Add((cached.Image,leaf.Bounds,cached.Borrow()));
            }
            var size=pageSurface.Bounds.Size;
            var frame=WebPageTurnFrame.WrapWindowsLeaves(size,PaperColor,SnapshotGutter(size),borrowed);
            borrowed.Clear();
            fixedTurnFrameHits++;
            System.Diagnostics.Trace.WriteLine($"EPUB fixed frame hit chapter={first.Chapter}");
            return frame;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine("EPUB fixed frame reuse: "+error.Message); return null; }
        finally { foreach(var leaf in borrowed)leaf.Owner.Dispose(); }
    }

    private (ResourceLease<WebPageTurnFrame>? Frame, PreparedFixedTurn? Target) BorrowPreparedFixedTurn(LeafLocation first)
    {
        if (fixedTurnLayout is not { } layout || CurrentTurnLayout() != layout || ResourceBudget.Shared.UnderPressure
            || first.Page != 0 || layout.Document.PresentationAt(first.Chapter).Layout != EpubLayout.PrePaginated
            || !fixedTurnLeaves.TryGetValue(first.Chapter, out var primary)) return default;

        var size = pageSurface.Bounds.Size;
        var slots = SlotsAt(first.Chapter);
        var viewport = LeafSizeAt(first.Chapter);
        if (slots != DisplayPages || size != PaperSizeAt(first.Chapter) || primary.Viewport != viewport) return default;

        LeafLocation? second = null;
        PreparedTurnLeaf<FixedArtwork>? companion = null;
        if (slots == 2)
        {
            // Leave authored spreads with an empty slot to the live preparation path.
            if (secondLeaf is null || forcedSolo || NextLocation(first, 1) is not { } next || !CanPair(first, next)
                || layout.Document.PresentationAt(next.Chapter).Layout != EpubLayout.PrePaginated
                || !fixedTurnLeaves.TryGetValue(next.Chapter, out companion) || companion.Viewport != viewport) return default;
            second = next;
        }

        var borrowed = new List<(IImage Image, Rect Bounds, IDisposable Owner)>(slots);
        try
        {
            var onRight = PrimaryOnRightAt(first);
            borrowed.Add((primary.Image, TurnLeafBounds(size, slots == 2, onRight), primary.Borrow()));
            if (companion is not null)
                borrowed.Add((companion.Image, TurnLeafBounds(size, true, !onRight), companion.Borrow()));
            var frame = WebPageTurnFrame.WrapWindowsLeaves(size, PaperColor, SnapshotGutter(size), borrowed);
            borrowed.Clear();
            fixedTurnFrameHits++;
            return (frame, new(layout, first, second, primary.Identity, companion?.Identity));
        }
        catch (ResourceLimitException) { return default; }
        finally { foreach (var leaf in borrowed) leaf.Owner.Dispose(); }
    }

    private async Task<bool> MatchesPreparedFixedTurnAsync(PreparedFixedTurn target, CancellationToken token)
    {
        bool MatchesLayout() => FirstLeaf == target.First && secondLeaf == target.Second && CurrentTurnLayout() == target.Layout;
        if (!MatchesLayout() || server is not { } origin || engine is not { } primary) return false;
        try
        {
            if (await IdentifyFixedArtworkAsync(primary.Value, origin, token) != target.Primary || !MatchesLayout()) return false;
            return target.Companion is null || peerEngine is { } peer
                && await IdentifyFixedArtworkAsync(peer.Value, origin, token) == target.Companion && MatchesLayout();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            System.Diagnostics.Trace.WriteLine("EPUB prepared target verification: " + error.Message);
            return false;
        }
    }

    private const string FixedArtworkIdentity="""
        (()=>{
          if(!window.__lazycatImages?.fixedArtwork||!window.__lazycatPages?.ready()
            ||document.querySelector('a[href],button,input,canvas,video,animate,animateTransform,animateMotion,set')
            ||document.getAnimations().length)return null;
          const art=[...document.querySelectorAll('img,svg image')];if(art.length!==1)return null;
          const image=art[0],url=image.currentSrc||image.src||image.href?.baseVal;
          if(!url||(image.localName==='img'&&!image.naturalWidth))return null;
          const box=image.getBoundingClientRect(),style=getComputedStyle(image);
          return JSON.stringify([new URL(url,location.href).href,[innerWidth,innerHeight,
            ...[box.x,box.y,box.width,box.height].map(n=>Math.round(n*100)),window.__lazycat.paperColor(),
            style.opacity,style.filter,style.transform,style.objectFit,style.objectPosition]]);
        })()
        """;
}
