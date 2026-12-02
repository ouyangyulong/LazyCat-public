using System.Text.Json;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private EpubReadingPosition? stablePosition,pendingPosition;
    public bool IsRestoringPosition=>pendingPosition is not null;
    public bool CanBookmark=>!sourceInvalid&&Document is not null&&ready&&!IsTurning&&!IsRestoringPosition;
    public EpubReadingPosition? CapturePosition()=>pendingPosition??stablePosition??(Document is { } doc?new(doc.Spine[ChapterIndex],0,0):null);
    public EpubReadingState? CaptureState()=>CapturePosition() is { } position?new(position,Appearance,overrideLineSpacing,overrideLetterSpacing,Document?.SourceLength,Document?.SourceModifiedUtc,Wide):null;
    public async Task RestoreStateAsync(EpubReadingState state,CancellationToken token=default)
    {
        if(!Interaction.CanNavigate)return;
        if(Document is not { } doc)return;
        if(state.SourceLength is { } length && (doc.SourceLength!=length||doc.SourceModifiedUtc!=state.SourceModifiedUtc)){Notice?.Invoke("书籍内容已变化，保留当前章节。");return;}
        // Set fields before rendering so a queued style edit cannot race the restore.
        await SetWideAsync(state.Wide);
        if(!ReferenceEquals(Document,doc))return;
        InvalidateBookPageNumbers();
        Appearance=state.Appearance with{Vertical=state.Appearance.Vertical&&CanChangeTextDirection};overrideLineSpacing=state.OverrideLineSpacing;overrideLetterSpacing=state.OverrideLetterSpacing;
        await RestorePositionAsync(state.Position,token);
    }
    public Task RestorePositionAsync(EpubReadingPosition position,CancellationToken token=default)=>ScheduleNavigation(async pending=>
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(pending,token);
        await RestorePositionCoreAsync(position,linked.Token);
    });
    public async Task<bool> TryRestorePositionAsync(EpubReadingPosition position,CancellationToken token=default)
    {
        var success=false;
        await ScheduleNavigation(async pending=>
        {
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(pending,token);
            success=await RestorePositionCoreAsync(position,linked.Token);
        });
        token.ThrowIfCancellationRequested();return success;
    }
    private async Task<bool> RestorePositionCoreAsync(EpubReadingPosition position,CancellationToken token)
    {
        if(Document is not { } document)return false;
        if (Scrolls)
        {
            BeginPageOperation();
            if (stripReady && engine is { } strip)
                await ApplyStripAppearanceAsync(strip.Value,token);
            return await PlaceStripPositionAsync(position,token);
        }
        var origin=(ChapterIndex,PageIndex);
        var index=document.IndexOf(position.ChapterPath);if(index<0){Notice?.Invoke("原阅读章节已不存在。");return false;}
        if(index!=ChapterIndex || !ready)await NavigateCoreAsync(index,null,token,true);
        token.ThrowIfCancellationRequested();
        if(!ReferenceEquals(Document,document)||engine is null)return false;
        await ConfigurePaginationAsync(engine.Value);
        await ApplyAppearanceAsync(engine.Value);
        if(position.DomPath is null&&position.Cfi is not null)
        {
            var resolved=await ResolveVisibleCfiAsync(position,token);
            if(resolved is null){await RestoreUsablePageAsync(origin,token);return false;}
            position=resolved;
        }
        await PlacePositionAsync(position,token);await RefreshPeerAsync(token);
        return ReferenceEquals(Document,document)&&stablePosition==position;
    }
    private async Task PlacePositionAsync(EpubReadingPosition position,CancellationToken token)
    {
        if(engine is null || !ready)return;
        if (Scrolls) { await PlaceStripPositionAsync(position,token); return; }
        var web=engine.Value;var version=generation;var uri=web.Source;
        if(server?.BookPath(uri)!=position.ChapterPath)return;
        var operation=positioning.Begin(token);
        pendingPosition=position;
        try
        {
            positioning.ThrowIfNotCurrent(operation);
            await web.InvokeReadingScript("window.__lazycat && window.__lazycat.restore("+JsonSerializer.Serialize(new{dom=position.DomPath,character=position.CharacterOffset,offset=position.Offset})+");true");
            positioning.ThrowIfNotCurrent(operation);
            if(engine is not null && ReferenceEquals(engine.Value,web)&&version==generation&&web.Source==uri)stablePosition=position;
        }
        catch(OperationCanceledException)when(!token.IsCancellationRequested) { }
        finally {if(ReferenceEquals(pendingPosition,position))pendingPosition=null;positioning.Complete(operation);}
    }
    public async void ScrollBy(double pixels)
    {
        if(!double.IsFinite(pixels)||pixels==0)return;
        if(!Scrolls){await TurnAsync(Math.Sign(pixels));return;}
        if(!Interaction.CanTurn||!ready||engine is not { } web)return;
        try { await web.Value.InvokeReadingScript("window.__lazycatStrip.scrollBy("+pixels.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+")"); }
        catch(OperationCanceledException) { }
        catch(Exception error) { System.Diagnostics.Trace.WriteLine("EPUB scroll: "+error.Message); }
    }
}
