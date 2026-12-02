using LazyCat.Services;
using LazyCat.Core;
using Avalonia;
using Avalonia.Media;
using System.Globalization;

namespace LazyCat.Controls;

public sealed partial class TextReadingSurface
{
    private string? PaperPageNumber(Page page)
    {
        // The retained spread can still belong to the preceding layout while a
        // reflow is preparing. Never label it with the new layout's page table.
        if(resourceError is not null||page.Owner.Geometry!=CurrentPageGeometry||page.Start>=page.End
            ||ValidPageIndex is not {Count:>0} index||Document is not { } document)return null;
        var number=index.PageAt(page.Start);
        if(index.Start(number)!=page.Start||page.End!=(number+1<index.Count?index.Start(number+1):document.Length))return null;
        return new ReadingPageChrome(true).Label(number+1);
    }
    private void DrawPaperPageNumber(DrawingContext context,Page page,Rect paper,bool outerLeft)
    {
        if(PaperPageNumber(page) is not { } label)return;
        ReadingPaperNumberRenderer.Draw(context,label,paper,MarginSize,outerLeft,DarkPaper);
    }

    private static readonly ResourceLoadGate pageCounterGate=new(1);
    private bool pageNumbersEnabled;
    private bool sourceInvalid;
    private void InvalidateTextSource(){sourceInvalid=true;ClearPageNumbers();PageCountError="文件内容已改变，请刷新后重试。";}
    internal string PageCountStage {get;private set;}="idle";
    private TextPageIndex? pageIndex;
    private TextDocument? pageIndexDocument;
    private PageGeometry? pageIndexGeometry;
    private readonly LatestOperationScope pageIndexOperations = new();
    public int PageCountProgress {get;private set;}
    public string? PageCountError {get;private set;}
    public int? TotalPages=>ValidPageIndex?.Count;
    public int? CurrentPage=>PageNumberAt(Position);
    public int? LastVisiblePage=>pagedSpread is {Right:{ } right}?PageNumberAt(right.Start):CurrentPage;
    public long PageIndexBytes=>ValidPageIndex?.RetainedBytes??0;
    private TextPageIndex? ValidPageIndex=>!Continuous&&!sourceInvalid&&ReferenceEquals(pageIndexDocument,Document)&&pageIndexGeometry==CurrentPageGeometry?pageIndex:null;
    private TextPageLayout PageSpec=>new(PageWidth,PageHeight,FontSize,PageLineHeight,Appearance.Font,Appearance.LetterSpacing,Appearance.Vertical);
    public int? PageNumberAt(long position)=>ValidPageIndex is {Count:>0} index?index.PageAt(position)+1:null;
    public void EnablePageNumbers()
    {pageNumbersEnabled=true;EnsurePageNumbers();}
    public Task NavigateToPageAsync(int number,CancellationToken token=default)=>ValidPageIndex is {Count:>0} index
        ?NavigateAsync(index.Start(Math.Clamp(number,1,index.Count)-1),false,token):Task.CompletedTask;
    private void ClearPageNumbers()
    {
        pageIndexOperations.Cancel();
        pageIndex?.Dispose();pageIndex=null;pageIndexGeometry=null;pageIndexDocument=null;PageCountProgress=0;PageCountError=null;PageCountStage="idle";
    }
    private void EnsurePageNumbers()
    {
        if(Continuous||sourceInvalid||!pageNumbersEnabled||Document is not { } document||PageWidth<=0||PageHeight<=0)return;
        var geometry=CurrentPageGeometry;
        if(ReferenceEquals(pageIndexDocument,document)&&pageIndexGeometry==geometry)return;
        ClearPageNumbers();pageIndexDocument=document;pageIndexGeometry=geometry;
        var operation=pageIndexOperations.Begin();
        _=CountPagesAsync(document,PageSpec,operation);ViewChanged?.Invoke();
    }
    private async Task CountPagesAsync(TextDocument document,TextPageLayout spec,LatestOperationScope.Operation operation)
    {
        var token=operation.Token;
        void Stage(string value){if(pageIndexOperations.IsCurrent(operation))PageCountStage=value;}
        TextPageIndex? result=null;
        try
        {
            // Coalesce resize/typography changes before starting a full pass.
            using var urgency=ContentWorkScheduler.Use(ContentWorkPriority.Background);
            Stage("delay");await Task.Delay(250,token);
            Stage("gate");
            var progress=new Progress<int>(percent=>
            {
                if(!pageIndexOperations.CanPublish(operation)||pageIndex is not null)return;
                PageCountProgress=percent;ViewChanged?.Invoke();
            });
            using (await pageCounterGate.EnterAsync(token))
            {
                Stage("build");
                result=await Task.Run(()=>TextPageIndex.BuildAsync(document,spec,p=>((IProgress<int>)progress).Report(p),token),token);
            }
            Stage("publish");token.ThrowIfCancellationRequested();
            if(!pageIndexOperations.CanPublish(operation)||!ReferenceEquals(Document,document)||pageIndexGeometry!=CurrentPageGeometry)return;
            // An in-flight turn/jump owns its visible page until it finishes.
            Stage("waiting-visible-page");
            while(isLoading)
            {
                var pending=turnTask is {IsCompleted:false}?turnTask:navigationTask;
                if(pending is null||pending.IsCompleted)break;
                await pending;token.ThrowIfCancellationRequested();
            }
            if(!pageIndexOperations.CanPublish(operation)||pageIndexGeometry!=CurrentPageGeometry)return;
            pageIndex=result;result=null;PageCountProgress=100;Stage("ready");
            if (pageIndex.Count > 0 && pagedSpread is { } spread)
            {
                var samePages = ScrollPages && PaperPageNumber(spread.Left) is not null
                    && (spread.Right is null || PaperPageNumber(spread.Right) is not null);
                if (samePages) InvalidateVisual();
                else await NavigatePagedAsync(Position,atTail,token);
            }
            ViewChanged?.Invoke();
        }
        catch(OperationCanceledException)
        {
            if(pageIndexOperations.CanPublish(operation))
            {
                Stage("cancelled");PageCountError="分页任务意外中止，请重新打开书籍或调整文字设置后重试。";
                Notice?.Invoke(PageCountError);ViewChanged?.Invoke();
            }
        }
        catch(Exception error)
        {
            if(pageIndexOperations.CanPublish(operation))
            {Stage("error");PageCountError=error.Message;Notice?.Invoke("页码计算未完成："+error.Message);ViewChanged?.Invoke();}
        }
        // The visible page loader can still be linked to this layout operation.
        // Keep its lifetime until reflow/clear, just like the retained page index.
        finally{result?.Dispose();}
    }
}
