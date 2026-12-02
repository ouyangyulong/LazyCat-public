using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using LazyCat.Core;

namespace LazyCat.Services;

// Immutable layout inputs let the background counter use the same formatter as
// the visible paper without reading controls from a worker thread.
public sealed record TextPageLayout(double Width,double Height,double Size,double LineHeight,string Font,decimal LetterSpacing,bool Vertical=false)
{
    public int Rows=>(int)Math.Floor((Vertical?Width:Height)/LineHeight);
    public TextLayout Create(string text,IBrush ink,int start=-1,int length=0,int? maxLines=null)=>GlyphSafeText.CreateLayout(text,
        new Typeface(Font=="系统默认"?FontFamily.Default:new FontFamily(Font)),Size,ink,Width,LineHeight,
        start,length,(double)LetterSpacing,maxLines??Rows+1);
    public static int EndCharacter(TextLayout layout,int length,int rows)
    {
        var take=Math.Min(rows,layout.TextLines.Count);
        return take==0?0:Math.Min(length,layout.TextLines[take-1].FirstTextSourceIndex+layout.TextLines[take-1].Length);
    }
}

// Only byte boundaries survive counting. All text/layouts are bounded and
// disposed per page. The table's actual capacity participates in the shared budget.
public sealed class TextPageIndex : IDisposable
{
    private readonly List<long> offsets=new(256);
    // Active-reader page numbers are required UI work, rather than optional prefetch.
    // Keep the hard budget and one-counter gate, but allow progress under background pressure.
    private readonly ResourceBudget.Reservation reservation=ResourceBudget.Shared.Reserve("text-page-index",256*sizeof(long));
    public int Count=>offsets.Count-1;
    public long Start(int page)=>offsets[Math.Clamp(page,0,Math.Max(0,Count-1))];
    public int PageAt(long position)
    {
        var found=offsets.BinarySearch(position);
        return Math.Clamp(found>=0?found:~found-1,0,Math.Max(0,Count-1));
    }
    public long RetainedBytes=>(long)offsets.Capacity*sizeof(long);
    private void Add(long position)
    {
        if(offsets.Count==offsets.Capacity)
        {
            var capacity=checked(offsets.Capacity*2);reservation.Resize((long)capacity*sizeof(long));offsets.Capacity=capacity;
        }
        offsets.Add(position);
    }
    public static async Task<TextPageIndex> BuildAsync(TextDocument document,TextPageLayout spec,Action<int>? progress,CancellationToken token)
    {
        if(spec.Rows<1)throw new InvalidOperationException("字号或行距超过一页可显示的高度，请调小后重试。");
        var result=new TextPageIndex();var clock=Stopwatch.StartNew();
        try
        {
            long position=document.PreambleBytes;result.Add(position);
            while(position<document.Length)
            {
                token.ThrowIfCancellationRequested();var next=position;
                for(var count=4096;count<=65536;count*=2)
                {
                    var text=await document.ReadPageWindowAsync(position,count,false,token).ConfigureAwait(false);
                    // A decoded first character may follow omitted malformed
                    // bytes. The first canonical page starts at that real byte.
                    if(result.offsets.Count==1)result.offsets[0]=text.StartByte;
                    if(text.Text.Length==0&&text.AtEnd){next=document.Length;break;}
                    using var budget=ResourceBudget.Shared.Reserve("text-page-measure",checked(4096L+text.Text.Length*128L));
                    using var layout=spec.Vertical?null:spec.Create(text.Text,Brushes.Black);
                    using var vertical=spec.Vertical?new TextVerticalLayout(text.Text,spec,spec.Rows+1):null;
                    token.ThrowIfCancellationRequested();var end=vertical?.EndCharacter(spec.Rows)??TextPageLayout.EndCharacter(layout!,text.Text.Length,spec.Rows);
                    var lines=vertical?.Columns.Count??layout!.TextLines.Count;
                    if(!text.AtEnd&&(lines<spec.Rows||end>=text.Text.Length))continue;
                    next=text.ByteAt(end);break;
                }
                if(next<=position)throw new InvalidOperationException("无法在当前版式下计算页码，请调整文字设置后重试。");
                position=next;if(result.offsets.Count==1&&result.offsets[0]==position)break;result.Add(position);
                if(clock.ElapsedMilliseconds>=200){progress?.Invoke((int)document.PercentAt(position));clock.Restart();}
            }
            token.ThrowIfCancellationRequested();document.ValidateSource();return result;
        }
        catch{result.Dispose();throw;}
    }
    public void Dispose()=>reservation.Dispose();
}
