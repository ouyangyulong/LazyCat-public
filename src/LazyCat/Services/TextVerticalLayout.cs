using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace LazyCat.Services;

// Source indices remain UTF-16 indices in the original TextWindow. Front-page
// rendering and the background page counter share these exact column breaks.
public sealed class TextVerticalLayout : IDisposable
{
    public sealed record Cell(int Start, int Length);
    public sealed record Column(int Start, int End, IReadOnlyList<Cell> Cells);
    public IReadOnlyList<Column> Columns { get; }
    private readonly Dictionary<string, TextLayout> glyphs = new();
    private readonly Dictionary<string, (FormattedText Text, Rect Ink)> punctuation = new();
    private readonly TextPageLayout spec;
    public TextVerticalLayout(string text, TextPageLayout spec, int maxColumns = 0)
    {
        this.spec = spec;
        var columns = new List<Column>();
        var capacity = (int)Math.Floor((spec.Height + (double)spec.LetterSpacing) / (spec.Size + (double)spec.LetterSpacing));
        if (capacity < 1 || spec.Rows < 1) throw new InvalidOperationException("字号或间距超过一页可显示的范围，请调小后重试。");
        var position = 0;
        while (position < text.Length && (maxColumns == 0 || columns.Count < maxColumns))
        {
            var start = position;
            var cells = new List<Cell>();
            while (position < text.Length && cells.Count < capacity)
            {
                var length = StringInfo.GetNextTextElementLength(text, position);
                if (text[position] is '\r' or '\n')
                {
                    position += text[position] == '\r' && position + 1 < text.Length && text[position + 1] == '\n' ? 2 : 1;
                    break;
                }
                cells.Add(new(position, length)); position += length;
            }
            // Move a trailing opening bracket or the character preceding a
            // closing mark to the next column. No source text is substituted.
            if (position < text.Length && text[position] is not ('\r' or '\n') && cells.Count == capacity && cells.Count > 1
                && ("，。、；：？！）》】〕〉」』〗’”".Contains(text[position]) || "（《【〔〈「『〖‘“".Contains(text[cells[^1].Start])))
            {
                position = cells[^1].Start; cells.RemoveAt(cells.Count - 1);
            }
            columns.Add(new(start, position, cells));
        }
        Columns = columns;
    }
    public int EndCharacter(int columns) => Columns.Count == 0 ? 0 : Columns[Math.Min(columns, Columns.Count) - 1].End;
    private static string Display(string value) => LazyCat.Core.ReadingVerticalPunctuation.Quotes.TryGetValue(value,out var quote)?quote:value switch
    {
        "，" => "︐", "、" => "︑", "。" => "︒", "：" => "︓", "；" => "︔", "！" => "︕", "？" => "︖",
        "（" => "︵", "）" => "︶", "｛" => "︷", "｝" => "︸", "〔" => "︹", "〕" => "︺",
        "【" => "︻", "】" => "︼", "《" => "︽", "》" => "︾", "〈" => "︿", "〉" => "﹀",
        "…" => "︙", "—" => "︱", _ => value
    };
    public IEnumerable<(Cell Cell, Rect Bounds)> Cells(int first, int count, Rect area)
    {
        for (var c = first; c < Math.Min(Columns.Count, first + count); c++)
        {
            var x = area.Right - spec.LineHeight * (c - first + 1);
            var row = 0;
            foreach (var cell in Columns[c].Cells)
                yield return (cell, new Rect(x, area.Top + row++ * (spec.Size + (double)spec.LetterSpacing), spec.LineHeight, spec.Size));
        }
    }
    public void Draw(DrawingContext context, string source, int first, int count, Rect area, IBrush ink, int highlightStart, int highlightLength, IBrush highlight,
        int selectionStart=0,int selectionLength=0,IBrush? selectionBrush=null)
    {
        foreach (var (cell, box) in Cells(first, count, area))
        {
            var selected = highlightLength > 0 && cell.Start < highlightStart + highlightLength && cell.Start + cell.Length > highlightStart;
            if (selected) context.FillRectangle(highlight, box);
            if (selectionBrush is not null && selectionLength > 0 && cell.Start < selectionStart + selectionLength
                && cell.Start + cell.Length > selectionStart) context.FillRectangle(selectionBrush, box);
            var value = Display(source.Substring(cell.Start, cell.Length));
            // Palette changes rebuild the owner, so a cache only borrows one ink.
            var key = (selected ? "1" : "0") + value;
            if(value.Length==1&&"︐︑︒︓︔︕︖︵︶︷︸︹︺︻︼︽︾︿﹀﹁﹂﹃﹄︙︱".Contains(value[0]))
            {
                if(!punctuation.TryGetValue(key,out var mark))
                {
                    var face=new Typeface(spec.Font=="系统默认"?FontFamily.Default:new FontFamily(spec.Font));
                    var text=new FormattedText(GlyphSafeText.ForLayout(value),CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                        face,spec.Size,selected?Brushes.Black:ink);
                    mark=(text,text.BuildGeometry(default)?.Bounds??default);punctuation.Add(key,mark);
                }
                // Font baselines and advance widths are not the visible mark:
                // align its ink inside one square cell, not the column leading.
                var square=new Rect(box.Center.X-spec.Size/2,box.Top,spec.Size,spec.Size);
                var x=square.Center.X-mark.Ink.Width/2;
                var y=square.Center.Y-mark.Ink.Height/2;
                var inset=spec.Size*.06;
                if("︐︑︒︓︔︕︖".Contains(value[0]))
                {x=square.Right-inset-mark.Ink.Width;y=square.Top+inset;}
                else if("︵︷︹︻︽︿﹁﹃".Contains(value[0]))y=square.Bottom-inset-mark.Ink.Height;
                else if("︶︸︺︼︾﹀﹂﹄".Contains(value[0]))y=square.Top+inset;
                context.DrawText(mark.Text,new Point(x-mark.Ink.X,y-mark.Ink.Y));
                continue;
            }
            if (!glyphs.TryGetValue(key, out var layout))
            {
                var face = new Typeface(spec.Font == "系统默认" ? FontFamily.Default : new FontFamily(spec.Font));
                layout = GlyphSafeText.CreateLayout(value, face, spec.Size, selected ? Brushes.Black : ink, double.PositiveInfinity, spec.Size);
                glyphs.Add(key, layout);
            }
            layout.Draw(context, new Point(box.X + (box.Width - layout.WidthIncludingTrailingWhitespace) / 2, box.Y));
        }
    }
    public void Dispose() { foreach (var layout in glyphs.Values) layout.Dispose(); glyphs.Clear();punctuation.Clear(); }
}
