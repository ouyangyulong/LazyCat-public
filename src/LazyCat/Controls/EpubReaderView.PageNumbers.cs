using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private readonly LatestOperationScope pageCounting=new();
    private readonly ResourceLoadGate counterGate=new(1);
    private readonly Dictionary<int,EpubReadingPosition> chapterAnchors=[];
    private EpubPageIndex? bookPageIndex;
    private readonly Dictionary<Guid,EpubReadingPosition> bookmarkPositions=[];
    private int bookmarkReferencesRevision;
    private static string BookmarkKey(Guid id)=>"@bookmark/"+id;
    public int? PageNumberForBookmark(Guid id)=>Continuous ? null : bookPageIndex?.PageForTarget(BookmarkKey(id));
    internal double? BookmarkPercentAt(int? page) => pageCountKey == LayoutKey && TotalPages is > 0 and var count
        && page is > 0 and var number && number <= count ? (number - 1) * 100d / count : null;
    public void SetBookmarkPositions(IEnumerable<(Guid Id,EpubReadingPosition Position)> positions,Guid? captured=null)
    {
        var next=positions.ToDictionary(p=>p.Id,p=>p.Position);
        var changed=next.Count!=bookmarkPositions.Count||next.Any(p=>!bookmarkPositions.TryGetValue(p.Key,out var old)||old!=p.Value);
        if(!changed)return;
        foreach(var id in bookmarkPositions.Keys.Where(id=>!next.ContainsKey(id)).ToArray())bookPageIndex?.RemoveTarget(BookmarkKey(id));
        bookmarkReferencesRevision++;bookmarkPositions.Clear();foreach(var p in next)bookmarkPositions[p.Key]=p.Value;
        if (Continuous)
        {
            if (next.Keys.Any(id => bookPageIndex?.HasTarget(BookmarkKey(id)) != true)) ClearBookPageNumbers();
            _ = RefreshContinuousBookmarksAsync();
            return;
        }
        if(captured is { } capturedId&&bookPageIndex is { } index)index.SetTarget(BookmarkKey(capturedId),ChapterIndex,PageIndex);
        if(next.Count==0||next.Keys.All(id=>bookPageIndex?.HasTarget(BookmarkKey(id))==true))return;
        if(Document is not { } document||!ready)return;
        InvalidateBookPageNumbers();pageCountKey=LayoutKey;IsCountingBookPages=true;
        countedWithScrollPages=ScrollPages;
        _=CountBookPagesAsync(document,pageCountKey,pageCounting.Begin());ViewChanged?.Invoke();
    }
    private sealed record PageReference(string Key,int Chapter,string? Fragment,EpubReadingPosition? Point);
    private long ReferenceMeasureBytes(EpubDocument document)=>checked(1024L
        +EpubDocument.NavigationNodes(document.Navigation).Sum(c=>256L+c.Target.Length*4L)
        +document.PageList.Sum(p=>256L+p.Target.Length*4L+(p.SourcePageLabel?.Length??0)*8L)
        +bookmarkPositions.Values.Sum(p=>384L+p.ChapterPath.Length*4L+(p.DomPath?.Length??0)*4L));
    private PageReference[] ReferenceRequests(EpubDocument document)=>EpubDocument.NavigationNodes(document.Navigation)
        .Where(c=>document.IndexOf(c.Target)>=0).Select(c=>new PageReference(c.Target,document.IndexOf(c.Target),c.Target.Contains('#')?c.Target[c.Target.IndexOf('#')..]:null,null))
        .Concat(bookmarkPositions.Where(p=>document.IndexOf(p.Value.ChapterPath)>=0).Select(p=>new PageReference(BookmarkKey(p.Key),document.IndexOf(p.Value.ChapterPath),null,p.Value)))
        .DistinctBy(r=>r.Key).ToArray();
    private string? pageCountKey;
    private bool countedWithScrollPages;
    private int viewportWidth,viewportHeight;
    private bool chapterSettled;
    private readonly ReadingPresentation<ReadingPageNumbers> pagePresentation=new();
    public ReadingPageNumbers DisplayPageNumbers=>pagePresentation.Current(new(CurrentBookPage,LastVisibleBookPage,TotalPages));
    private (LeafLocation First, bool Solo)? directTurnTarget;
    private bool directTurnTargetUnknown;
    private int projectedTurnSteps, resolvedTurnSteps;
    internal event Action? TurnTargetChanged;

    private LeafLocation? DirectTurnLast(LeafLocation first, bool solo)
    {
        var count = KnownChapterPageCount(first.Chapter);
        return !solo && count is { } pages && NextLocation(first, pages) is { } second && CanPair(first, second)
            ? second : null;
    }

    internal ReadingPageNumbers NavigationPageNumbers
    {
        get
        {
            if (directTurnTarget is not { } target || bookPageIndex is not { } index) return DisplayPageNumbers;
            var first = index.PageAt(target.First.Chapter, target.First.Page) + 1;
            var last = DirectTurnLast(target.First, target.Solo);
            return new(first, last is { } tail ? index.PageAt(tail.Chapter, tail.Page) + 1 : first, index.Count);
        }
    }

    internal string? PendingChapterPageFooter
    {
        get
        {
            if (directTurnTarget is not { } target || bookPageIndex?.PageAt(target.First.Chapter,target.First.Page) is not null) return null;
            var last = DirectTurnLast(target.First, target.Solo);
            var first = target.First.Page + 1;
            var suffix = last is { } tail && tail.Chapter == target.First.Chapter ? $"–{tail.Page + 1}" : "";
            return $"第 {target.First.Chapter + 1} 章 · 页码：{first}{suffix}";
        }
    }

    private void TrackDirectTurnTarget(int direction)
    {
        if (directTurnTargetUnknown) return;
        if (!ready) { MarkDirectTurnTargetUnknown(); return; }
        var known = directTurnTarget;
        var first = known?.First ?? FirstLeaf;
        LeafLocation? next;
        var solo = false;
        if (direction > 0)
        {
            var lastVisible = secondLeaf ?? (!peerTransition.IsCompleted ? DirectTurnLast(first, forcedSolo) : null);
            var tail = (known is { } target ? DirectTurnLast(target.First, target.Solo) : lastVisible) ?? first;
            if (KnownChapterPageCount(tail.Chapter) is not { } count)
            {
                MarkDirectTurnTargetUnknown();
                return;
            }
            next = NextLocation(tail, count);
        }
        else
        {
            bool TryBefore(LeafLocation leaf, out LeafLocation? previous)
            {
                previous = leaf.Page > 0 ? leaf with { Page = leaf.Page - 1 } : null;
                if (previous is not null || leaf.Chapter == 0) return true;
                if (KnownChapterPageCount(leaf.Chapter - 1) is not { } count) return false;
                previous = new(leaf.Chapter - 1, count - 1);
                return true;
            }
            if (!TryBefore(first, out next))
            {
                MarkDirectTurnTargetUnknown();
                return;
            }
            if (next is { } last)
            {
                LeafLocation? prior = null;
                if (SlotsAt(last.Chapter) == 2 && !TryBefore(last, out prior))
                {
                    MarkDirectTurnTargetUnknown();
                    return;
                }
                solo = prior is not { } lead || !CanPair(lead, last);
                if (!solo) next = prior;
            }
        }
        if (next is not { } location) return;
        projectedTurnSteps++;
        PublishTurnTarget(location, solo);
    }

    private void MarkDirectTurnTargetUnknown()
    {
        directTurnTargetUnknown = true;
    }

    private void ResolveTurnTarget(LeafLocation location, bool solo)
    {
        // Counts can be unavailable when a key arrives. Publish each real step
        // as it becomes known without replaying steps already shown on input.
        if (++resolvedTurnSteps <= projectedTurnSteps) return;
        projectedTurnSteps = resolvedTurnSteps;
        PublishTurnTarget(location, solo);
    }

    private void PublishTurnTarget(LeafLocation location, bool solo)
    {
        directTurnTarget = (location, solo);
        TurnTargetChanged?.Invoke();
    }

    private void ClearDirectTurnTarget()
    {
        directTurnTarget = null;
        directTurnTargetUnknown = false;
        projectedTurnSteps = resolvedTurnSteps = 0;
    }
    public object? PageNumbersIdentity=>Continuous ? null : bookPageIndex;
    private int pageNumberStateRevision;
    public int PageNumbersRevision=>(bookPageIndex?.Revision??0)+referenceStateRevision+pageNumberStateRevision+targetStatusRevision;
    public int? PageNumberForTarget(string target)=>Continuous ? null : bookPageIndex?.PageForTarget(target);
    public bool CanNumberTarget(string target)=>Document?.IndexOf(target)>=0;
    public int? TotalPages=>sourceInvalid||Continuous?null:bookPageIndex?.Count;
    public int? CurrentBookPage=>Continuous ? null : bookPageIndex?.PageAt(ChapterIndex,PageIndex)+1;
    public int? LastVisibleBookPage=>Continuous ? null : (stripLastLeaf??secondLeaf) is { } next?bookPageIndex?.PageAt(next.Chapter,next.Page)+1:CurrentBookPage;
    public int BookPageCountProgress{get;private set;}
    public string? BookPageCountError{get;private set;}
    public bool IsCountingBookPages{get;private set;}
    private void ClearBookPageNumbers()
    {
        pendingReferenceChapters.Clear();pageNumberStateRevision++;pageCounting.Cancel();referenceUpdates.Cancel();lastReferenceMeasure=null;bookPageIndex?.Dispose();bookPageIndex=null;pageCountKey=null;
        chapterAnchors.Clear();BookPageCountProgress=0;BookPageCountError=null;IsCountingBookPages=false;
    }
    private void InvalidateBookPageNumbers()
    {
        var anchor=CapturePosition();ClearBookPageNumbers();
        if(anchor?.DomPath is not null&&Document?.IndexOf(anchor.ChapterPath)==ChapterIndex)chapterAnchors[ChapterIndex]=anchor;
    }
    private void TrackBookPages(JsonElement state)
    {
        if(sourceInvalid||Continuous)return;
        if(Document is not { } document||!state.TryGetProperty("width",out var w)||state.GetProperty("key").GetString()!=PaginationKey)return;
        viewportWidth=w.GetInt32();viewportHeight=state.GetProperty("height").GetInt32();
        chapterSettled=state.GetProperty("settled").GetBoolean();
        if(viewportWidth<100||viewportHeight<100)return;
        var key=LayoutKey;
        if(pageCountKey!=key){InvalidateBookPageNumbers();pageCountKey=key;}
        if(!ScrollPages && state.TryGetProperty("anchor",out var point)&&point.ValueKind==JsonValueKind.Object)
            chapterAnchors[ChapterIndex]=new(document.Spine[ChapterIndex],0,point.GetProperty("character").GetInt32(),point.GetProperty("offset").GetDouble(),point.GetProperty("dom").GetString());
        if(chapterSettled && bookPageIndex is { } visibleIndex)
        {
            var changed = visibleIndex.ChapterCount(ChapterIndex) != PageCount;
            if (changed) visibleIndex.Update(ChapterIndex,PageCount);
            if (!ScrollPages || changed) ScheduleReferenceRefresh();
        }
        if(bookPageIndex is not null||IsCountingBookPages||BookPageCountError is not null)return;
        IsCountingBookPages=true;countedWithScrollPages=ScrollPages;var operation=pageCounting.Begin();
        _=CountBookPagesAsync(document,key,operation);
    }
    private static string PointJson(EpubReadingPosition position)=>JsonSerializer.Serialize(new{dom=position.DomPath,character=position.CharacterOffset,offset=position.Offset});
    public Task JumpBookPageAsync(int page)=>ScheduleNavigation(async token=>
    {
        if(bookPageIndex is not { } index||Document is not { } document)return;
        var target=index.Locate(page);forcedSolo=false;
        if(target.Chapter!=ChapterIndex)await NavigateCoreAsync(target.Chapter,null,token,true);
        if (ScrollPages)
        {
            if (ReferenceEquals(Document,document)) await ShowStripPageAsync(target.Page,token,target.Chapter);
            return;
        }
        await WaitChapterSettledAsync(token);
        if(!ReferenceEquals(bookPageIndex,index)||!ReferenceEquals(Document,document)||ChapterIndex!=target.Chapter)return;
        await ShowPageAsync(target.Page,token);await RefreshPeerAsync(token);
    });
    private async Task WaitChapterSettledAsync(CancellationToken token)
    {
        if(engine is null)return;
        var web=engine.Value;
        await WaitPageReadyAsync(token,web,chapter:true);
        token.ThrowIfCancellationRequested();
        await web.InvokeReadingScript("window.__lazycatPages.layout();true");
    }

    private async Task CountBookPagesAsync(EpubDocument document,string key,LatestOperationScope.Operation operation)
    {
        ResourceLease<Window>? host=null;EpubPageIndex? result=null;
        try
        {
            using var urgency=ContentWorkScheduler.Use(ContentWorkPriority.Background);
            await Task.Delay(250,operation.Token);
            using var permit=await counterGate.EnterAsync(operation.Token);
            pageCounting.ThrowIfNotCurrent(operation);
            if(SourceVersion.Capture(document.Path)!=new SourceVersion(true,document.SourceLength,document.SourceModifiedUtc))throw new IOException("EPUB 来源已变化，请重新打开。");
            using var referenceBudget=ResourceBudget.Shared.Reserve("epub-reference-measure",ReferenceMeasureBytes(document));
            // Each pre-paginated spine item is exactly one page. Counting these
            // documents must not instantiate a second engine or fetch every comic image.
            if(Enumerable.Range(0,document.Spine.Count).All(i=>document.PresentationAt(i).Layout==EpubLayout.PrePaginated))
            {
                if(!ReferenceEquals(Document,document)||pageCountKey!=key||LayoutKey!=key)return;
                var fixedReferences=ReferenceRequests(document).ToDictionary(r=>r.Key,r=>(r.Chapter,0),StringComparer.Ordinal);
                result=new EpubPageIndex(Enumerable.Repeat(1,document.Spine.Count).ToArray(),fixedReferences);bookPageIndex=result;result=null;
                BookPageCountProgress=100;IsCountingBookPages=false;ViewChanged?.Invoke();return;
            }
            var web=new NativeWebView();
            host=ResourceLease<Window>.Create(()=>new Window{Name="EpubCounterWindow",Content=web,Width=Math.Max(100,readingAreaSize.Width-16),Height=Math.Max(100,readingAreaSize.Height-16),MinWidth=0,MinHeight=0,
                SystemDecorations=SystemDecorations.None,ShowInTaskbar=false,ShowActivated=false,Opacity=0,Position=new PixelPoint(-20000,-20000)},window=>window.Close(),"epub-counter-native-estimate",64L<<20);
            using var service=new EpubResourceServer(document,ContentWorkPriority.Background);
            web.EnvironmentRequested+=ReadingWebViewEnvironment.Configure;
            web.NavigationStarted+=(_,e)=>
            {
                if(e.Request?.ToString()!="about:blank"&&service.BookPath(e.Request) is null){e.Cancel=true;return;}
                ReadingWebViewEnvironment.DisableNativeZoom(web);
            };
            web.NewWindowRequested+=(_,e)=>e.Handled=true;
            TaskCompletionSource<bool>? loaded=null;Uri? expected=null;
            web.NavigationCompleted+=(_,e)=>{if(e.Request?.AbsoluteUri==expected?.AbsoluteUri)loaded?.TrySetResult(e.IsSuccess);};
            host.Value.Show();
            ReadingWebViewEnvironment.HideMeasurementWindow(host.Value);
            host.Value.UpdateLayout();
            await Task.Delay(40,operation.Token);
            var counts=new int[document.Spine.Count];
            var requests=ReferenceRequests(document);
            var references=new Dictionary<string,(int Chapter,int Page)>(StringComparer.Ordinal);
            var labels=new Dictionary<string,string>(StringComparer.Ordinal);
            var targets=requests.GroupBy(r=>r.Chapter).ToDictionary(g=>g.Key,g=>g.ToArray());
            for(var chapter=0;chapter<counts.Length;chapter++)
            {
                operation.Token.ThrowIfCancellationRequested();
                while(IsTurning){await Task.Delay(60,operation.Token);pageCounting.ThrowIfNotCurrent(operation);}
                if(SourceVersion.Capture(document.Path)!=new SourceVersion(true,document.SourceLength,document.SourceModifiedUtc))throw new IOException("EPUB 来源已变化，请重新打开。");
                if(document.PresentationAt(chapter).Layout==EpubLayout.PrePaginated)
                {counts[chapter]=1;
                    foreach(var target in targets.GetValueOrDefault(chapter,[]))references[target.Key]=(chapter,0);
                    BookPageCountProgress=(chapter+1)*100/counts.Length;ViewChanged?.Invoke();continue;}
                var paper=LeafSizeAt(chapter);var countWidth=(int)paper.Width;var countHeight=(int)paper.Height;
                web.Width=countWidth;web.Height=countHeight;host.Value.UpdateLayout();
                web.Measure(paper);web.Arrange(new Rect(paper));web.UpdateLayout();
                loaded=new(TaskCreationOptions.RunContinuationsAsynchronously);
                expected=new UriBuilder(service.Url(document.Spine[chapter])){Query="lazycat-count="+chapter}.Uri;
                web.Navigate(expected);
                if(!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15),operation.Token))throw new IOException("章节页数加载失败。");
                var sized=false;
                for(var attempt=0;attempt<100;attempt++)
                {
                    if(await web.InvokeReadingScript($"innerWidth==={countWidth}&&innerHeight==={countHeight}")=="true"){sized=true;break;}
                    host.Value.UpdateLayout();web.Arrange(new Rect(0,0,countWidth,countHeight));await Task.Delay(20,operation.Token);
                }
                if(!sized)throw new IOException("计数视口与阅读纸面不一致，未发布估算页数。");
                await web.InvokeReadingScript(CommonReadingBridge+";"+PaginationScript);
                await ConfigurePaginationAsync(web);
                await ApplyAppearanceAsync(web,false);
                await web.InvokeReadingScript("window.__lazycatPages.show(0);true");
                var settled=false;
                for(var attempt=0;attempt<500;attempt++)
                {
                    pageCounting.ThrowIfNotCurrent(operation);
                    if(await web.InvokeReadingScript("window.__lazycatPages.state().settled")=="true"){settled=true;break;}
                    await Task.Delay(30,operation.Token);
                }
                if(!settled)throw new TimeoutException("章节图片或字体尚未完成，无法给出准确全书页码。");
                if(chapterAnchors.TryGetValue(chapter,out var anchor))await web.InvokeReadingScript("window.__lazycatPages.restoreStart("+PointJson(anchor)+");true");
                var json=await web.InvokeReadingScript("JSON.stringify(window.__lazycatPages.layout())");
                using var state=JsonDocument.Parse(json!);counts[chapter]=state.RootElement.GetProperty("count").GetInt32();
                foreach(var measured in await MeasureNavigationAsync(web,document,chapter,targets.GetValueOrDefault(chapter,[]),operation.Token))
                {
                    references[measured.Key]=(chapter,measured.Page);
                    if(measured.Label is { } label)labels[measured.Key]=label;
                }
                System.Diagnostics.Trace.WriteLine($"EPUB count chapter={chapter} pages={counts[chapter]} viewport={state.RootElement.GetProperty("width")}/{state.RootElement.GetProperty("height")}");
                pageCounting.ThrowIfNotCurrent(operation);if(!ReferenceEquals(Document,document)||(pageCountKey!=key||LayoutKey!=key))return;
                BookPageCountProgress=(chapter+1)*100/counts.Length;ViewChanged?.Invoke();
                await Task.Delay(10,operation.Token);
            }
            pageCounting.ThrowIfNotCurrent(operation);
            if(!ReferenceEquals(Document,document)||(pageCountKey!=key||LayoutKey!=key))return;
            var refreshVisible = chapterSettled && counts[ChapterIndex] != PageCount;
            if(chapterSettled)counts[ChapterIndex]=PageCount;
            var activeBookmarks=bookmarkPositions.Keys.Select(BookmarkKey).ToHashSet(StringComparer.Ordinal);
            foreach(var reference in references.Keys.Where(k=>k.StartsWith("@bookmark/",StringComparison.Ordinal)&&!activeBookmarks.Contains(k)).ToArray())references.Remove(reference);
            result=new EpubPageIndex(counts,references,labels);bookPageIndex=result;result=null;ApplyTargetMeasurements(requests,references.Keys);
            IsCountingBookPages=false;
            if (!ScrollPages || refreshVisible) ScheduleReferenceRefresh();
            ScheduleBookPrefetch();
            ViewChanged?.Invoke();
        }
        catch(OperationCanceledException) { }
        catch(Exception error)
        {
            if(pageCounting.CanPublish(operation)){if(Document==document&&SourceVersion.Capture(document.Path)!=new SourceVersion(true,document.SourceLength,document.SourceModifiedUtc)){EnsureSourceCurrent();return;}BookPageCountError=error.Message;pageNumberStateRevision++;IsCountingBookPages=false;if(error is not TimeoutException)Notice?.Invoke("全书页码暂不可用："+error.Message);ViewChanged?.Invoke();}
        }
        finally{host?.Dispose();result?.Dispose();pageCounting.Complete(operation);}
    }
}
