using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private readonly Grid nativePages=new(){Name="EpubNativePages",ClipToBounds=true,ColumnDefinitions=new("*,0,0")};
    private ResourceLease<NativeWebView>? peerEngine;
    private readonly LatestOperationScope peerWork=new();
    private readonly ResourceLoadGate peerGate=new(1);
    private TaskCompletionSource<bool>? peerNavigation;
    private Uri? peerExpected;
    private int peerGeneration,peerChapter=-1,peerCount=1;
    private bool peerFixedArtwork;
    private string? peerIdentity;
    private LeafLocation? secondLeaf;
    private bool forcedSolo,initializingLeaf;
    private TextAppearanceSettings? peerAppearance;
    private bool peerDark;
    private Avalonia.Media.Color peerPaperColor=Avalonia.Media.Colors.White;
    private readonly record struct LeafLocation(int Chapter,int Page);
    private LeafLocation FirstLeaf=>new(ChapterIndex,PageIndex);
    // Authored page slots are independent of the reader's input direction.
    private bool SpreadRightToLeft => Document?.HasPageSideConstraints == true ? SourceColumnsRightToLeft : RightToLeft;
    private bool PrimaryOnRight => PrimaryOnRightAt(FirstLeaf);
    private bool PrimaryOnRightAt(LeafLocation leaf) => SlotsAt(leaf.Chapter)==2
        &&(leaf.Page==0&&Document?.PresentationAt(leaf.Chapter).Side is EpubPageSide.Left or EpubPageSide.Right
            ?Document!.PresentationAt(leaf.Chapter).Side==EpubPageSide.Right:SpreadRightToLeft);
    private Size LeafSizeAt(int chapter)
    {
        var size=PaperSizeAt(chapter);return new((size.Width-(SlotsAt(chapter)-1)*SpreadGap)/SlotsAt(chapter),size.Height);
    }
    private void ArrangeLeafViews()
    {
        // Keep definitions stable: replacing them while a native child is measured
        // can leave Grid's cached cell range pointing into the old collection.
        if (ScrollPages)
        {
            DropPeer();
            nativePages.ColumnDefinitions[1].Width = nativePages.ColumnDefinitions[2].Width = new(0);
            if (engine is { } strip)
            {
                strip.Value.Width = pageSurface.Width;
                strip.Value.Height = pageSurface.Height;
                Grid.SetColumn(strip.Value, 0);
            }
            return;
        }
        if(DisplayPages==1&&peerEngine is not null)DropPeer();
        nativePages.ColumnDefinitions[1].Width=new(DisplayPages==2?SpreadGap:0);
        nativePages.ColumnDefinitions[2].Width=DisplayPages==2?new(1,GridUnitType.Star):new(0);
        if(engine is { } first)
        {
            var size=LeafSizeAt(ChapterIndex);first.Value.Width=size.Width;first.Value.Height=size.Height;
            Grid.SetColumn(first.Value,PrimaryOnRight?2:0);
        }
        if(peerEngine is { } peer)
        {
            var size=LeafSizeAt(ChapterIndex);peer.Value.Width=size.Width;peer.Value.Height=size.Height;
            Grid.SetColumn(peer.Value,PrimaryOnRight?0:2);
            if(DisplayPages==1)MacWebPageSnapshot.SetContentHidden(peer.Value,true);
        }
    }
    private void DropPeer()
    {
        peerWork.Cancel();peerNavigation?.TrySetCanceled();peerNavigation=null;peerExpected=null;
        secondLeaf=null;peerIdentity=null;peerAppearance=null;peerChapter=-1;var old=peerEngine;peerEngine=null;old?.Dispose();
    }
    private bool CanPair(LeafLocation first,LeafLocation next)
    {
        if(Document is not { } document||SlotsAt(first.Chapter)!=2||SlotsAt(next.Chapter)!=2)return false;
        var firstSide=document.PresentationAt(first.Chapter).Side;
        if(first.Page==0&&(SpreadRightToLeft?firstSide==EpubPageSide.Left:firstSide==EpubPageSide.Right))return false;
        if(next.Chapter!=first.Chapter)
        {
            var side=document.PresentationAt(next.Chapter).Side;
            if(side==EpubPageSide.Center||side==(SpreadRightToLeft?EpubPageSide.Right:EpubPageSide.Left))return false;
        }
        return LeafSizeAt(first.Chapter)==LeafSizeAt(next.Chapter);
    }
    private LeafLocation? NextLocation(LeafLocation location,int count)
    {
        if(location.Page+1<count)return location with{Page=location.Page+1};
        return Document is { } doc&&location.Chapter+1<doc.Spine.Count?new(location.Chapter+1,0):null;
    }
    private ResourceLease<NativeWebView> CreatePeer(EpubDocument document)
    {
        var lease=ResourceLease<NativeWebView>.Create(()=>new(){Name="EpubSecondary"},web=>nativePages.Children.Remove(web),"epub-peer-native-estimate",64L<<20);
        var web=lease.Value;
        web.EnvironmentRequested+=ReadingWebViewEnvironment.Configure;
        web.NavigationStarted+=(_,e)=>
        {
            if(!ReferenceEquals(Document,document)||peerEngine?.Value!=web){e.Cancel=true;return;}
            ReadingWebViewEnvironment.DisableNativeZoom(web);
            if(e.Request?.ToString()=="about:blank")return;
            if(peerNavigation is not null&&e.Request?.AbsoluteUri==peerExpected?.AbsoluteUri)return;
            e.Cancel=true;
            if(server?.BookPath(e.Request) is { } path)_=NavigateTargetAsync(path+(e.Request!.Fragment));
            else Notice?.Invoke("已阻止书外链接。");
        };
        web.NavigationCompleted+=(_,e)=>{if(e.Request?.AbsoluteUri==peerExpected?.AbsoluteUri)peerNavigation?.TrySetResult(e.IsSuccess);};
        web.NewWindowRequested+=(_,e)=>{e.Handled=true;if(server?.BookPath(e.Request) is { } path)_=NavigateTargetAsync(path+e.Request!.Fragment);};
        web.WebMessageReceived+=(_,e)=>{if(ReferenceEquals(Document,document)&&peerEngine?.Value==web)OnPeerMessage(web,e.Body);};
        nativePages.Children.Add(web);return lease;
    }
    private Task peerTransition=Task.CompletedTask;
    private Task RefreshPeerAsync(CancellationToken token=default)=>peerTransition=PreparePeerAsync(token);
    private async Task PreparePeerAsync(CancellationToken token=default)
    {
        if(Scrolls||!ready||engine is null||Document is not { } document)return;
        var next=NextLocation(FirstLeaf,PageCount);
        if(DisplayPages!=2||forcedSolo||next is not { } target||!CanPair(FirstLeaf,target))
        {DropPeer();LastVisiblePageIndex=PageIndex;ArrangeLeafViews();ViewChanged?.Invoke();return;}
        var operation=peerWork.Begin(token);var first=FirstLeaf;var primary=engine.Value;var key=LayoutKey;
        try
        {
            using var permit=await peerGate.EnterAsync(operation.Token);
            peerWork.ThrowIfNotCurrent(operation);
            peerEngine??=CreatePeer(document);ArrangeLeafViews();nativePages.UpdateLayout();
            var web=peerEngine.Value;MacWebPageSnapshot.SetContentHidden(web,true);
            secondLeaf=null;LastVisiblePageIndex=PageIndex;
            var anchor=chapterAnchors.TryGetValue(target.Chapter,out var saved)?PointJson(saved):"null";
            var identity=$"{target.Chapter}/{key}/{anchor}";
            if(peerIdentity!=identity)
            {
                peerIdentity=null;peerNavigation=new(TaskCreationOptions.RunContinuationsAsynchronously);
                peerExpected=new UriBuilder(server!.Url(document.Spine[target.Chapter])){Query="lazycat-peer="+(++peerGeneration)}.Uri;
                web.Stop();web.Navigate(peerExpected);
                if(!await peerNavigation.Task.WaitAsync(TimeSpan.FromSeconds(15),operation.Token))throw new IOException("相邻竖页加载失败。");
                peerWork.ThrowIfNotCurrent(operation);await WaitViewportAsync(web,target.Chapter,operation.Token);
                await web.InvokeReadingScript(CommonReadingBridge+";"+PointerScript+";"+PaginationScript,operation.Token);
                peerWork.ThrowIfNotCurrent(operation);await ConfigurePaginationAsync(web,operation.Token);
                var appliedAppearance=Appearance;var appliedDark=DarkPaper;
                await ApplyAppearanceAsync(web,false,token:operation.Token);peerWork.ThrowIfNotCurrent(operation);
                peerAppearance=appliedAppearance;peerDark=appliedDark;
                await web.InvokeReadingScript("window.__lazycatPeer=true;window.__lazycatPages.show(0);true",operation.Token);
                for(var i=0;i<500;i++)
                {
                    peerWork.ThrowIfNotCurrent(operation);
                    if(await web.InvokeReadingScript("window.__lazycatPages.state().settled",operation.Token)=="true")break;
                    if(i==499)throw new TimeoutException("相邻竖页图片或字体尚未完成。");
                    await Task.Delay(30,operation.Token);
                }
                // A hidden WKWebView may defer the rAF queued by image/font loads.
                // Measure synchronously after they settle, just like the primary
                // chapter and the page counter, before publishing this leaf's count.
                await web.InvokeReadingScript("window.__lazycatPages.layout();true",operation.Token);
                if(anchor!="null")await web.InvokeReadingScript("window.__lazycatPages.restoreStart("+anchor+");true",operation.Token);
                peerWork.ThrowIfNotCurrent(operation);peerIdentity=identity;peerChapter=target.Chapter;
            }
            else if(peerAppearance!=Appearance||peerDark!=DarkPaper)
            {
                // Reusing a chapter must still apply color-only changes to the second leaf.
                var appliedAppearance=Appearance;var appliedDark=DarkPaper;
                await ApplyAppearanceAsync(web,false,false,operation.Token);peerWork.ThrowIfNotCurrent(operation);
                peerAppearance=appliedAppearance;peerDark=appliedDark;
            }
            var commit=new ReadingResultCommit(()=>peerWork.CanPublish(operation)&&ReferenceEquals(Document,document)
                &&engine?.Value==primary&&FirstLeaf==first&&LayoutKey==key,operation.Token);
            var json=await web.InvokeReadingScript("JSON.stringify(window.__lazycatPages.show("+target.Page+"))",operation.Token);
            peerWork.ThrowIfNotCurrent(operation);
            if(!commit.CanCommit)return;
            using var state=JsonDocument.Parse(json!);
            var count=state.RootElement.GetProperty("count").GetInt32();
            if(document.PresentationAt(target.Chapter).Layout==EpubLayout.PrePaginated||state.RootElement.GetProperty("image").GetBoolean())
                await WaitForComicImagesAsync(web,operation.Token);
            var paper=await ReadPaperColorAsync(web,operation.Token);
            peerWork.ThrowIfNotCurrent(operation);
            await web.InvokeReadingScript("document.documentElement.setAttribute('data-lazycat-visible','true');true",operation.Token);
            commit.TryCommit(()=>
            {
                peerCount=count;peerFixedArtwork=state.RootElement.GetProperty("fixedArtwork").GetBoolean();
                secondLeaf=target;LastVisiblePageIndex=target.Chapter==ChapterIndex?target.Page:PageIndex;
                bookPageIndex?.Update(target.Chapter,peerCount);peerPaperColor=paper;
                MacWebPageSnapshot.SetPageBackground(web,peerPaperColor);
                if(!IsTurning)MacWebPageSnapshot.SetContentHidden(web,false);ViewChanged?.Invoke();
            });
        }
        catch(OperationCanceledException){}
        catch(Exception error)
        {
            if(peerWork.CanPublish(operation)){DropPeer();LastVisiblePageIndex=PageIndex;Notice?.Invoke("第二张竖页暂不可用，保留当前页："+error.Message);}
        }
        finally{if(peerWork.IsCurrent(operation))peerNavigation=null;peerWork.Complete(operation);}
    }
    private void OnPeerMessage(NativeWebView web,string? body)
    {
        if(body is null||body.Length>16384)return;
        try
        {
            using var json=JsonDocument.Parse(body);var root=json.RootElement;var kind=root.GetProperty("kind").GetString();
            if(kind is "command" or "pointer" or "frame-dirty")OnWebMessage(body,web);
            else if(kind=="navigate"&&root.GetProperty("target").GetString() is { } url&&server?.BookPath(new Uri(url)) is { } path)
                _=NavigateTargetAsync(path+new Uri(url).Fragment);
        }
        catch(Exception error)when(error is JsonException or KeyNotFoundException or UriFormatException or InvalidOperationException){}
    }
    private IReadOnlyList<(NativeWebView Web,Rect Bounds,Avalonia.Media.Color Paper)> VisibleLeaves()
    {
        var result=new List<(NativeWebView,Rect,Avalonia.Media.Color)>();
        void Add(NativeWebView web,Avalonia.Media.Color paper){if(web.TranslatePoint(default,pageSurface) is { } origin)result.Add((web,new Rect(origin,web.Bounds.Size),paper));}
        if(engine is { } first)Add(first.Value,PaperColor);
        if(secondLeaf is not null&&peerEngine is { } second)Add(second.Value,peerPaperColor);
        return result;
    }
    private (Rect Bounds, IBrush Brush)? SnapshotGutter(Size size) =>
        DisplayPages==2 && !Scrolls && paperGutter.Background is { } brush
            ? (new Rect((size.Width-SpreadGap)/2,0,SpreadGap,size.Height),brush) : null;

    private async Task<ResourceLease<WebPageSnapshot>> CaptureLeavesAsync(CancellationToken token)
    {
        await RefreshPaperNumbersAsync().WaitAsync(token);
        token.ThrowIfCancellationRequested();
        var size=pageSurface.Bounds.Size;
        return await MacWebSpreadSnapshot.CaptureAsync(size,VisibleLeaves(),PaperColor,token,SnapshotGutter(size));
    }
    private async Task<ResourceLease<WebPageTurnFrame>> CaptureTurnFrameAsync(CancellationToken token)
    {
        await RefreshPaperNumbersAsync().WaitAsync(PageOperationWait,token);
        token.ThrowIfCancellationRequested();
        var document=Document;var version=generation;var layout=LayoutKey;var first=FirstLeaf;var companion=secondLeaf;
        var size=pageSurface.Bounds.Size;
        turnFrameCaptures++;
        using var captureCancellation=CancellationTokenSource.CreateLinkedTokenSource(token);
        // JPEG is limited to temporary artwork snapshots; text and native reading stay lossless.
        NativeWebView? primaryArt = null, peerArt = null;
        if (OperatingSystem.IsWindows())
        {
            if (primaryFixedArtwork) primaryArt = engine?.Value;
            if (peerFixedArtwork && companion is not null) peerArt = peerEngine?.Value;
        }
        var pending=WebPageTurnFrame.CaptureAsync(size,VisibleLeaves(),PaperColor,captureCancellation.Token,SnapshotGutter(size),
            primaryArt is null && peerArt is null ? null : web => web == primaryArt || web == peerArt);
        ResourceLease<WebPageTurnFrame> frame;
        try { frame=await pending.WaitAsync(PageOperationWait,token); }
        catch (Exception error) when (error is OperationCanceledException or TimeoutException)
        {
            captureCancellation.Cancel();
            _=ReleaseAbandonedTurnFrameAsync(pending);
            throw;
        }
        if(token.IsCancellationRequested||!ReferenceEquals(Document,document)||generation!=version||LayoutKey!=layout
            ||FirstLeaf!=first||secondLeaf!=companion||pageSurface.Bounds.Size!=size)
        {frame.Dispose();throw new OperationCanceledException("翻页画面所属的来源或版式已经改变。",token);}
        return frame;
    }
    private static async Task ReleaseAbandonedTurnFrameAsync(Task<ResourceLease<WebPageTurnFrame>> pending)
    {
        // Native capture owns its buffers until the producer actually returns.
        try { using var unused = await pending; }
        catch (OperationCanceledException) { }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine("Abandoned EPUB turn capture: "+error.Message); }
    }
    private void HideNativeLeaves(bool hidden)
    {
        if(engine is { } first)MacWebPageSnapshot.SetContentHidden(first.Value,hidden);
        if(peerEngine is { } peer)MacWebPageSnapshot.SetContentHidden(peer.Value,hidden);
    }
    private async Task WaitForComicImagesAsync(NativeWebView web,CancellationToken token)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var timeout=TimeSpan.FromSeconds(8);
        while(watch.Elapsed<timeout)
        {
            var remaining=TimeSpan.FromMilliseconds(Math.Max(1,(timeout-watch.Elapsed).TotalMilliseconds));
            if(await web.InvokeReadingScript("window.__lazycatPages.ready()",token,remaining)=="true")return;
            await Task.Delay(24,token);
        }
        throw new TimeoutException("漫画页图片尚未就绪。");
    }
    private async Task<int> ChapterCountAsync(int chapter,CancellationToken token)
    {
        if(KnownChapterPageCount(chapter) is { } count)return count;
        if(chapter==ChapterIndex){if(!chapterSettled)await WaitChapterSettledAsync(token);return PageCount;}
        await NavigateCoreAsync(chapter,null,token,true);await WaitChapterSettledAsync(token);return PageCount;
    }
    private int? KnownChapterPageCount(int chapter)
    {
        if (bookPageIndex?.ChapterCount(chapter) is { } count) return count;
        // Authored fixed canvases are exactly one page in PaginationScript.
        // Held input can traverse them before the background count reaches them.
        if (Document?.PresentationAt(chapter).Layout == EpubLayout.PrePaginated) return 1;
        if (chapter == ChapterIndex) return chapterSettled ? PageCount : null;
        if (chapter == peerChapter && peerIdentity?.Contains("/" + LayoutKey + "/", StringComparison.Ordinal) == true) return peerCount;
        return PreparedFlowCount(chapter);
    }
    private async Task<LeafLocation?> BeforeAsync(LeafLocation location,CancellationToken token)
    {
        if(location.Page>0)return location with{Page=location.Page-1};
        if(location.Chapter==0)return null;
        return new(location.Chapter-1,await ChapterCountAsync(location.Chapter-1,token)-1);
    }
    private async Task<(LeafLocation Location,bool Solo)> AdjacentGroupAsync(LeafLocation location,int direction,CancellationToken token,bool visible)
    {
        if(direction>0)
        {
            if(visible){var tail=secondLeaf??location;return(NextLocation(tail,await ChapterCountAsync(tail.Chapter,token))??location,false);}
            var count=await ChapterCountAsync(location.Chapter,token);var next=NextLocation(location,count);
            if(!forcedSolo&&next is { } second&&CanPair(location,second))
                next=NextLocation(second,await ChapterCountAsync(second.Chapter,token));
            return(next??location,false);
        }
        var previous=await BeforeAsync(location,token);if(previous is not { } last)return(location,forcedSolo);
        var prior=SlotsAt(last.Chapter)==2 ? await BeforeAsync(last,token) : null;
        return prior is { } start&&CanPair(start,last)?(start,false):(last,true);
    }
}
