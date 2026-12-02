using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private readonly Dictionary<string,ReadingTargetStatus> targetStatuses=new(StringComparer.Ordinal);
    private ResourceBudget.Reservation? targetStatusBudget;
    private long targetStatusBytes;
    private int targetStatusRevision;
    public ReadingTargetStatus StatusForTarget(string target)=>sourceInvalid?ReadingTargetStatus.Unavailable:targetStatuses.TryGetValue(target,out var status)?status
        :Document is { } doc&&target.Length>0&&(doc.IndexOf(target)<0||BookPageCountError is not null)?ReadingTargetStatus.Unavailable:ReadingTargetStatus.None;
    private void SetTargetStatus(string target,ReadingTargetStatus status)
    {
        if(target.Length==0||targetStatuses.GetValueOrDefault(target)==status)return;
        if(status==ReadingTargetStatus.None)
        {if(!targetStatuses.Remove(target))return;targetStatusBytes-=128+target.Length*2L;targetStatusBudget?.Resize(targetStatusBytes);}
        else
        {
            if(!targetStatuses.ContainsKey(target))
            {var bytes=checked(targetStatusBytes+128+target.Length*2L);try{if(targetStatusBudget is null)targetStatusBudget=ResourceBudget.Shared.Reserve("epub-target-status",bytes);else targetStatusBudget.Resize(bytes);}catch(ResourceLimitException){return;}targetStatusBytes=bytes;}
            targetStatuses[target]=status;
        }
        targetStatusRevision++;
    }
    private void ApplyTargetMeasurements(IEnumerable<PageReference> requests,IEnumerable<string> measured)
    {
        var valid=measured.ToHashSet(StringComparer.Ordinal);
        foreach(var request in requests.Where(r=>r.Point is null))
        {
            if(!valid.Contains(request.Key))SetTargetStatus(request.Key,ReadingTargetStatus.Invalid);
            else if(targetStatuses.GetValueOrDefault(request.Key)==ReadingTargetStatus.Invalid)SetTargetStatus(request.Key,ReadingTargetStatus.None);
        }
    }
    private void ClearTargetStatuses()
    {targetStatuses.Clear();targetStatusBudget?.Dispose();targetStatusBudget=null;targetStatusBytes=0;targetStatusRevision++;pageRetry=null;retryCandidate=null;retryStarted=0;restoringUsablePage=false;}
    private long retryStarted;
    private bool restoringUsablePage;
    private double PageRetryRemaining=>retryStarted==0?15000:15000-System.Diagnostics.Stopwatch.GetElapsedTime(retryStarted).TotalMilliseconds;
    private TimeSpan PageOperationWait => TimeSpan.FromMilliseconds(restoringUsablePage ? 4000 : Math.Max(1, PageRetryRemaining));
    private Task<string?> InvokePageScriptAsync(Avalonia.Controls.NativeWebView web, string script, CancellationToken token) =>
        web.InvokeReadingScript(script, token, PageOperationWait);
    private void BeginPageOperation(){retryStarted=System.Diagnostics.Stopwatch.GetTimestamp();PageRetryCount=0;retryCandidate=null;}
    private async Task<bool> WaitNavigationReadyAsync(Task<bool> loaded,CancellationToken token)
    {
        if(restoringUsablePage)return await loaded.WaitAsync(TimeSpan.FromSeconds(4),token);
        for(;;)
        {
            try{return await loaded.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1,Math.Min(4000,PageRetryRemaining))),token);}
            catch(TimeoutException)when(PageRetryCount<2&&PageRetryRemaining>250)
            {PageRetryCount++;await Task.Delay(200,token);}
        }
    }
    private async Task NavigateCoreWithRetryAsync(int index,string? anchor,CancellationToken token,bool turning)
    {
        if(retryStarted==0)BeginPageOperation();
        if(!restoringUsablePage&&Document is { } doc&&(retryCandidate is null||retryCandidate.Value.Chapter!=index))retryCandidate=(doc,index,0,anchor);
        for(var attempt=0;;attempt++)
        {
            try{await NavigateCoreImplAsync(index,anchor,token,turning);return;}
            catch(TimeoutException)when(!restoringUsablePage&&attempt<2&&PageRetryCount<2&&PageRetryRemaining>250)
            {PageRetryCount++;await Task.Delay(200,token);}
            catch(TimeoutException){RememberPageRetry();throw;}
        }
    }
    private async Task RestoreUsablePageAsync((int Chapter,int Page) origin,CancellationToken token)
    {
        var document=Document;var retry=pageRetry;restoringUsablePage=true;
        try
        {
            if(!ready||origin.Chapter!=ChapterIndex)await NavigateCoreAsync(origin.Chapter,null,token,true);
            if(!Continuous&&engine is not null&&ready)
            {await ShowPageAsync(origin.Page,token);await RefreshPeerAsync(token);}
        }
        finally{restoringUsablePage=false;if(ReferenceEquals(Document,document)){pageRetry=retry;ViewChanged?.Invoke();}}
    }
    private (EpubDocument Document,int Chapter,int Page,string? Fragment)? pageRetry,retryCandidate;
    public bool CanRetryPage=>!sourceInvalid&&pageRetry is { } retry&&ReferenceEquals(Document,retry.Document);
    public int PageRetryCount {get;private set;}
    public Task RetryPageAsync()=>pageRetry is { } retry&&ReferenceEquals(Document,retry.Document)?ScheduleNavigation(async token=>
    {
        try
        {
            var origin=(ChapterIndex,PageIndex);retryCandidate=retry;if(BookPageCountError is not null)InvalidateBookPageNumbers();
            await NavigateCoreAsync(retry.Chapter,retry.Fragment,token,true);
            if(Scrolls)
            {
                if (ScrollPages && retry.Fragment is null) await ShowStripPageAsync(retry.Page,token,retry.Chapter);
                pageRetry=null;ViewChanged?.Invoke();return;
            }
            var page=retry.Page;
            if(retry.Fragment is {Length:>0} fragment&&engine is not null)
            {
                if(!int.TryParse(await engine.Value.InvokeReadingScript("window.__lazycatPages.pageForTarget("+System.Text.Json.JsonSerializer.Serialize("#"+fragment)+")"),out var measured))
                {SetTargetStatus(retry.Document.Spine[retry.Chapter]+"#"+fragment,ReadingTargetStatus.Invalid);await RestoreUsablePageAsync(origin,token);pageRetry=null;return;}
                page=measured;
            }
            await ShowPageAsync(page,token);await RefreshPeerAsync(token);
            SetTargetStatus(retry.Document.Spine[retry.Chapter]+(retry.Fragment is {Length:>0}?"#"+retry.Fragment:""),ReadingTargetStatus.None);ViewChanged?.Invoke();
        }
        catch(OperationCanceledException){}catch(Exception){RememberPageRetry();}
    }):Task.CompletedTask;
    private void RememberPageRetry()
    {if(Document is { } doc)pageRetry=retryCandidate is { } candidate&&ReferenceEquals(candidate.Document,doc)?candidate:(doc,ChapterIndex,PageIndex,null);ViewChanged?.Invoke();}
}
