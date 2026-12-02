using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using LazyCat.Core;
using LazyCat.Services;
namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private readonly Grid pageSurface=new(){Name="EpubPaper",ClipToBounds=true,UseLayoutRounding=false,
        HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Center,VerticalAlignment=Avalonia.Layout.VerticalAlignment.Center,Background=Brushes.White};
    private readonly Border paperGutter=new(){Name="EpubPaperGutter",IsHitTestVisible=false};
    private readonly Image pageUnderlay=new(){Stretch=Stretch.Fill,IsVisible=false,IsHitTestVisible=false};
    private readonly PageTurnOverlay pageTurn=new(){IsVisible=false,IsHitTestVisible=false};
    private readonly PageTurnController pageTurns=new();
    private readonly ResourceLoadGate pagePreparation=new(1);
    private int pendingSteps,turnEpoch;
    private readonly ReadingTurnQueue turnRequests=new();
    private Task activeTurnBatch=Task.CompletedTask;
    private bool pointerTurnPending;
    private CancellationTokenSource? pointerPreviewCancellation;
    private int turnLayoutRevision;
    private bool turnBusy;
    private long lastTurnCompleted;
    private TaskCompletionSource<bool>? turnCompletion;
    private (int Chapter,int Page)? turnRecovery;
    private bool turnAnimationEnabled=OperatingSystem.IsMacOS()||OperatingSystem.IsWindows();
    public bool TurnAnimationEnabled
    {
        get=>turnAnimationEnabled;
        set{turnAnimationEnabled=value;if(!value){ClearRetainedTurnFrame();ClearFixedTurnFrames();ClearFlowTurnFrames();}}
    }
    public bool IsTurning=>turnBusy;
    internal bool HasPendingPageTurn => turnCompletion is not null;
    public bool IsNativeContentHidden=>engine is not null&&MacWebPageSnapshot.IsContentHidden(engine.Value);
    public Avalonia.Media.Color PaperColor {get;private set;}=Colors.White;
    private async Task UpdatePaperColorAsync(Avalonia.Controls.NativeWebView web,CancellationToken token=default)
    {
        var document=Document;var version=generation;var settings=Appearance;var dark=DarkPaper;
        var paper=await ReadPaperColorAsync(web,token);
        var original=await web.InvokeReadingScript("window.__lazycat.originalBackground",token);
        if(document is null||!IsCurrent(web,document)||version!=generation||settings!=Appearance||dark!=DarkPaper)return;
        PaperColor=paper;
        if(Color.TryParse(original,out var originalColor))OriginalPaperColor=originalColor;
        pageSurface.Background=new SolidColorBrush(PaperColor);nativePages.Background=pageSurface.Background;pageTurn.PageBackground=TurnBackdrop(DisplayPages==2);
        MacWebPageSnapshot.SetPageBackground(web,PaperColor);
    }
    private static async Task<Color> ReadPaperColorAsync(Avalonia.Controls.NativeWebView web,CancellationToken token=default)=>
        Color.TryParse(await web.InvokeReadingScript("window.__lazycat.paperColor()",token),out var color)?color:Colors.White;
    private void InitializePageTurns()
    {
        absoluteUpdates=new(()=>
        {
            CancelPageTurn();navigation.Cancel();positioning.Cancel();appearanceWork.Cancel();
            navigationReady?.TrySetCanceled();
        },async token=>
        {
            await activeTurnBatch.WaitAsync(token);
            await layoutTransition.WaitAsync(token);
        });
        var area=new Grid{Name="EpubPaperArea"};Children.Add(area);area.Children.Add(pageSurface);
        area.SizeChanged+=(_,_)=>ResizePaper(area.Bounds.Size);
        paperGutter.Bind(Border.BackgroundProperty,this.GetObservable(BackgroundProperty));
        Grid.SetColumn(paperGutter,1);nativePages.Children.Add(paperGutter);
        pageSurface.Children.Add(nativePages);pageSurface.Children.Add(pageUnderlay);pageSurface.Children.Add(pageTurn);
    }
    private void InvalidateTurnForLayout()
    {
        ClearFixedTurnFrames();
        ClearFlowTurnFrames();
        ClearDirectTurnTarget();
        ClearRetainedTurnFrame();turnLayoutRevision++;pagePresentation.Reset();
        pageTurn.IsVisible=false;pageTurn.ClearImages();pageUnderlay.IsVisible=false;pageUnderlay.Source=null;
        HideNativeLeaves(false);
    }
    private void CancelPageTurn(bool reset=true,bool preservePresentation=false)
    {
        if(reset){ClearRetainedTurnFrame();ClearFixedTurnFrames();ClearFlowTurnFrames();}
        if(reset)HostPointer?.Invoke(ReadingPointerPhase.Canceled,default,Avalonia.Input.MouseButton.None);
        pageTurns.Cancel();turnBusy=false;if(!preservePresentation)pagePresentation.Reset();
        pageTurn.IsVisible=false;pageTurn.ClearImages();pageUnderlay.IsVisible=false;pageUnderlay.Source=null;
        HideNativeLeaves(false);
        if(reset)
        {
            ClearTurnKeys();keyboardTurnDrain=false;keyboardBurstPending=false;promoteKeyboardPreview=null;
            pointerTurnPending=false;turnEpoch++;pendingSteps=0;turnRequests.Clear();turnRecovery=null;turnCompletion=null;ClearDirectTurnTarget();
        }
    }
    private async Task ShowPageAsync(int page,CancellationToken token=default,Action? committed=null)
    {
        if(engine is null||!ready)return;
        if (ScrollPages) { await ShowStripPageAsync(page, token); committed?.Invoke(); return; }
        if(!restoringUsablePage&&Document is { } doc)retryCandidate=(doc,ChapterIndex,page,retryCandidate?.Fragment);
        var web=engine.Value;var document=Document;var version=generation;
        var commit=new ReadingResultCommit(()=>document is not null&&IsCurrent(web,document)&&version==generation,token);
        var json=await InvokePageScriptAsync(web,"JSON.stringify(window.__lazycatPages.show("+page.ToString(System.Globalization.CultureInfo.InvariantCulture)+"))",token);
        token.ThrowIfCancellationRequested();
        if(json is null)return;
        using var state=JsonDocument.Parse(json);
        if(!commit.TryCommit(()=>{ApplyPageState(state.RootElement);committed?.Invoke();ViewChanged?.Invoke();}))return;
        await WaitPageReadyAsync(token,web);
        token.ThrowIfCancellationRequested();
        if(commit.CanCommit)await InvokePageScriptAsync(web,"window.__lazycat.capture();true",token);
    }
    private async Task WaitPageReadyAsync(CancellationToken token,Avalonia.Controls.NativeWebView? expected=null,bool chapter=false)
    {
        if(restoringUsablePage)return;
        var web=expected??engine?.Value;var document=Document;var version=generation;
        void Validate()
        {
            token.ThrowIfCancellationRequested();
            if(web is null||document is null||!IsCurrent(web,document)||version!=generation)throw new OperationCanceledException();
        }
        var condition="window.__lazycatPages && window.__lazycatPages.ready() && (!document.fonts || document.fonts.status==='loaded')"+(chapter?" && window.__lazycatPages.state().settled":"");
        for(var attempt=0;attempt<3&&PageRetryRemaining>0;attempt++)
        {
            var watch=System.Diagnostics.Stopwatch.StartNew();var interval=Math.Min(4000,PageRetryRemaining);
            while(engine is not null&&watch.Elapsed.TotalMilliseconds<interval&&PageRetryRemaining>0)
            {
                Validate();
                var ready=await InvokePageScriptAsync(web!,condition,token);Validate();
                if(ready=="true")
                {
                    await InvokePageScriptAsync(web!,"window.__lazycatPages.flush();true",token);Validate();
                    ready=await InvokePageScriptAsync(web!,condition,token);Validate();
                    if(ready=="true"){pageRetry=null;ViewChanged?.Invoke();return;}
                }
                await Task.Delay(40,token);
            }
            Validate();
            if(attempt<2&&PageRetryCount<2&&PageRetryRemaining>0&&engine is not null)
            {
                PageRetryCount++;
                await InvokePageScriptAsync(web!,"window.__lazycatPages.flush();window.__lazycatPages.layout();for(const i of document.images){const r=i.getBoundingClientRect();if(!i.complete&&r.right>0&&r.left<innerWidth&&r.bottom>0&&r.top<innerHeight)i.src=i.currentSrc||i.src;}true",token);
                await Task.Delay(Math.Min(200,Math.Max(1,(int)PageRetryRemaining)),token);
            }
            else break;
        }
        Validate();RememberPageRetry();throw new TimeoutException();
    }

    private ReadingNavigationController absoluteUpdates=null!;
    private Task absoluteTransition=Task.CompletedTask;
    private Task ScheduleNavigation(Func<CancellationToken,Task> work)
    {
        if(!Interaction.CanNavigate)return Task.CompletedTask;
        var owner=new object();navigationInputOwner=owner;ViewChanged?.Invoke();
        return absoluteTransition=RunNavigationAsync(owner,work);
    }
    private async Task RunNavigationAsync(object owner,Func<CancellationToken,Task> work)
    {
        try
        {
            await absoluteUpdates.NavigateAsync(async token=>
            {
                navigationExecuting=true;
                using var presented=pagePresentation.Hold(new(CurrentBookPage,LastVisibleBookPage,TotalPages));
                try{if(EnsureSourceCurrent()){BeginPageOperation();await work(token);await RefreshPaperNumbersAsync().WaitAsync(token);}}
                catch(TimeoutException){RememberPageRetry();}
                finally{presented.Dispose();ViewChanged?.Invoke();}
            });
        }
        catch(OperationCanceledException){}
        catch(Exception){if(ReferenceEquals(navigationInputOwner,owner))RememberPageRetry();}
        finally
        {
            if(ReferenceEquals(navigationInputOwner,owner)){navigationInputOwner=null;navigationExecuting=false;ScheduleBookPrefetch();}
            ViewChanged?.Invoke();
        }
    }
    public Task JumpPageAsync(int page)=>ScheduleNavigation(async token=>
    {
        forcedSolo=false;
        try{await ShowPageAsync(Math.Clamp(page,0,PageCount-1),token);await RefreshPeerAsync(token);}
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(TimeoutException){RememberPageRetry();}
        catch(Exception e){Notice?.Invoke("页码跳转失败："+e.Message);}
    });
    public Task FirstPageAsync()=>ScheduleNavigation(async token=>
    {
        await NavigateCoreAsync(0,null,token,true);
        if(!Scrolls&&ready&&ChapterIndex==0){await ShowPageAsync(0,token);await RefreshPeerAsync(token);}
    });
    public Task LastPageAsync()=>ScheduleNavigation(async token=>
    {
        if(Document is not { } doc)return;
        retryCandidate=(doc,doc.Spine.Count-1,int.MaxValue,null);
        await NavigateCoreAsync(doc.Spine.Count-1,null,token,true);
        if(ready&&ChapterIndex==doc.Spine.Count-1)
        {
            if(Scrolls) await ScrollToStripEndAsync(token);
            else { await WaitChapterSettledAsync(token);await ShowPageAsync(PageCount-1,token);await RefreshPeerAsync(token); }
        }
    });
    public Task TurnFromPointerAsync(int direction)
    {
        if(Document is null||engine is null||direction==0||!Interaction.CanTurn||!EnsureSourceCurrent())return Task.CompletedTask;
        if(Continuous)return MoveContinuousChapterAsync(direction);
        if(ScrollPages)return TurnStripAsync(direction);
        // Discrete clicks are ready commands. They retain the same ordered queue
        // while skipping the quiet interval reserved for held/repeated input.
        pointerTurnPending=true;pointerPreviewCancellation?.Cancel();
        return TurnAsync(direction);
    }
    public Task TurnAsync(int direction) => QueuePageTurn(direction);

    private Task QueuePageTurn(int direction, bool keyboard = false, bool burst = false)
    {
        if(Document is null||engine is null||direction==0||!Interaction.CanTurn||!EnsureSourceCurrent())return Task.CompletedTask;
        if(Continuous)return MoveContinuousChapterAsync(direction);
        if(ScrollPages)return TurnStripAsync(direction);
        turnRequests.Enqueue(direction);
        keyboardTurnDrain |= keyboard;
        if (burst) keyboardBurstPending = true;
        if(turnCompletion is { } running)
        {
            TrackDirectTurnTarget(direction);
            if (burst) promoteKeyboardPreview?.Invoke();
            return running.Task;
        }
        PauseTurnFramePrefetch();
        var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        turnCompletion=completion;TrackDirectTurnTarget(direction);ViewChanged?.Invoke();_=DrainPageTurnsAsync(completion);
        return completion.Task;
    }
    private async Task DrainPageTurnsAsync(TaskCompletionSource<bool> completion)
    {
        var continuing=false;
        try
        {
            while(ReferenceEquals(turnCompletion,completion)&&(pendingSteps!=0||turnRequests.HasPending)&&Document is not null)
            {
                while(!absoluteTransition.IsCompleted||!chapterTransition.IsCompleted||!layoutTransition.IsCompleted||!peerTransition.IsCompleted)
                {await absoluteTransition;await chapterTransition;await layoutTransition;await peerTransition;}
                if(ReferenceEquals(turnCompletion,completion))
                {
                    turnRequests.SkipUnavailable(CanTurnPrevious,CanTurnNext);
                    if(pendingSteps==0&&!turnRequests.HasPending)break;
                    var revision=turnLayoutRevision;
                    // Without native snapshot animation a turn can finish between
                    // key repeats. Keep the burst window across drain invocations.
                    var recentDirectTurn=!TurnAnimationEnabled&&lastTurnCompleted!=0
                        &&System.Diagnostics.Stopwatch.GetElapsedTime(lastTurnCompleted).TotalMilliseconds<PageTurnController.InputDelayMilliseconds;
                    var keyboardPreview = keyboardBurstPending;
                    var paperPreview = keyboardPreview
                        ? await PreviewEpubBurstAsync(waitForQuiet:true, keyboard:true)
                        : (!keyboardTurnDrain || pointerTurnPending) && (continuing || recentDirectTurn)
                            && await PreviewEpubBurstAsync(waitForQuiet:!pointerTurnPending);
                    await absoluteTransition;await layoutTransition;await chapterTransition;await peerTransition;
                    if(!ReferenceEquals(turnCompletion,completion))break;
                    if(revision!=turnLayoutRevision)paperPreview=false;
                    if(keyboardPreview&&(paperPreview||!TurnAnimationEnabled))keyboardBurstPending=false;
                    if(pendingSteps==0)pendingSteps=TurnAnimationEnabled&&!paperPreview?turnRequests.TakeStep():turnRequests.TakeBatch();
                    var pointerTurn=pointerTurnPending;
                    pointerTurnPending=false;
                    await (activeTurnBatch=TurnBatchAsync(paperPreview,pointerTurn));
                    lastTurnCompleted=System.Diagnostics.Stopwatch.GetTimestamp();
                    continuing=true;
                }
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)
        {if(ReferenceEquals(turnCompletion,completion)){pendingSteps=0;turnRequests.Clear();Notice?.Invoke("EPUB 翻页准备失败："+error.Message);}}
        finally
        {
            if(ReferenceEquals(turnCompletion,completion))
            {
                keyboardTurnDrain=false;keyboardBurstPending=false;
                turnCompletion=null;ClearDirectTurnTarget();ScheduleBookPrefetch();ViewChanged?.Invoke();
            }
            completion.TrySetResult(true);
        }
    }
    private async Task<bool> PreviewEpubBurstAsync(bool waitForQuiet, bool keyboard = false)
    {
        if(!waitForQuiet&&!TurnAnimationEnabled)return false;
        using var interrupt=new CancellationTokenSource();
        if(waitForQuiet&&!keyboard)pointerPreviewCancellation=interrupt;
        var owner=pageTurns.Begin(interrupt.Token);var revision=turnLayoutRevision;
        var transferred=false;
        turnBusy=true;
        try
        {
            var quiet=keyboard?WaitForKeyboardBurstAsync(owner.Token):waitForQuiet?turnRequests.WaitForQuietAsync(owner.Token):null;
            if(quiet is not null&&(!TurnAnimationEnabled||(!keyboard&&quiet.IsCompleted)))
            {
                await quiet;
                return false;
            }
            await AnimateBlankTurnAsync(owner, revision, quiet);
            transferred=true;return true;
        }
        catch(OperationCanceledException){return false;}
        catch(Exception error){Notice?.Invoke("连续翻页预览不可用："+error.Message);return false;}
        finally
        {
            if(!transferred&&pageTurns.IsCurrent(owner))CancelPageTurn(false);
            pageTurns.Complete(owner);
            if(ReferenceEquals(pointerPreviewCancellation,interrupt))pointerPreviewCancellation=null;
        }
    }

    private async Task AnimateBlankTurnAsync(LatestOperationScope.Operation owner, int revision, Task? until)
    {
        var size = pageSurface.Bounds.Size;
        var paired = DisplayPages == 2;
        pageTurn.ClearImages();
        pageTurn.CurrentLeft = new(null, TurnLeafBounds(size, paired, false), default);
        pageTurn.CurrentRight = paired ? new(null, TurnLeafBounds(size, true, true), default) : null;
        pageTurn.FixedGeometry = true;
        pageTurn.RightBound = RightToLeft;
        pageTurn.Spine = paired ? size.Width / 2 : RightToLeft ? size.Width : 0;
        pageTurn.PageBackground = TurnBackdrop(paired);
        pageTurn.BlankPageBrush = pageSurface.Background ?? Brushes.White;
        pageTurn.ContentReady = false;
        pageTurn.UseCurrentImageForPreview = false;
        pageTurn.IsVisible = true;
        await WaitForSourcePresentationAsync(owner.Token);
        if (revision != turnLayoutRevision) throw new OperationCanceledException();
        HideNativeLeaves(true);
        pageUnderlay.IsVisible = false;

        var direction = turnRequests.Direction;
        void MovePaper(double _, double progress)
        {
            if (revision != turnLayoutRevision) throw new OperationCanceledException();
            if (turnRequests.Direction is var queued && queued != 0) direction = queued;
            pageTurn.TurnsLeft = direction > 0 != RightToLeft;
            pageTurn.Progress = progress;
        }
        Func<CancellationToken,Task>? waitForFrame=WindowsFullscreen?WaitForAnimationFrameAsync:null;
        if (until is null) await pageTurns.RunAsync(owner, MovePaper, waitForFrame:waitForFrame);
        else await pageTurns.RunUntilReadyAsync(owner, until, MovePaper, waitForFrame);
        pageTurn.Progress = 1;
    }
    private IBrush TurnBackdrop(bool paired) => (paired ? Background : null) ?? pageSurface.Background ?? Brushes.White;

    private bool WindowsFullscreen => OperatingSystem.IsWindows() && TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.FullScreen };

    private async Task WaitForAnimationFrameAsync(CancellationToken token)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) { await Task.Delay(16, token); return; }
        var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        top.RequestAnimationFrame(_ => frame.TrySetResult());
        try { await frame.Task.WaitAsync(TimeSpan.FromMilliseconds(100), token); }
        catch (TimeoutException) { } // A covered or minimized window may stop requesting frames.
    }

    private async Task WaitForPaperRenderAsync(CancellationToken token)
    {
        // Animation callbacks run before the compositor has necessarily drawn the
        // snapshot. Keep native content visible until the replacement batch renders.
        pageSurface.UpdateLayout();
        var visual=ElementComposition.GetElementVisual(pageSurface)
            ??throw new InvalidOperationException("阅读纸面尚未连接渲染器。");
        await visual.Compositor.RequestCompositionBatchCommitAsync().Rendered.WaitAsync(PageOperationWait,token);
    }

    private async Task WaitForSourcePresentationAsync(CancellationToken token)
    {
        await WaitForPaperRenderAsync(token);
        if (OperatingSystem.IsWindows())
            await WindowsWebPageSnapshot.WaitForDesktopPresentationAsync(PageOperationWait, token);
    }
    private async Task RevealPreparedNativeLeavesAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var native=VisibleLeaves().Select(x=>x.Web).ToArray();
        var windowsMasks = new List<IDisposable>(native.Length);
        try
        {
            foreach (var leaf in native)
            {
                if (OperatingSystem.IsWindows())
                {
                    if (WindowsWebPageSnapshot.MaskContentForReveal(leaf) is { } mask)
                        windowsMasks.Add(mask);
                    else
                        System.Diagnostics.Trace.WriteLine("EPUB could not mask the WebView2 window for reveal.");
                }
                else MacWebPageSnapshot.PrepareContentReveal(leaf);

                await InvokePageScriptAsync(leaf,"window.__lazycatRevealReady=false;requestAnimationFrame(()=>requestAnimationFrame(()=>window.__lazycatRevealReady=true));true",token);
            }
            var browserReady = false;
            for (var i = 0; i < 20 && !browserReady; i++)
            {
                browserReady = true;
                foreach (var leaf in native)
                    if (await InvokePageScriptAsync(leaf, "window.__lazycatRevealReady", token) != "true") browserReady = false;
                if (!browserReady) await Task.Delay(16, token);
            }
            if (!browserReady && OperatingSystem.IsWindows())
                System.Diagnostics.Trace.WriteLine("EPUB WebView2 reveal paint check timed out.");
        }
        finally
        {
            foreach (var mask in windowsMasks) mask.Dispose();
        }
        token.ThrowIfCancellationRequested();
        HideNativeLeaves(false);
        await WaitForPaperRenderAsync(token);
    }

    private static Rect TurnLeafBounds(Size size, bool paired, bool right) => paired
        ? new(right ? (size.Width + SpreadGap) / 2 : 0, 0, (size.Width - SpreadGap) / 2, size.Height)
        : new(size);

    private void BindTurnFrames(WebPageTurnFrame source, WebPageTurnFrame target, bool paired, bool forward)
    {
        var size = pageSurface.Bounds.Size;
        var left = TurnLeafBounds(size, paired, false);
        var right = TurnLeafBounds(size, paired, true);
        PageTurnSurface Surface(WebPageTurnFrame frame, Rect bounds)
        {
            var part = frame.Region(bounds);
            return new(part.Image, bounds, part.Region);
        }
        pageTurn.CurrentLeft = Surface(source, left);
        pageTurn.CurrentRight = paired ? Surface(source, right) : null;
        var incomingLeft = Surface(target, left);
        var incomingRight = paired ? Surface(target, right) : default;
        pageTurn.IncomingLeft = incomingLeft.Image;
        pageTurn.IncomingLeftBounds = left;
        pageTurn.IncomingLeftRegion = incomingLeft.SourceRegion;
        pageTurn.IncomingRight = incomingRight.Image;
        pageTurn.IncomingRightBounds = right;
        pageTurn.IncomingRightRegion = paired ? incomingRight.SourceRegion : null;
        pageTurn.IncomingTwoLeaves = paired;
        pageTurn.FixedGeometry = true;
        pageTurn.RightBound = RightToLeft;
        pageTurn.Spine = paired ? size.Width / 2 : RightToLeft ? size.Width : 0;
        pageTurn.TurnsLeft = forward != RightToLeft;
        pageTurn.PageBackground = TurnBackdrop(paired);
        pageTurn.ContentReady = true;
        pageTurn.InvalidateVisual();
    }

    private async Task TurnBatchAsync(bool paperPreview,bool pointerTurn)
    {
        if(Document is not { } document||engine is null)return;
        BeginPageOperation();var timing=System.Diagnostics.Stopwatch.StartNew();
        long sourceReady=0,locationResolved=0,chapterReady=0,primaryReady=0,targetReady=0,targetSnapshot=0,animationStart=0,animated=0;
        var owner=pageTurns.Begin();var epoch=turnEpoch;var layoutRevision=turnLayoutRevision;turnBusy=true;
        ResourceLease<WebPageTurnFrame>? old=null,incoming=null;
        var web=engine.Value;var sourceSlots=DisplayPages;var animation=Task.CompletedTask;
        var focusOrigin=ReaderFocusOrigin();
        var targetPainted=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fullscreen = WindowsFullscreen;
        var animateDuringPreparation=!fullscreen&&(pointerTurn||!usePreparedTurnFrames);
        var hasPreparedSource = false;
        PreparedFixedTurn? fixedTarget = null;
        PreparedFlowTurn? flowTarget = null;
        TaskCompletionSource? promotedStop = null;
        Task promotedAnimation = Task.CompletedTask;
        long previousMotionTick = 0, maxMotionGap = 0;
        TurnFrameIdentity? incomingIdentity=null;
        var captureStart=turnFrameCaptures;var reuseStart=turnFrameCacheHits;
        async Task Animate()
        {
            if (promotedStop is not null) return;
            animationStart=timing.ElapsedMilliseconds;
            try
            {
                await pageTurns.RunAsync(owner,(_,progress)=>
                {
                    if(layoutRevision!=turnLayoutRevision||promotedStop is not null)throw new OperationCanceledException();
                    var now = timing.ElapsedMilliseconds;
                    if (previousMotionTick != 0 && progress != pageTurn.Progress) maxMotionGap = Math.Max(maxMotionGap, now - previousMotionTick);
                    previousMotionTick = now;
                    pageTurn.Progress=progress;
                },targetPainted.Task, fullscreen ? WaitForAnimationFrameAsync : null);
            }
            catch (OperationCanceledException) when (promotedStop is not null && !owner.Token.IsCancellationRequested) { }
            animated=timing.ElapsedMilliseconds;
        }

        void Promote()
        {
            if (promotedStop is not null || !TurnAnimationEnabled || !pageTurns.IsCurrent(owner)
                || layoutRevision != turnLayoutRevision) return;
            promotedStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopMoving = Task.WhenAny(promotedStop.Task, WaitForKeyboardBurstAsync(owner.Token));
            promotedAnimation = AnimateBlankTurnAsync(owner, layoutRevision, stopMoving);
        }

        async Task<LeafLocation> ResolveMovesAsync(LeafLocation location, bool visible, Queue<int> more)
        {
            while(pendingSteps!=0||more.Count>0)
            {
                if(pendingSteps==0)pendingSteps=more.Dequeue();
                owner.Token.ThrowIfCancellationRequested();var direction=Math.Sign(pendingSteps);
                var next=await AdjacentGroupAsync(location,direction,owner.Token,visible);
                if(next.Location==location){pendingSteps=0;continue;}
                visible=false;location=next.Location;forcedSolo=next.Solo;pendingSteps-=direction;
                ResolveTurnTarget(location,next.Solo);
            }
            return location;
        }

        async Task PrepareLocationAsync(LeafLocation location, bool forward)
        {
            if(location.Chapter!=ChapterIndex)await NavigateCoreAsync(location.Chapter,null,owner.Token,true);
            chapterReady=timing.ElapsedMilliseconds;
            await ShowPageAsync(location.Page,owner.Token);
            primaryReady=timing.ElapsedMilliseconds;
            await RefreshPeerAsync(owner.Token);turnRecovery=null;
            owner.Token.ThrowIfCancellationRequested();
            ScheduleBookPrefetch(forward?1:-1);
            targetReady=timing.ElapsedMilliseconds;
        }

        async Task FinishPromotedAsync(LeafLocation location, bool visible)
        {
            await WaitForKeyboardBurstAsync(owner.Token);
            owner.Token.ThrowIfCancellationRequested();
            if (layoutRevision != turnLayoutRevision) throw new OperationCanceledException();
            promoteKeyboardPreview = null;
            keyboardBurstPending = false;
            promotedStop!.TrySetResult();
            await promotedAnimation;
            var forward = (pendingSteps != 0 ? pendingSteps : turnRequests.Direction) > 0;
            var solo = forcedSolo;
            turnRecovery ??= (ChapterIndex,PageIndex);
            var target = await ResolveMovesAsync(location, visible, new(turnRequests.TakeAll()));
            if (!visible || target != location || forcedSolo != solo) await PrepareLocationAsync(target, forward);
            turnRecovery = null;
            await RevealPreparedNativeLeavesAsync(owner.Token);
        }

        using var presented=TurnAnimationEnabled ? pagePresentation.Hold(new(CurrentBookPage,LastVisibleBookPage,TotalPages)) : null;
        try
        {
            using var permit=await pagePreparation.EnterAsync(owner.Token);
            if(!pageTurns.IsCurrent(owner)||!IsCurrent(web,document))return;
            if(turnRecovery is { } recovery)
            {
                await NavigateCoreAsync(recovery.Chapter,null,owner.Token,true);await ShowPageAsync(recovery.Page,owner.Token);await RefreshPeerAsync(owner.Token);turnRecovery=null;
            }
            if(!ready||pendingSteps==0){pendingSteps=0;return;}
            while(pendingSteps!=0&&!(pendingSteps>0?CanTurnNext:CanTurnPrevious))
                pendingSteps=turnRequests.TakeBatch();
            if(pendingSteps==0)return;
            var sourceLocation = FirstLeaf;
            turnRecovery=(ChapterIndex,PageIndex);
            if(TurnAnimationEnabled&&!paperPreview)
            {
                promoteKeyboardPreview = Promote;
                if (keyboardBurstPending) Promote();
                await UpdatePaperColorAsync(web,owner.Token);
                try
                {
                    if (promotedStop is null)
                    {
                        old = await BorrowFixedTurnFrameAsync(owner.Token) ?? await BorrowVisibleFlowTurnFrameAsync(owner.Token);
                        hasPreparedSource = old is not null;
                        old ??= await TakeRetainedTurnFrameAsync(owner.Token) ?? await CaptureTurnFrameAsync(owner.Token);
                    }
                }
                catch(Exception error)when(error is not OperationCanceledException){Notice?.Invoke("动画快照暂不可用，直接翻页："+error.Message);}
                owner.Token.ThrowIfCancellationRequested();
                if(old is not null&&layoutRevision==turnLayoutRevision&&promotedStop is null)
                {
                    pageUnderlay.Source=old.Value.Image;pageUnderlay.IsVisible=true;
                    await WaitForSourcePresentationAsync(owner.Token);
                    if (layoutRevision != turnLayoutRevision) throw new OperationCanceledException();
                    if (promotedStop is null)
                    {
                        BindTurnFrames(old.Value, old.Value, sourceSlots == 2, pendingSteps > 0);
                        pageTurn.UseCurrentImageForPreview=true;pageTurn.Progress=0;
                        pageTurn.IsVisible=animateDuringPreparation&&!hasPreparedSource;
                        HideNativeLeaves(true);
                        if(pageTurn.IsVisible)animation=Animate();
                    }
                }
            }
            else if(!paperPreview&&(IsImagePage||document.PresentationAt(ChapterIndex).Layout==EpubLayout.PrePaginated)
                &&(OperatingSystem.IsMacOS()||OperatingSystem.IsWindows()))
            {
                // The primary WebView paints a new canvas before its artwork when
                // navigating chapters. Keep only the source still image in front.
                try { old=await CaptureTurnFrameAsync(owner.Token); }
                catch(Exception error) when(error is not OperationCanceledException)
                {System.Diagnostics.Trace.WriteLine("EPUB comic source frame: "+error.Message);}
                if(old is not null&&layoutRevision==turnLayoutRevision)
                {
                    pageUnderlay.Source=old.Value.Image;pageUnderlay.IsVisible=true;
                    await WaitForSourcePresentationAsync(owner.Token);
                    if (layoutRevision != turnLayoutRevision) throw new OperationCanceledException();
                    HideNativeLeaves(true);
                }
            }
            sourceReady=timing.ElapsedMilliseconds;
            if (promotedStop is not null) { await FinishPromotedAsync(FirstLeaf, true); return; }
            if(pendingSteps==0)return;
            var singleStep = Math.Abs(pendingSteps) == 1;
            var forward=pendingSteps>0;
            // An ordinary first turn owns one step. Inputs that arrive while
            // it is preparing take the blank-preview route on the next batch.
            var more=paperPreview||!TurnAnimationEnabled?new Queue<int>(turnRequests.TakeAll()):new Queue<int>();
            var location = await ResolveMovesAsync(FirstLeaf, true, more);
            locationResolved=timing.ElapsedMilliseconds;
            if (promotedStop is not null) { await FinishPromotedAsync(location, false); return; }
            if (hasPreparedSource && old is not null && layoutRevision == turnLayoutRevision)
            {
                if (singleStep && sourceLocation == FirstLeaf && location != sourceLocation)
                {
                    (incoming, fixedTarget) = BorrowPreparedFixedTurn(location);
                    if (incoming is null && IsFlowChapter(location.Chapter))
                    {
                        (incoming, flowTarget) = BorrowPreparedFlowTarget(location);
                        if (flowTarget is not null) flowTurnFrameHits++;
                    }
                }
                if (incoming is not null)
                {
                    BindTurnFrames(old.Value, incoming.Value, sourceSlots == 2, forward);
                    pageTurn.IsVisible = true;
                    await WaitForPaperRenderAsync(owner.Token);
                    if (layoutRevision != turnLayoutRevision) throw new OperationCanceledException();
                    targetSnapshot = timing.ElapsedMilliseconds;
                    targetPainted.TrySetResult(true);
                    animation = Animate();
                }
                else if (animateDuringPreparation)
                {
                    pageTurn.IsVisible = true;
                    animation = Animate();
                }
            }
            if (promotedStop is not null) { await FinishPromotedAsync(location, false); return; }
            await PrepareLocationAsync(location, forward);
            if (promotedStop is not null) { await FinishPromotedAsync(FirstLeaf, true); return; }
            if (paperPreview)
            {
                if (layoutRevision==turnLayoutRevision&&pageTurn.IsVisible)
                    await RevealPreparedNativeLeavesAsync(owner.Token);
                return;
            }
            if(!TurnAnimationEnabled)
            {
                if(pageUnderlay.IsVisible)await RevealPreparedNativeLeavesAsync(owner.Token);
                return;
            }
            if(old is null||layoutRevision!=turnLayoutRevision)return;
            if (sourceSlots != DisplayPages)
            {
                if (OperatingSystem.IsWindows() && pageUnderlay.IsVisible)
                {
                    targetPainted.TrySetCanceled();
                    try { await animation; } catch (OperationCanceledException) { owner.Token.ThrowIfCancellationRequested(); }
                    pageTurn.IsVisible = false;
                    await RevealPreparedNativeLeavesAsync(owner.Token);
                }
                return;
            }
            if (fixedTarget is null && flowTarget is null)
            {
                incoming=await BorrowFixedTurnFrameAsync(owner.Token)??await BorrowVisibleFlowTurnFrameAsync(owner.Token);
                if (incoming is null)
                {
                    incomingIdentity=await ReadTurnFrameIdentityAsync(owner.Token);
                    incoming=await CaptureTurnFrameAsync(owner.Token);
                }
                if (promotedStop is not null) { await FinishPromotedAsync(FirstLeaf, true); return; }
                if(!pageTurns.IsCurrent(owner)||!IsCurrent(web,document))return;
                targetSnapshot=timing.ElapsedMilliseconds;
                BindTurnFrames(old.Value, incoming.Value, sourceSlots == 2, forward);
                pageTurn.IsVisible=true;
                await WaitForPaperRenderAsync(owner.Token);
                targetPainted.TrySetResult(true);
                if(!animateDuringPreparation)animation=Animate();
            }
            else if (fixedTarget is not null && !await MatchesPreparedFixedTurnAsync(fixedTarget, owner.Token))
            {
                System.Diagnostics.Trace.WriteLine("EPUB prepared target changed before native handoff.");
                ClearFixedTurnFrames();
            }
            else if (flowTarget is not null && !await MatchesFlowTurnAsync(flowTarget, owner.Token))
            {
                System.Diagnostics.Trace.WriteLine("EPUB prepared flow target changed before native handoff.");
                ClearFlowTurnFrames();
            }
            await animation;
            if (promotedStop is not null) { await FinishPromotedAsync(FirstLeaf, true); return; }
            if (layoutRevision != turnLayoutRevision || !pageTurns.IsCurrent(owner) || !IsCurrent(web, document)) return;
            // Paint the target underneath before revealing the native surface again.
            promoteKeyboardPreview = null;
            pageUnderlay.Source=incoming!.Value.Image;pageTurn.IsVisible=false;pageTurn.ClearImages();
            await WaitForPaperRenderAsync(owner.Token);
            await RevealPreparedNativeLeavesAsync(owner.Token);
            RestoreTurnFocus(focusOrigin);
            if(incomingIdentity is not null&&await RetainTurnFrameAsync(incoming,incomingIdentity,owner.Token))incoming=null;
        }
        catch(OperationCanceledException){}
        catch(TimeoutException)
        {
            pendingSteps=0;turnRequests.Clear();
            if (pageTurns.IsCurrent(owner) && IsCurrent(web,document)) RememberPageRetry();
            if(pageTurns.IsCurrent(owner)&&IsCurrent(web,document)&&turnRecovery is { } recovery)
                try{await RestoreUsablePageAsync(recovery,owner.Token);turnRecovery=null;}catch(OperationCanceledException){}catch(Exception){}
        }
        catch(ResourceLimitException){Notice?.Invoke("当前预算不足，暂时跳过翻页动画。");}
        catch(Exception error)
        {
            pendingSteps=0;
            if ((fixedTarget is not null || flowTarget is not null || promotedStop is not null)
                && pageTurns.IsCurrent(owner) && IsCurrent(web, document) && turnRecovery is { } recovery)
                try { await RestoreUsablePageAsync(recovery, owner.Token); turnRecovery=null; }
                catch (OperationCanceledException) { }
                catch (Exception restoreError) { System.Diagnostics.Trace.WriteLine("EPUB turn recovery: " + restoreError.Message); }
            Notice?.Invoke("EPUB 翻页失败："+error.Message);
        }
        finally
        {
            // No clock may keep borrowing an image after its owning lease ends.
            // A failed/canceled target must also unblock the clock before cleanup.
            targetPainted.TrySetCanceled();
            promotedStop?.TrySetResult();
            try{await animation;}catch(OperationCanceledException){}
            try { await promotedAnimation; }
            catch (OperationCanceledException) { }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine("EPUB keyboard preview: " + error.Message); }
            if(pageTurns.IsCurrent(owner))
            {
                promoteKeyboardPreview = null;
                CancelPageTurn(false);
                if(IsCurrent(web,document))RestoreTurnFocus(focusOrigin);
                ViewChanged?.Invoke();
            }
            pageTurns.Complete(owner);old?.Dispose();incoming?.Dispose();
            System.Diagnostics.Trace.WriteLine($"EPUB turn source={sourceReady} resolve={locationResolved} chapter={chapterReady} primary={primaryReady} target={targetReady} snapshot={targetSnapshot} animation-start={animationStart} animation={animated} clock-gap={maxMotionGap} total={timing.ElapsedMilliseconds}ms captures={turnFrameCaptures-captureStart} reused={turnFrameCacheHits-reuseStart} prepared={usePreparedTurnFrames} cached-target={fixedTarget is not null || flowTarget is not null} cached-flow={flowTarget is not null} viewport={web.Bounds.Width:0}x{web.Bounds.Height:0}");
        }
    }
}
