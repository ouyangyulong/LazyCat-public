using Avalonia;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.Styling;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

// The existing reader/session/contents API now delegates rendering to the official
// NativeWebView. No paragraph ListBox or custom CSS layout is used at runtime.
public sealed partial class EpubReaderView : DockPanel
{
    private ResourceLease<NativeWebView>? engine;
    private EpubResourceServer? server;
    private readonly ReadingLoadState navigation = new();
    public ReadingLoadStatus NavigationStatus=>navigation.Status;
    private readonly LatestOperationScope appearanceWork = new();
    private readonly LatestOperationScope positioning = new();
    private TaskCompletionSource<bool>? navigationReady;
    private TaskCompletionSource<bool>? externalChapterReady;
    private Uri? expectedNavigation;
    private int generation;
    private bool ready;
    public int PageIndex{get;private set;}
    public int PageCount{get;private set;}=1;
    public bool IsImagePage{get;private set;}
    public bool CanTurnPrevious=>!sourceInvalid&&Document is not null&&(PageIndex>0||ChapterIndex>0);
    public bool CanTurnNext=>!sourceInvalid&&Document is not null&&(ScrollPages ? stripCanTurnNext :
        NextLocation(secondLeaf??FirstLeaf,secondLeaf is { } next&&next.Chapter!=ChapterIndex?peerCount:PageCount) is not null);
    private bool overrideLineSpacing, overrideLetterSpacing;
    public EpubDocument? Document { get; private set; }
    internal Func<EpubDocument, ReadingPreferences>? ReadPagePreferences { get; set; }
    public int ChapterIndex { get; private set; }
    public TextAppearanceSettings Appearance { get; private set; } = new();
    public string RenderingEngine => "Avalonia NativeWebView 11.4.1";
    public event Action? ViewChanged;
    public event Action<string>? Notice;
    public event Action<string>? HostCommand;
    public Func<bool>? KeyboardInputAllowed {get;set;}
    public event Action<TextAppearanceSettings>? AppearanceChanged;
    public Avalonia.Media.Color OriginalPaperColor {get;private set;}=Avalonia.Media.Colors.White;
    private bool DarkPaper=>ActualThemeVariant==ThemeVariant.Dark;
    public EpubReaderView()
    {
        Focusable=true;ViewChanged+=QueuePaperNumbers;ViewChanged+=ScheduleWebFindPaint;
        InitializePageTurns();
        ActualThemeVariantChanged+=(_,_)=>{InvalidateTurnForLayout();_=ScheduleLayout(false);};
        PropertyChanged += (_, change) =>
        {
            if (change.Property != BackgroundProperty) return;
            ClearRetainedTurnFrame();
            if (Scrolls && stripReady) _ = ScheduleLayout(false);
        };
    }
    public Task OpenAsync(EpubDocument document, CancellationToken token) => OpenAsync(document, token, allowPageRetry: true);

    internal async Task OpenAsync(EpubDocument document, CancellationToken token, bool allowPageRetry)
    {
        Clear(ReferenceEquals(Document, document) ? document : null);
        if (ReadPagePreferences is { } read) await ApplyReadingPreferencesAsync(read(document));
        Document = document;
        if(!document.HasReflowableReadingContent)Appearance=Appearance with{Vertical=false};
        try
        {
            server=new EpubResourceServer(document);
            // Admission estimate for the native engine; not a hard limit on its process memory.
            engine=ResourceLease<NativeWebView>.Create(()=>new NativeWebView{Name="EpubPrimary"},view=>nativePages.Children.Remove(view),"epub-web-native-estimate",64L<<20);
            var web=engine.Value;
            web.EnvironmentRequested+=ReadingWebViewEnvironment.Configure;
            web.NavigationStarted+=(_,e)=>
            {
                if(!IsCurrent(web,document)) { e.Cancel=true;return; }
                ReadingWebViewEnvironment.DisableNativeZoom(web);
                if(e.Request?.ToString()=="about:blank")return;
                try
                {
                    if(server?.BookPath(e.Request) is null) {e.Cancel=true;Notice?.Invoke("已阻止书外链接。请在浏览器中主动打开网站。");}
                    else if(Scrolls && e.Request is { } nested && nested.AbsoluteUri != expectedNavigation?.AbsoluteUri
                        && server?.BookPath(nested) is { } resource && document.IndexOf(resource) >= 0)
                    {
                        // A continuous chapter frame uses the same sanitized local origin.
                    }
                    else if(navigationReady is null)
                    {
                        e.Cancel=true;
                        if(server?.BookPath(e.Request) is { } path)_=NavigateTargetAsync(path+e.Request!.Fragment);
                    }
                }
                catch(InvalidDataException) {e.Cancel=true;}
            };
            web.NewWindowRequested+=(_,e)=>
            {
                e.Handled=true;
                if(!IsCurrent(web,document))return;
                try
                {
                    if(server?.BookPath(e.Request) is not null)web.Navigate(e.Request!);
                    else Notice?.Invoke("已阻止书外窗口。");
                }
                catch(InvalidDataException){Notice?.Invoke("已阻止无效链接。");}
            };
            web.NavigationCompleted+=(_,e)=>
            {
                if(!IsCurrent(web,document))return;
                if(navigationReady is { } pending)
                {
                    if(e.Request?.AbsoluteUri==expectedNavigation?.AbsoluteUri)pending.TrySetResult(e.IsSuccess);
                }
                else if(!e.IsSuccess)externalChapterReady?.TrySetException(new IOException("章节链接加载失败。"));
            };
            web.WebMessageReceived+=(_,e)=>
            {
                if(!IsCurrent(web,document))return;
                OnWebMessage(e.Body);
            };
            nativePages.Children.Add(web);ArrangeLeafViews();
            await NavigateCoreAsync(document.FirstLinearChapter,null,token);await RefreshPeerAsync(token);
            ScheduleBookPrefetch();
        }
        catch(TimeoutException) when (allowPageRetry){if(ReferenceEquals(Document,document))RememberPageRetry();}
        catch { if(ReferenceEquals(Document,document))Clear();throw; }
    }
    private bool IsCurrent(NativeWebView web,EpubDocument document)=>ReferenceEquals(Document,document)&&engine is not null&&ReferenceEquals(engine.Value,web);
    public Task NavigateAsync(int index,string? anchor=null,CancellationToken token=default)=>ScheduleNavigation(async pending=>
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(pending,token);
        if(Document is not { } doc||index<0||index>=doc.Spine.Count)return;
        var path=doc.Spine[index];var target=path+(string.IsNullOrEmpty(anchor)?"":"#"+anchor);
        try
        {
            var knownTarget=doc.PresentationAt(index).Layout==EpubLayout.Reflowable&&bookPageIndex?.HasTarget(target)==true;
            if(!string.IsNullOrEmpty(anchor)&&(StatusForTarget(target)==ReadingTargetStatus.Invalid||!knownTarget&&!await doc.HasFragmentAsync(path,anchor,linked.Token)))
            {linked.Token.ThrowIfCancellationRequested();if(ReferenceEquals(Document,doc)){SetTargetStatus(target,ReadingTargetStatus.Invalid);ViewChanged?.Invoke();}return;}
            linked.Token.ThrowIfCancellationRequested();if(!ReferenceEquals(Document,doc))return;
            var origin=(ChapterIndex,PageIndex);retryCandidate=(doc,index,0,anchor);forcedSolo=false;
            try
            {
                if(BookPageCountError is not null)InvalidateBookPageNumbers();
                await NavigateCoreAsync(index,anchor,linked.Token,true);
                if (Scrolls)
                {
                    SetTargetStatus(target,ReadingTargetStatus.None);
                    return;
                }
                if(engine is not null&&ready)
                {
                    var page=string.IsNullOrEmpty(anchor)?0:int.TryParse(await engine.Value.InvokeReadingScript("window.__lazycatPages.pageForTarget("+JsonSerializer.Serialize("#"+anchor)+")"),out var measured)?measured:-1;
                    if(page<0){SetTargetStatus(target,ReadingTargetStatus.Invalid);await RestoreUsablePageAsync(origin,linked.Token);return;}
                    await ShowPageAsync(page,linked.Token);
                    await RefreshPeerAsync(linked.Token);
                    SetTargetStatus(target,ReadingTargetStatus.None);
                }
            }
            catch(TimeoutException){SetTargetStatus(target,ReadingTargetStatus.Unavailable);await RestoreUsablePageAsync(origin,linked.Token);}
        }
        catch(OperationCanceledException) { }
        catch(Exception){if(ReferenceEquals(Document,doc))SetTargetStatus(target,ReadingTargetStatus.Unavailable);}
        finally{if(ReferenceEquals(Document,doc))ViewChanged?.Invoke();}
    });
    private Task chapterTransition=Task.CompletedTask;
    private Task NavigateCoreAsync(int index,string? anchor,CancellationToken token,bool turning=false)=>
        chapterTransition=NavigateCoreWithRetryAsync(index,anchor,token,turning);
    private async Task NavigateCoreImplAsync(int index,string? anchor,CancellationToken token,bool turning)
    {
        if(!turning)CancelPageTurn(preservePresentation:true);
        if(Document is not { } document || engine is null || server is null || index<0 || index>=document.Spine.Count)return;
        if(!EnsureSourceCurrent())return;
        if (Scrolls)
        {
            await NavigateStripAsync(engine.Value, document, index, anchor, token);
            return;
        }
        var web=engine.Value;var operation=navigation.Begin(token,()=>IsCurrent(web,document),"正在读取章节…");
        var target=document.Spine[index]+(string.IsNullOrEmpty(anchor)?"":"#"+anchor);
        var waiter=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var uri=new UriBuilder(server.Url(target)){Query="lazycat-nav="+(++generation).ToString(System.Globalization.CultureInfo.InvariantCulture)}.Uri;
        positioning.Cancel();
        navigationReady=waiter;expectedNavigation=uri;ready=false;pendingPosition=null;stablePosition=null;
        try
        {
            var watch=System.Diagnostics.Stopwatch.StartNew();
            web.Stop();web.Navigate(uri);
            if(!await WaitNavigationReadyAsync(waiter.Task,operation.Token))throw new IOException("阅读引擎加载失败；Windows 请检查 WebView2 Runtime。");
            System.Diagnostics.Trace.WriteLine($"EPUB navigation loaded {watch.ElapsedMilliseconds}ms visible={web.IsVisible}");
            navigation.ThrowIfNotCurrent(operation);
            if(!IsCurrent(web,document))return;
            ChapterIndex=index;ResizePaper(readingAreaSize,false);ready=true;
            await InitializePageAsync(web,operation.Token);
            navigation.ThrowIfNotCurrent(operation);
            await InvokePageScriptAsync(web,"document.documentElement.setAttribute('data-lazycat-visible','true');true",operation.Token);
            navigation.ThrowIfNotCurrent(operation);
            navigation.Ready(operation,publish:()=>ViewChanged?.Invoke());
        }
        catch(Exception error)when(error is not OperationCanceledException)
        {if(error is TimeoutException&&IsCurrent(web,document))web.Stop();navigation.Failed(operation,error.Message,true);throw;}
        finally
        {
            if(ReferenceEquals(navigationReady,waiter)){navigationReady=null;expectedNavigation=null;}
            navigation.Complete(operation);
        }
    }
    private Task AdoptLinkAsync(NativeWebView web,EpubDocument document,string path)=>
        chapterTransition=AdoptLinkCoreAsync(web,document,path);
    private async Task AdoptLinkCoreAsync(NativeWebView web,EpubDocument document,string path)
    {
        var waiter=externalChapterReady;
        var operation=navigation.Begin(isCurrent:()=>IsCurrent(web,document),message:"正在读取章节链接…");
        try
        {
            if(!IsCurrent(web,document))return;
            var index=document.IndexOf(path);if(index>=0)ChapterIndex=index;
            ResizePaper(readingAreaSize,false);ready=true;await InitializePageAsync(web,operation.Token);
            if(navigation.CanPublish(operation)){await RefreshPeerAsync(operation.Token);await web.InvokeReadingScript("document.documentElement.setAttribute('data-lazycat-visible','true');true");navigation.Ready(operation,publish:()=>ViewChanged?.Invoke());}
        }
        catch(Exception error)when(error is not OperationCanceledException)
        {navigation.Failed(operation,"章节链接无法加载："+error.Message,true,()=>Notice?.Invoke(navigation.Status.Message));}
        catch(OperationCanceledException){}
        finally
        {
            navigation.Complete(operation);waiter?.TrySetResult(true);
            if(ReferenceEquals(externalChapterReady,waiter))externalChapterReady=null;
        }
    }
    public Task NavigateTargetAsync(string target)
    {
        if(!Interaction.CanNavigate)return Task.CompletedTask;
        var fragment=target.Contains('#')?Uri.UnescapeDataString(target[(target.IndexOf('#')+1)..]):target;
        if(fragment.StartsWith("epubcfi(",StringComparison.Ordinal))return NavigateCfiAsync(fragment);
        if(Document is not { } document || document.IndexOf(target)<0){SetTargetStatus(target,ReadingTargetStatus.Unavailable);ViewChanged?.Invoke();return Task.CompletedTask;}
        var split=document.ResolveReadingTarget(target).Split('#',2);
        return NavigateAsync(document.IndexOf(target),split.Length>1?split[1]:null);
    }
    private async Task InitializePageAsync(NativeWebView web,CancellationToken token)
    {
        initializingLeaf=true;
        try
        {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var rendered = await InvokePageScriptAsync(web,"document.documentElement.getAttribute('data-lazycat-rendered')",token);
        if(rendered!="ready")throw new IOException("章节资源加载失败，请检查文件或可用资源预算。");
        await InvokePageScriptAsync(web,CommonReadingBridge+";"+PointerScript,token);
        System.Diagnostics.Trace.WriteLine($"EPUB bridge {watch.ElapsedMilliseconds}ms");
        await InvokePageScriptAsync(web,PaginationScript,token);
        await WaitViewportAsync(web,ChapterIndex,token);
        await ConfigurePaginationAsync(web,token);
        System.Diagnostics.Trace.WriteLine($"EPUB pagination {watch.ElapsedMilliseconds}ms");
        await ApplyAppearanceAsync(web,false,token:token);
        System.Diagnostics.Trace.WriteLine($"EPUB appearance {watch.ElapsedMilliseconds}ms");
        await InvokePageScriptAsync(web,"window.__lazycatPages.initial(false);true",token);
        if(chapterAnchors.TryGetValue(ChapterIndex,out var anchor))await InvokePageScriptAsync(web,"window.__lazycatPages.restoreStart("+PointJson(anchor)+");true",token);
        await WaitPageReadyAsync(token,web);
        await UpdatePaperColorAsync(web,token);
        System.Diagnostics.Trace.WriteLine($"EPUB ready {watch.ElapsedMilliseconds}ms");
        }finally{initializingLeaf=false;}
    }
    public void SetAppearance(TextAppearanceSettings settings,bool userEdit=true)
    {
        if(!Interaction.CanAdjustAppearance)return;
        var before=Appearance;var oldLine=overrideLineSpacing;var oldLetter=overrideLetterSpacing;
        if(userEdit){if(settings.LineSpacing!=Appearance.LineSpacing)overrideLineSpacing=true;if(settings.LetterSpacing!=Appearance.LetterSpacing)overrideLetterSpacing=true;}
        else {overrideLineSpacing=settings.LineSpacing!=1.6m;overrideLetterSpacing=settings.LetterSpacing!=0;}
        Appearance=settings with {Vertical=settings.Vertical&&(Document is null||CanChangeTextDirection),Size=Math.Clamp(settings.Size,TextAppearanceSettings.MinimumFontSize,TextAppearanceSettings.MaximumFontSize),LineSpacing=Math.Clamp(settings.LineSpacing,1,3),LetterSpacing=Math.Clamp(settings.LetterSpacing,0,10),PageMargin=Math.Clamp(settings.PageMargin,0,96),
            Background=ReadingPaperColors.Normalize(settings.Background,false),DarkBackground=ReadingPaperColors.Normalize(settings.DarkBackground,true)};
        if (before with { UseSourcePageLabels = Appearance.UseSourcePageLabels } == Appearance
            && oldLine == overrideLineSpacing && oldLetter == overrideLetterSpacing)
        {
            if (before == Appearance) return;
            ViewChanged?.Invoke();
            if (userEdit) AppearanceChanged?.Invoke(Appearance);
            return;
        }
        InvalidateTurnForLayout();
        var reflow=before.Vertical!=Appearance.Vertical||before.Font!=Appearance.Font||before.Size!=Appearance.Size||before.LineSpacing!=Appearance.LineSpacing||before.LetterSpacing!=Appearance.LetterSpacing||before.PageMargin!=Appearance.PageMargin||oldLine!=overrideLineSpacing||oldLetter!=overrideLetterSpacing;
        if(reflow){InvalidateBookPageNumbers();ViewChanged?.Invoke();}
        _=ScheduleLayout(reflow);
        if(userEdit&&before!=Appearance)AppearanceChanged?.Invoke(Appearance);
    }
    private async Task RefreshAppearanceAsync(bool reflow)
    {
        if(!ready || engine is null || Document is not { } document)return;
        BeginPageOperation();var web=engine.Value;var operation=appearanceWork.Begin();var position=CapturePosition();var version=generation;var uri=web.Source;
        try
        {
            if (Scrolls)
            {
                if (stripReady) await ApplyStripAppearanceAsync(web,operation.Token,reflow);
                if (ScrollPages && reflow && position is not null && appearanceWork.CanPublish(operation))
                    await PlaceStripPositionAsync(position,operation.Token);
                return;
            }
            if(reflow){await WaitViewportAsync(web,ChapterIndex,operation.Token);await ConfigurePaginationAsync(web,operation.Token);}
            await ApplyAppearanceAsync(web,true,reflow,operation.Token);
            if(!appearanceWork.CanPublish(operation)||!IsCurrent(web,document)||version!=generation||web.Source!=uri)return;
            if(reflow&&position is not null)await PlacePositionAsync(position,operation.Token);
            if(reflow){await WaitChapterSettledAsync(operation.Token);await WaitPageReadyAsync(operation.Token,web);}
            await UpdatePaperColorAsync(web,operation.Token);await RefreshPeerAsync(operation.Token);
        }
        catch(OperationCanceledException) { }
        catch(TimeoutException){if(appearanceWork.CanPublish(operation))RememberPageRetry();}
        catch(Exception error) {if(appearanceWork.CanPublish(operation))Notice?.Invoke("文字样式调整失败："+error.Message);}
        finally {appearanceWork.Complete(operation);}
    }
    private string ReadingAppearanceJson() =>
        JsonSerializer.Serialize(new{font=Appearance.Font,size=Appearance.Size,line=overrideLineSpacing?(decimal?)Appearance.LineSpacing:null,letter=overrideLetterSpacing?(decimal?)Appearance.LetterSpacing:null,
            background=ReadingPaperColors.Background(Appearance,DarkPaper),dark=DarkPaper,ink=ReadingPaperColors.DarkInk,margin=Appearance.PageMargin,numberMargin=ReadingPageChrome.MinimumMargin});
    private Task<string?> ApplyAppearanceAsync(NativeWebView web,bool preserve=true,bool reflow=true,CancellationToken token=default) =>
        web.InvokeReadingScript("window.__lazycat && window.__lazycat.appearance("+ReadingAppearanceJson()+","+(preserve?"true":"false")+","+(reflow?"true":"false")+");true",token);
    public void Clear() => Clear(null);

    private void Clear(EpubDocument? retained)
    {
        var previous = Document;
        findPainting.Cancel(); webFindOpen = false; TextSelectionActive = false; webFindHit = null; findPaintIdentity = null;
        HideHoldFeedback();
        stripReady=false;visibleScrollBookmarks=[];ContinuousContentsTarget=null;stripLastLeaf=null;stripCanTurnNext=false;ClearBookPrefetch();
        ResetInteraction();ClearTargetStatuses();
        absoluteUpdates.Cancel();layoutUpdates.Cancel();layoutNeedsReflow=false;
        externalChapterReady?.TrySetCanceled();externalChapterReady=null;
        CancelPageTurn();DropPeer();forcedSolo=false;
        sourceInvalid=false;paperNumberUpdates.Cancel();paperNumberIdentity=null;ClearBookPageNumbers();bookmarkPositions.Clear();
        navigation.Cancel();appearanceWork.Cancel();positioning.Cancel();navigationReady?.TrySetCanceled();navigationReady=null;expectedNavigation=null;
        ready=false;Document=null;OriginalPaperColor=Avalonia.Media.Colors.White;ChapterIndex=0;PageIndex=LastVisiblePageIndex=0;PageCount=1;IsImagePage=false;stablePosition=pendingPosition=null;
        var old=engine;engine=null;old?.Dispose();
        server?.Dispose();server=null;
        if (!ReferenceEquals(previous, retained)) previous?.Dispose();
    }
    private void OnWebMessage(string? body,NativeWebView? sender=null)
    {
        if(body is null || body.Length>16384)return;
        try
        {
            using var json=JsonDocument.Parse(body);var root=json.RootElement;var source=sender??engine?.Value;
            if(root.GetProperty("kind").GetString()=="frame-dirty")
            {
                if(source is not null&&(engine?.Value==source||peerEngine?.Value==source)
                    &&root.GetProperty("url").GetString()==source.Source?.AbsoluteUri)
                {turnFrameInvalidations++;ClearRetainedTurnFrame();}
            }
            else if(root.GetProperty("kind").GetString()=="strip-position")TrackStripPosition(root);
            else if(root.GetProperty("kind").GetString()=="strip-error"&&ScrollPages)
                System.Diagnostics.Trace.WriteLine("Scrolled EPUB page: " + root.GetProperty("message").GetString());
            else if(root.GetProperty("kind").GetString()=="pages")
            {
                if(engine is null || !ready || new Uri(root.GetProperty("url").GetString()!).GetLeftPart(UriPartial.Query)!=engine.Value.Source.GetLeftPart(UriPartial.Query))return;
                if(!root.TryGetProperty("key",out var layout)||layout.GetString()!=PaginationKey)return;
                var paper=LeafSizeAt(ChapterIndex);
                if(root.GetProperty("width").GetInt32()!=(int)paper.Width||root.GetProperty("height").GetInt32()!=(int)paper.Height)return;
                var before=FirstLeaf;var oldCount=PageCount;ApplyPageState(root);TrackBookPages(root);ViewChanged?.Invoke();
                if(!initializingLeaf&&!IsTurning&&layoutTransition.IsCompleted&&(before!=FirstLeaf||oldCount!=PageCount))_=RefreshPeerAsync();
            }
            else if(root.GetProperty("kind").GetString()=="navigate"&&root.GetProperty("target").GetString() is { } url&&server?.BookPath(new Uri(url)) is { } linkPath)
                _=NavigateTargetAsync(linkPath+new Uri(url).Fragment);
            else if(root.GetProperty("kind").GetString()=="pointer")
            {
                if(!ready||source is null||new Uri(root.GetProperty("url").GetString()!).GetLeftPart(UriPartial.Query)!=source.Source.GetLeftPart(UriPartial.Query))return;
                if(!Enum.TryParse<ReadingPointerPhase>(root.GetProperty("phase").GetString(),out var phase))return;
                // Hiding a native leaf can cancel its local capture/focus. The
                // shared host keeps the press until the other surface releases it.
                if(phase==ReadingPointerPhase.Canceled&&IsTurning&&MacWebPageSnapshot.IsContentHidden(source)
                    &&root.TryGetProperty("reason",out var reason)&&reason.GetString() is "blur" or "lostpointercapture")return;
                var x=root.GetProperty("x").GetDouble();var y=root.GetProperty("y").GetDouble();
                var button=root.GetProperty("button").GetInt32();
                if(!double.IsFinite(x)||!double.IsFinite(y)||button is not (0 or 2))return;
                var point=source.TranslatePoint(new Avalonia.Point(x,y),this);
                if(point is { } p)HostPointer?.Invoke(phase,p,button==0?Avalonia.Input.MouseButton.Left:Avalonia.Input.MouseButton.Right);
            }
            else if(root.GetProperty("kind").GetString()=="position")
            {
                if(!ready || pendingPosition is not null || server is null || engine is null)return;
                var uri=new Uri(root.GetProperty("url").GetString()!);
                if(uri.GetLeftPart(UriPartial.Query)!=engine.Value.Source.GetLeftPart(UriPartial.Query))return;
                var path=server.BookPath(uri);if(path is null)return;
                if(Document is { } doc)stablePosition=ReadPositionDetails(root,path,doc);
            }
            else if(root.GetProperty("kind").GetString()=="turn-key")
            {
                if(source is null||(source!=engine?.Value&&source!=peerEngine?.Value))return;
                var key=root.GetProperty("key").GetString() switch
                {
                    "ArrowLeft"=>Key.Left,"ArrowRight"=>Key.Right,"ArrowUp"=>Key.Up,"ArrowDown"=>Key.Down,_=>Key.None
                };
                if(!IsTurnArrow(key))return;
                if(!root.GetProperty("down").GetBoolean()){TurnKeyUp(key);return;}
                if(!Scrolls)TurnKeyDown(key,root.GetProperty("repeat").GetBoolean(),root.GetProperty("physical").GetBoolean());
                else if(KeyboardInputAllowed?.Invoke()!=false)
                {
                    if(key is Key.Left or Key.Right)_=TurnPhysicalAsync(key==Key.Left?-1:1);
                    else _=TurnAsync(key==Key.Up?-1:1);
                }
            }
            else if(root.GetProperty("kind").GetString()=="command")
            {
                if(KeyboardInputAllowed?.Invoke()==false)return;
                var command=root.GetProperty("command").GetString();
                if(command=="physical-previous")_=TurnPhysicalAsync(-1);
                else if(command=="physical-next")_=TurnPhysicalAsync(1);
                else if(command=="previous")_=TurnAsync(-1);
                else if(command=="next")_=TurnAsync(1);
                else if(command=="first")_=FirstPageAsync();
                else if(command=="last")_=LastPageAsync();
                else if(command is "exit" or "parent" or "open-file" or "open-folder" or "refresh" or "fullscreen" or "appearance" or "reader-space" or "find-close" or "selection-close" or "find-next" or "find-previous")HostCommand?.Invoke(command);
            }
        }
        catch(Exception error)when(error is JsonException or InvalidOperationException or KeyNotFoundException or UriFormatException or InvalidDataException or FormatException or OverflowException) { }
    }
}
