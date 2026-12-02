using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private const double SpreadGap=8;
    private Size readingAreaSize;
    private bool primaryFixedArtwork;
    public bool Wide {get;private set;}
    public bool RightToLeft => Direction.SpineRight;
    public int DisplayPages {get;private set;}=1;
    public int LastVisiblePageIndex {get;private set;}
    public bool CanUseDouble=>Document is not null&&AllowsSpreadAt(ChapterIndex);
    private bool AllowsSpreadAt(int chapter)=>Document?.PresentationAt(chapter) is {Spread:not EpubSpread.None,Side:not EpubPageSide.Center};
    private int SlotsAt(int chapter) => Continuous ? 1 : PaginatedSlotsAt(chapter);
    private int PaginatedSlotsAt(int chapter)
    {
        var presentation=Document?.PresentationAt(chapter)??new();
        return Wide&&AllowsSpreadAt(chapter)
            &&(presentation.Spread!=EpubSpread.Landscape||readingAreaSize.Width>=readingAreaSize.Height)?2:1;
    }
    private Size PaperSizeAt(int chapter)
    {
        // Content fitting never changes the reader's outer paper region.
        // Comics and standalone illustrations share the same centered boundary
        // as ordinary EPUB; their native canvas scales inside that paper.
        var geometry = PaperGeometry(SlotsAt(chapter));
        return new(geometry.Width, Continuous ? Math.Max(1,Math.Floor(readingAreaSize.Height-32)) : geometry.Height);
    }
    private ReadingPaperGeometry PaperGeometry(int slots) => new ReadingViewportGeometry(readingAreaSize.Width,readingAreaSize.Height)
        .Inset(16,16).FitPaper(new(210,297),slots==2,SpreadGap,snap:true);
    private void ResizePaper(Size available,bool cancel=true)
    {
        var before=LayoutKey;var changed=readingAreaSize!=available;readingAreaSize=available;
        if(changed&&before!=LayoutKey)InvalidateBookPageNumbers();
        DisplayPages=SlotsAt(ChapterIndex);var size=ScrollPages
            ? new Size(Math.Max(1, Math.Floor(available.Width)), Math.Max(1, Math.Floor(available.Height)))
            : PaperSizeAt(ChapterIndex);
        if(cancel&&(Math.Abs(pageSurface.Width-size.Width)>.5||Math.Abs(pageSurface.Height-size.Height)>.5))InvalidateTurnForLayout();
        pageSurface.Width=size.Width;pageSurface.Height=size.Height;ArrangeLeafViews();
        if(changed&&ready&&!initializingLeaf)_=ScheduleLayout(true);
    }
    private Task layoutTransition=Task.CompletedTask;
    private readonly LatestWorkQueue layoutUpdates=new();
    private bool layoutNeedsReflow;
    private Task ScheduleLayout(bool reflow)
    {
        formatting=Document is not null;var revision=++formatRevision;
        layoutNeedsReflow|=reflow;
        appearanceWork.Cancel();
        var work=layoutUpdates.Replace(async token=>
        {
            // An already executing move settles its target. Pending moves wait
            // for the latest appearance + viewport and then use the new layout.
            var active=activeTurnBatch;
            await active.WaitAsync(token);
            if(navigationExecuting)await absoluteTransition.WaitAsync(token);
            try{await chapterTransition.WaitAsync(token);}
            catch(OperationCanceledException)when(!token.IsCancellationRequested){return;}
            token.ThrowIfCancellationRequested();
            await RefreshAppearanceAsync(layoutNeedsReflow);
            token.ThrowIfCancellationRequested();
            layoutNeedsReflow=false;
        });
        layoutTransition=SettleFormattingAsync(work,revision);ViewChanged?.Invoke();return layoutTransition;
    }
    public Task SetWideAsync(bool wide)
    {
        if(!Interaction.CanChangeLayout)return Task.CompletedTask;
        if(Wide==wide)return layoutTransition;
        var before=LayoutKey;InvalidateTurnForLayout();Wide=wide;forcedSolo=false;
        if(before!=LayoutKey)InvalidateBookPageNumbers();
        ResizePaper(readingAreaSize,false);
        return ScheduleLayout(true);
    }
    private bool SourceColumnsRightToLeft => Document?.RightToLeft == true;
    private string PaginationKey=>$"{Appearance.Font}/{Appearance.Size}/{Appearance.LineSpacing}/{Appearance.LetterSpacing}/{Appearance.PageMargin}/{overrideLineSpacing}/{overrideLetterSpacing}/{Appearance.Vertical}/{SourceColumnsRightToLeft}";
    private (Size Area,bool Wide,EpubDocument? Document)? measureInput;
    private string measureGeometry="";
    private string LayoutKey
    {
        get
        {
            var input=(readingAreaSize,Wide,Document);
            if(measureInput!=input)
            {
                measureInput=input;
                measureGeometry=Document is null?"":string.Join(";",Enumerable.Range(0,Document.Spine.Count)
                    .Select(i=>PaperGeometry(PaginatedSlotsAt(i))).Select(s=>$"{s.LeafWidth:R}/{s.Height:R}"));
            }
            return measureGeometry+"/"+PaginationKey;
        }
    }
    private async Task WaitViewportAsync(NativeWebView web,int chapter,CancellationToken token)
    {
        for(var i=0;i<150;i++)
        {
            token.ThrowIfCancellationRequested();var paper=LeafSizeAt(chapter);
            if(await web.InvokeReadingScript($"innerWidth==={(int)paper.Width}&&innerHeight==={(int)paper.Height}",token)=="true")return;
            await Task.Delay(20,token);
        }
        throw new TimeoutException("阅读视口尚未完成布局，未提交旧尺寸分页。");
    }
    private object PaginationSettings => new { slots=1,gap=0,rtl=SourceColumnsRightToLeft,leading=0,locked=false,key=PaginationKey,vertical=Appearance.Vertical };
    private Task<string?> ConfigurePaginationAsync(NativeWebView web,CancellationToken token=default) =>
        web.InvokeReadingScript("window.__lazycatPages.configure("+JsonSerializer.Serialize(PaginationSettings)+");true",token);
    private void ApplyPageState(JsonElement state)
    {
        PageIndex=state.GetProperty("index").GetInt32();PageCount=state.GetProperty("count").GetInt32();
        LastVisiblePageIndex=secondLeaf is { } next&&next.Chapter==ChapterIndex?next.Page:PageIndex;
        ArrangeLeafViews();
        IsImagePage=state.GetProperty("image").GetBoolean();
        primaryFixedArtwork=state.TryGetProperty("fixedArtwork",out var artwork)&&artwork.GetBoolean();
    }
    public Task TurnPhysicalAsync(int direction)=>TurnAsync(Direction.LogicalFromPhysical(direction));
}
