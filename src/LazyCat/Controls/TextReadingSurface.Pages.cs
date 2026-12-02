using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class TextReadingSurface
{
    public const double PaperGap=12;
    public bool DoublePage { get; private set; }
    private double PaperWidth => ScrollHorizontally ? scrollPaperSize.Width : Bounds.Width;
    public Rect LeftPaper => new(0, 0, Math.Max(1, DoublePage ? (PaperWidth - PaperGap) / 2 : PaperWidth),
        Math.Max(1, ScrollPages ? scrollPaperSize.Height : Bounds.Height));
    public Rect RightPaper => DoublePage?new(LeftPaper.Right+PaperGap,0,LeftPaper.Width,LeftPaper.Height):default;
    private bool FirstOnRight(bool vertical) => DoublePage && (vertical || PreferPageLeft);
    public Rect FirstPaper => FirstOnRight(pagedSpread?.Left.Owner.Geometry.Vertical ?? Appearance.Vertical) ? RightPaper : LeftPaper;
    public Rect SecondPaper => FirstOnRight(pagedSpread?.Left.Owner.Geometry.Vertical ?? Appearance.Vertical) ? LeftPaper : RightPaper;
    public bool CanTurnPrevious => Continuous ? Position > Document?.PreambleBytes || scrollTop > 0 : pagedSpread is { } s&&Document is { } d&&s.Left.Start>d.PreambleBytes;
    public bool CanTurnNext => Continuous ? Document is { BodyLength: > 0 } && !atTail : pagedSpread is { } s&&Document is { } d&&s.End<d.Length;
    public (long LeftStart,long LeftEnd,long RightStart,long RightEnd)? PageRanges => pagedSpread is { } s
        ? (s.Left.Start,s.Left.End,s.Right?.Start??s.End,s.Right?.End??s.End):null;
    // Historical Left/Right names below are logical first/second source pages;
    // FirstPaper/SecondPaper supply the independent physical sheet placement.
    public string LeftPageText=>pagedSpread?.Left.Text??"";
    public string RightPageText=>pagedSpread?.Right?.Text??"";
    internal bool HasReadablePage=>(Continuous ? scrollLayout is not null : pagedSpread is not null)&&resourceError is null;
    public event Action<int>? PageTurnRequested;
    public string? HighlightText {get;set;}
    private Spread? pagedSpread;
    private int spreadVersion;
    private readonly LinkedList<long> pastSpreads=[];
    private readonly LinkedList<long> futureSpreads=[];
    private int queuedTurns;
    private readonly LatestWorkQueue pagedReflows=new();
    private Task? turnTask;
    private Task? navigationTask;
    private int PagedRetainedCharacters => Continuous ? scrollWindow?.Text.Length ?? 0 :
        followingScrollSpreads.Append(pagedSpread).Append(precedingScrollSpread).Sum(s => s?.Owners.Sum(o => o.Window.Text.Length) ?? 0);
    private double PageWidth=>Math.Max(1,LeftPaper.Width-MarginSize*2);
    private double PageHeight=>Math.Max(1,LeftPaper.Height-MarginSize*2);
    private double PageLineHeight
    {
        get
        {
            var desired=FontSize*(double)Appearance.LineSpacing;
            var family=Appearance.Font=="系统默认"?FontFamily.Default:new FontFamily(Appearance.Font);
            if(FontManager.Current.TryGetGlyphTypeface(new Typeface(family),out var face))
                desired=Math.Max(desired,(Math.Abs((double)face.Metrics.Ascent)+Math.Max(0,face.Metrics.Descent+face.Metrics.LineGap))*FontSize/Math.Max(1,(int)face.Metrics.DesignEmHeight));
            return Math.Max(1,desired);
        }
    }
    private readonly record struct PageGeometry(double Width,double PaperHeight,double Size,double Height,string Font,decimal LetterSpacing,bool Vertical);
    private PageGeometry CurrentPageGeometry=>new(PageWidth,PageHeight,FontSize,PageLineHeight,Appearance.Font,Appearance.LetterSpacing,Appearance.Vertical);
    private sealed class PageOwner(TextWindow window,TextLayout layout,IDisposable budget,int maxLines,PageGeometry geometry) : IDisposable
    {
        public TextWindow Window {get;}=window;
        public TextLayout Layout {get;set;}=layout;
        public IDisposable Budget {get;set;}=budget;
        public int MaxLines {get;}=maxLines;
        public PageGeometry Geometry {get;}=geometry;
        public TextVerticalLayout? Vertical {get;set;}
        public int LineCount=>Vertical?.Columns.Count??Layout.TextLines.Count;
        public int LineStart(int i)=>Vertical is { } v?v.Columns[i].Start:Layout.TextLines[i].FirstTextSourceIndex;
        public int EndCharacter(int rows)=>Vertical?.EndCharacter(rows)??TextPageLayout.EndCharacter(Layout,Window.Text.Length,rows);
        public void Dispose(){Vertical?.Dispose();Layout.Dispose();Budget.Dispose();}
    }
    private sealed record Page(PageOwner Owner,int First,int Count,int Begin,int Finish)
    {
        public long Start=>Owner.Window.ByteAt(Begin);
        public long End=>Owner.Window.ByteAt(Finish);
        public string Text=>Owner.Window.Text[Begin..Finish];
    }
    private bool SpreadMatchesLayout=>pagedSpread is { } spread&&spread.Double==DoublePage&&spread.Left.Owner.Geometry==CurrentPageGeometry;
    private sealed class Spread(Page left,Page? right,bool doublePage) : IDisposable
    {
        public bool Double {get;}=doublePage;
        public Page Left {get;}=left;
        public Page? Right {get;}=right;
        public long End=>Right?.End??Left.End;
        public IReadOnlyList<PageOwner> Owners=>Right is { } r&&!ReferenceEquals(r.Owner,Left.Owner)?[Left.Owner,r.Owner]:[Left.Owner];
        public void Dispose(){foreach(var owner in Owners)owner.Dispose();}
    }
    public void SetDoublePage(bool doublePage)
    {
        if(DoublePage==doublePage)return;
        DoublePage=doublePage;layoutGeneration++;
        QueuePagedReflow();
        InvalidateVisual();
    }
    private void RequestPagedTurn(int direction)
    { if(PageTurnRequested is { } handler)handler(direction);else _=TurnPagesAsync(direction); }
    internal async Task TurnBatchesAsync(IReadOnlyList<int> batches)
    {
        if(ValidPageIndex is {Count:>0} index&&pagedSpread is { } spread)
        {
            var slots=DoublePage?2:1;var page=index.PageAt(spread.Left.Start);var original=page;
            foreach(var moves in batches)
                page=(int)Math.Clamp(page+(long)moves*slots,0,(index.Count-1)/slots*slots);
            if(page!=original)await NavigatePagedAsync(index.Start(page),false,default);
            return;
        }
        // Without an index, pagination may be necessary to resolve the target.
        // The view retains one preview and captures only the final result.
        foreach(var moves in batches)await TurnPagesAsync(moves);
    }
    public Task TurnPagesAsync(int direction)
    {
        if(Document is null||direction==0||spreadVersion!=request)return Task.CompletedTask;
        queuedTurns=(int)Math.Clamp((long)queuedTurns+direction,-int.MaxValue,int.MaxValue);
        if(turnTask is null||turnTask.IsCompleted)turnTask=RunTurnsAsync();
        return turnTask;
    }
    private async Task RunTurnsAsync()
    {
        var doc=Document;var version=request;var token=loading?.Token??default;
        if(doc is null)return;
        // A started turn settles before queued reflow captures its anchor. The
        // surface request invalidates replaced layouts; a merely queued style
        // change must not discard an already accepted navigation step.
        var commit=new ReadingResultCommit(()=>version==request&&ReferenceEquals(Document,doc),token);
        isLoading=true;
        try
        {
            while(queuedTurns!=0&&version==request&&ReferenceEquals(Document,doc))
            {
                var direction=Math.Sign(queuedTurns);queuedTurns-=direction;
                if(pagedSpread is not { } current)break;
                Spread? next=null;
                try
                {
                    if(ValidPageIndex is {Count:>0} index)
                    {
                        var page=index.PageAt(current.Left.Start);
                        var slots=DoublePage?2:1;
                        var moves=1L+Math.Abs((long)queuedTurns);
                        var target=(int)Math.Clamp(page+direction*moves*slots,0,(index.Count-1)/slots*slots);
                        queuedTurns=0;
                        if(target==page)break;
                        next=await ForwardSpread(doc,index.Start(target),token);
                        if(token.IsCancellationRequested||version!=request)return;
                    }
                    else if(direction>0)
                    {
                        if(current.End>=doc.Length){queuedTurns=0;break;}
                        var start=futureSpreads.Last?.Value??current.End;
                        next=await ForwardSpread(doc,start,token);
                        if(token.IsCancellationRequested||version!=request)return;
                        pastSpreads.AddLast(current.Left.Start);if(pastSpreads.Count>512)pastSpreads.RemoveFirst();
                        if(futureSpreads.Last is not null)futureSpreads.RemoveLast();
                    }
                    else
                    {
                        if(current.Left.Start<=doc.PreambleBytes){queuedTurns=0;break;}
                        next=pastSpreads.Last is { } known?await ForwardSpread(doc,known.Value,token):await BackwardSpread(doc,current.Left.Start,token);
                        if(token.IsCancellationRequested||version!=request)return;
                        futureSpreads.AddLast(current.Left.Start);if(futureSpreads.Count>512)futureSpreads.RemoveFirst();
                        if(pastSpreads.Last is not null)pastSpreads.RemoveLast();
                    }
                    if(!commit.TryCommit(()=>PublishSpread(next!,doc)))return;
                    next=null;
                }
                finally{next?.Dispose();}
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error){if(version==request){queuedTurns=0;if(error is ContentSourceChangedException)InvalidateTextSource();Notice?.Invoke("无法翻页："+error.Message);}}
        finally{if(version==request){isLoading=false;ViewChanged?.Invoke();}}
    }
    private void QueuePagedReflow()
    {
        // Coalesce grouping and its subsequent arrange before deciding whether
        // the single-paper geometry really changed. Keep the original table.
        if(!Continuous&&!sourceInvalid&&pageIndexGeometry!=CurrentPageGeometry){PageCountError=null;PageCountProgress=0;}
        if(Document is null||!Continuous&&SpreadMatchesLayout&&!reflowQueued)return;
        reflowQueued=true;
        _=pagedReflows.Replace(async token=>
        {
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Loaded);
            token.ThrowIfCancellationRequested();
            // Settle a move already handed to the surface before capturing the
            // reflow anchor. Later turns wait for this queue in PreparePagesAsync.
            if(turnTask is {IsCompleted:false} moving)await moving.WaitAsync(token);
            if(navigationTask is {IsCompleted:false} navigating)await navigating.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            var anchor=appearanceAnchor??(Position,atTail);
            await NavigateAsync(anchor.Item1,anchor.Item2,token);
            token.ThrowIfCancellationRequested();reflowQueued=false;
            PrepareFindPages();
            RefreshFindCursor();
        });
    }
    private Task NavigatePagedAsync(long position,bool tail,CancellationToken token)=>navigationTask=NavigatePagedCoreAsync(position,tail,token);
    internal async Task PreparePagesAsync()
    {
        var document=Document;
        await pagedReflows.WhenIdle;
        if(turnTask is {IsCompleted:false} moving)await moving;
        if(isLoading&&navigationTask is { } pending)await pending;
        if(!ReferenceEquals(Document,document))return;
        if(Document is not null&&(Continuous ? scrollGeometry != ScrollGeometry || scrollLayout is null : !SpreadMatchesLayout))
        {
            reflowQueued=false;
            await NavigateAsync(Position,atTail,default);
        }
    }
    private async Task NavigatePagedCoreAsync(long position,bool tail,CancellationToken token)
    {
        if(Document is not { } doc)return;
        loading?.Cancel();loading?.Dispose();loading=CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending=loading.Token;var version=++request;ResetPagedScroll(keepOffset: true);queuedTurns=0;turnTask=null;pastSpreads.Clear();futureSpreads.Clear();isLoading=true;
        var commit=new ReadingResultCommit(()=>version==request&&ReferenceEquals(doc,Document),pending);
        try
        {
            if(LeftPaper.Width<=MarginSize*2||Bounds.Height<=MarginSize*2)return;
            EnsurePageNumbers();Notice?.Invoke("正在分页…");
            Spread spread;
            if(ValidPageIndex is {Count:>0} index)
            {
                var page=tail?index.Count-1:index.PageAt(position);if(DoublePage)page-=page%2;
                spread=await ForwardSpread(doc,index.Start(page),pending);
            }
            else spread=tail?await BackwardSpread(doc,doc.Length,pending):await ForwardSpread(doc,position,pending);
            if(!commit.TryCommit(spread,ready=>PublishSpread(ready,doc),rejected=>rejected.Dispose()))return;
            Notice?.Invoke((DoublePage?"双页阅读 · ":"单页阅读 · ")+doc.EncodingLabel);
        }
        catch(OperationCanceledException){}
        catch(Exception error){if(version==request){resourceError=error.Message;if(error is ContentSourceChangedException)InvalidateTextSource();InvalidateVisual();Notice?.Invoke("无法分页："+error.Message);}}
        finally{if(version==request){isLoading=false;ViewChanged?.Invoke();}}
    }
    private void PublishSpread(Spread spread,TextDocument doc, bool scroll = false)
    {
        if (!scroll) ResetPagedScroll();
        var previous=pagedSpread;pagedSpread=spread;spreadVersion=request;Position=spread.Left.Start;
        atTail=doc.BodyLength>0&&spread.End>=doc.Length;resourceError=null;
        if (!scroll) previous?.Dispose();
        InvalidateVisual();ViewChanged?.Invoke();
        if (ScrollPages) StartPageScroll();
    }
    private PageOwner CreateOwner(TextWindow text,int maxLines,TextPageLayout? layout=null)
    {
        var spec=layout??PageSpec;
        var reservation=ResourceBudget.Shared.Reserve("text-layout",checked(4096L+text.Text.Length*(spec.Vertical?2048L:128L)));
        try
        {
            var range=PageHighlight(text);
            var result=spec.Create(spec.Vertical?"":text.Text,DarkPaper?darkInk:Brushes.Black,range.Start,range.Length,maxLines);
            try{return new(text,result,reservation,maxLines,CurrentPageGeometry){Vertical=spec.Vertical?new TextVerticalLayout(text.Text,spec,maxLines):null};}
            catch{result.Dispose();throw;}
        }
        catch{reservation.Dispose();throw;}
    }
    private (int Start,int Length) PageHighlight(TextWindow text)
    {
        if(Highlight is not {Length:>0} match)return(-1,0);
        // Match lengths are UTF-16; determine its relative start even when the match begins on the preceding page.
        if(match.Position>=text.StartByte&&match.Position<=text.ByteAt(text.Text.Length))
        {
            var start=text.CharacterAt(match.Position);
            return(start,Math.Min(match.Length,text.Text.Length-start));
        }
        if(match.Position<text.StartByte&&HighlightEndByte is { } end&&end>text.StartByte)
            return(0,text.CharacterAt(Math.Min(end,text.ByteAt(text.Text.Length))));
        return(-1,0);
    }
    private async Task<Page> ForwardPage(TextDocument doc,long start,CancellationToken token,TextPageLayout? layout=null)
    {
        var spec=layout??PageSpec;
        var rows=spec.Rows;
        if(rows<1)throw new InvalidOperationException("字号或行距超过一页可显示的高度，请调小后重试。");
        for(var count=4096;count<=65536;count*=2)
        {
            var text=await doc.ReadPageWindowAsync(start,count,false,token);token.ThrowIfCancellationRequested();
            var owner=CreateOwner(text,rows+1,spec);
            var take=Math.Min(rows,owner.LineCount);
            var finish=owner.EndCharacter(rows);
            if(!text.AtEnd&&(take<rows||finish>=text.Text.Length)){owner.Dispose();continue;}
            return new(owner,0,take,0,finish);
        }
        throw new InvalidOperationException("此排版单页文字量过大，请增大字号或缩小阅读区。");
    }
    private async Task<Spread> ForwardSpread(TextDocument doc,long start,CancellationToken token)
    {
        var left=await ForwardPage(doc,start,token);
        try
        {
            if(!DoublePage||left.End>=doc.Length)return new(left,null,DoublePage);
            var right=await ForwardPage(doc,left.End,token);return new(left,right,DoublePage);
        }
        catch{left.Owner.Dispose();throw;}
    }
    private async Task<Spread> BackwardSpread(TextDocument doc,long end,CancellationToken token,
        TextPageLayout? layout=null,bool? doublePage=null)
    {
        var spec=layout??PageSpec;
        var wide=doublePage??DoublePage;
        var rows=spec.Rows;
        if(rows<1)throw new InvalidOperationException("字号或行距超过一页高度。");
        for(var count=8192;count<=65536;count*=2)
        {
            var text=await doc.ReadPageWindowAsync(end,count,true,token);token.ThrowIfCancellationRequested();
            var owner=CreateOwner(text,0,spec);
            var real=owner.LineCount;while(real>0&&owner.LineStart(real-1)>=text.Text.Length)real--;
            var totalRows=rows*(wide?2:1);
            if(real<totalRows&&text.StartByte>doc.PreambleBytes){owner.Dispose();continue;}
            var first=Math.Max(0,real-totalRows);var leftCount=Math.Min(rows,real-first);var rightCount=real-first-leftCount;
            int Begin(int line)=>line<owner.LineCount?Math.Min(text.Text.Length,owner.LineStart(line)):text.Text.Length;
            var left=new Page(owner,first,leftCount,Begin(first),rightCount>0?Begin(first+leftCount):text.Text.Length);
            var right=rightCount>0?new Page(owner,first+leftCount,rightCount,Begin(first+leftCount),text.Text.Length):null;
            return new(left,right,wide);
        }
        throw new InvalidOperationException("无法在当前资源预算内定位上一组文字。");
    }
    private void RebuildPageHighlights()
    {
        if(pagedSpread is null)return;
        if (ScrollPages) ResetPagedScroll(keepOffset: true);
        if(pagedSpread.Left.Owner.Geometry!=CurrentPageGeometry){QueuePagedReflow();return;}
        try
        {
            foreach(var owner in pagedSpread.Owners)
            {
                var next=CreateOwner(owner.Window,owner.MaxLines);
                owner.Vertical?.Dispose();owner.Layout.Dispose();owner.Budget.Dispose();owner.Layout=next.Layout;owner.Budget=next.Budget;owner.Vertical=next.Vertical;
            }
        }
        catch(ResourceLimitException error){Notice?.Invoke(error.Message);}
        InvalidateVisual();
        if (ScrollPages) StartPageScroll();
    }
    private IReadOnlyList<Rect> PagedHighlightRectangles()
    {
        var result=new List<Rect>();if(pagedSpread is null)return result;
        Add(pagedSpread.Left,FirstPaper);if(pagedSpread.Right is { } right)Add(right,SecondPaper);
        return result;
        void Add(Page page,Rect bounds)
        {
            var range=PageHighlight(page.Owner.Window);if(range.Length<=0)return;
            if(page.Owner.Vertical is { } vertical)
            {
                foreach(var (cell,box) in vertical.Cells(page.First,page.Count,bounds.Deflate(MarginSize)))
                    if(cell.Start<range.Start+range.Length&&cell.Start+cell.Length>range.Start)result.Add(box);
                return;
            }
            var y=bounds.Top+MarginSize;
            for(var i=page.First;i<page.First+page.Count;i++)
            {
                var line=page.Owner.Layout.TextLines[i];var start=Math.Max(range.Start,line.FirstTextSourceIndex);
                var end=Math.Min(range.Start+range.Length,line.FirstTextSourceIndex+line.Length);
                if(end>start)foreach(var box in line.GetTextBounds(start,end-start))
                    if(box.Rectangle.Width>0)result.Add(box.Rectangle.Translate(new Vector(bounds.Left+MarginSize,y)));
                y+=line.Height;
            }
        }
    }
    private void RenderPaged(DrawingContext context)
    {
        context.FillRectangle(CurrentPaperBrush,LeftPaper);if(DoublePage)context.FillRectangle(CurrentPaperBrush,RightPaper);
        if(resourceError is { } error)
        {
            context.DrawText(new FormattedText(error,System.Globalization.CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                Typeface.Default,14,DarkPaper?darkInk:Brushes.Black){MaxTextWidth=PageWidth},new Point(MarginSize,MarginSize));return;
        }
        if(pagedSpread is { } spread) DrawSpread(context, spread, default, false);
    }
    private void DrawSpread(DrawingContext context, Spread spread, Vector offset, bool border)
    {
        var left = LeftPaper.Translate(offset);
        var right = RightPaper.Translate(offset);
        var vertical = spread.Left.Owner.Geometry.Vertical;
        var firstOnRight = FirstOnRight(vertical);
        var first = firstOnRight ? right : left;
        var second = firstOnRight ? left : right;
        if (border)
        {
            context.DrawRectangle(CurrentPaperBrush, ScrollPaperEdge, left.Deflate(.5));
            if (DoublePage) context.DrawRectangle(CurrentPaperBrush, ScrollPaperEdge, right.Deflate(.5));
        }
        Draw(spread.Left, first);
        DrawPaperPageNumber(context, spread.Left, first, DoublePage && !firstOnRight);
        if (spread.Right is { } companion)
        {
            Draw(companion, second);
            DrawPaperPageNumber(context, companion, second, firstOnRight);
        }
        void Draw(Page page,Rect paperBounds)
        {
            var area=paperBounds.Deflate(MarginSize);using var clip=context.PushClip(area);var y=area.Top;
            var range=PageHighlight(page.Owner.Window);
            var selection=SelectionIn(page.Owner.Window);
            if(page.Owner.Vertical is { } vertical)
            {
                vertical.Draw(context,page.Owner.Window.Text,page.First,page.Count,area,DarkPaper?darkInk:Brushes.Black,
                    range.Start,range.Length,matchBackground,selection.Start,selection.Length,findSelectionBrush);return;
            }
            for(var i=page.First;i<page.First+page.Count;i++)
            {
                var line=page.Owner.Layout.TextLines[i];
                DrawSearchTextLine(context, line, new Point(area.Left, y), range, selection);
                y+=line.Height;
            }
        }
    }
    private static void DrawSearchTextLine(DrawingContext context, TextLine line, Point origin,
        (int Start, int Length) match, (int Start, int Length) selection)
    {
        Fill(match, matchBackground);
        Fill(selection, findSelectionBrush);
        line.Draw(context, origin);

        void Fill((int Start, int Length) range, IBrush brush)
        {
            if (range.Length <= 0) return;
            var from = Math.Max(range.Start, line.FirstTextSourceIndex);
            var to = Math.Min(range.Start + range.Length, line.FirstTextSourceIndex + line.Length);
            if (to > from)
                foreach (var box in line.GetTextBounds(from, to - from))
                    context.FillRectangle(brush, box.Rectangle.Translate(new Vector(origin.X, origin.Y)));
        }
    }
    private void ClearPaged()
    {
        ResetPagedScroll();
        pagedSpread?.Dispose();pagedSpread=null;pastSpreads.Clear();futureSpreads.Clear();queuedTurns=0;turnTask=null;navigationTask=null;
    }
}
