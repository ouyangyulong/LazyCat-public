using System.Reflection;
using System.Text;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using LazyCat.Controls;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckTextAppearance(string fixture)
    {
        var path = Path.Combine(fixture, "highlight.txt");
        const string prefix = "𠮷😀 前面的正文 "; const string keyword = "查找关键词";
        File.WriteAllText(path, prefix + keyword + " 后面的正文\n" + string.Concat(Enumerable.Repeat("持续阅读的文字。", 3000)), new UTF8Encoding(false));
        var hash = SHA256.HashData(File.ReadAllBytes(path));
        var view = new TextReaderView();
        var host = new Window { Width = 700, Height = 800, Content = view, RequestedThemeVariant = ThemeVariant.Light,
            Position = new PixelPoint(-20000, -20000), ShowInTaskbar = false, Opacity = 0 };
        var boundsMethod = typeof(TextReadingSurface).GetMethod("HighlightRectangles", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Rect[] Bounds() => ((IReadOnlyList<Rect>)boundsMethod.Invoke(view.Surface, null)!).ToArray();
        void Snapshot(string name)
        {
            using var image = new RenderTargetBitmap(new PixelSize(700, 800));
            host.Opacity = 1; image.Render(host); image.Save(Path.Combine(fixture, name)); host.Opacity = 0;
        }
        try
        {
            host.Show(); Layout(host, 700, 800);
            var opening = TextDocument.OpenAsync(path, "auto", default); Pump(opening);
            Pump(view.OpenAsync(opening.Result, false, 0, default)); Layout(host, 700, 800);
            var paper = (Grid)view.Surface.Parent!;
            var area = (Grid)paper.Parent!;
            var scroll = area.Children.OfType<ScrollBar>().Single();
            void CheckScrollbar(string mode) => Check(scroll.Parent == area && scroll.TranslatePoint(default, area)!.Value.X >= paper.Bounds.Right
                && Math.Abs((paper.Bounds.Width-(view.Wide?TextReadingSurface.PaperGap:0)) / paper.Bounds.Height - (view.Wide ? 420d / 297 : 210d / 297)) < .01,
                "TXT scrollbar stays outside the proportionate paper: " + mode);
            CheckScrollbar("portrait");
            view.SetWide(true); Layout(host, 700, 800); WaitUntil(()=>!view.Interaction.Formatting&&!view.Surface.IsLoading);CheckScrollbar("landscape");
            host.Width = 500; Layout(host, 500, 800); CheckScrollbar("resized landscape");
            host.Width = 700; view.SetWide(false); Layout(host, 700, 800);
            WaitUntil(()=>!view.Interaction.Formatting&&!view.Surface.IsLoading);
            scroll.Value = 65; WaitUntil(() => !view.Surface.IsLoading && view.Percent > 60);
            Check(view.Percent > 60, "TXT external scrollbar still seeks through the original text");
            Pump(view.JumpAsync(0));
            view.FindInput.Text = keyword; Pump(view.FindAsync(false));
            var boxes = Bounds();
            using var expected = new TextLayout(keyword, Typeface.Default, view.Surface.FontSize, Brushes.Black);
            Check(boxes.Length == 1 && Math.Abs(boxes[0].Width - expected.Width) < 2,
                "TXT highlight width matches the keyword rather than the entire line");
            Check(boxes[0].X >= 24 && boxes[0].Right < view.Surface.Bounds.Width - 24,
                "TXT highlight excludes text both before and after the match");
            Snapshot("keyword-light.png");
            var position = view.Surface.Position; var percent = view.Percent; var highlight = view.Surface.Highlight;
            var ranges = view.Surface.PageRanges;
            host.RequestedThemeVariant = ThemeVariant.Dark; Pump(Task.Delay(50));
            Check(paper.Background is ISolidColorBrush brush && brush.Color == Color.Parse("#202124"),
                "TXT dark mode changes the entire paper with its scrollbar outside");
            Check(view.Surface.ActualThemeVariant == ThemeVariant.Dark && view.Surface.Position == position && view.Percent == percent
                && view.Surface.PageRanges == ranges && view.Surface.Highlight == highlight,
                "Switching TXT theme preserves byte position, page ranges and search selection");
            Check(Bounds().SequenceEqual(boxes), "Dark mode retains the exact keyword highlight geometry");
            Snapshot("keyword-dark.png");
            host.RequestedThemeVariant = ThemeVariant.Light; Pump(Task.Delay(50));
            Check(paper.Background == Brushes.White && view.Surface.Position == position,
                "TXT returns to light paper without changing progress");

            // A long keyword crosses visual wraps. The supplementary characters
            // in the prefix also exercise byte-to-UTF-16 selection conversion.
            view.FindInput.Text = keyword + " 后面的正文\n" + string.Concat(Enumerable.Repeat("持续阅读的文字。", 8));
            Pump(view.FindAsync(false)); Layout(host, 700, 800);
            var wrapped = Bounds();
            Check(wrapped.Select(rect => rect.Y).Distinct().Count() >= 2 && wrapped.All(rect => rect.Width <= view.Surface.Bounds.Width - 48 + .1),
                "TXT multi-line keywords highlight only each intersecting text segment");
            Snapshot("keyword-wrapped.png");
            view.SetZoom(1.5); Layout(host, 700, 800);WaitUntil(()=>!view.Interaction.Formatting&&!view.Surface.IsLoading);
            WaitUntil(()=>!view.Surface.IsLoading);
            Check(Bounds().Length > 1 && view.Surface.Highlight is not null, "TXT keyword highlight reflows with font size");
            Pump(view.JumpAsync(75));
            var scrolled = view.Percent; host.RequestedThemeVariant = ThemeVariant.Dark; Pump(Task.Delay(50));
            Check(view.Percent == scrolled, "Dark mode preserves a remote large-text reading position");
            var readingMode = typeof(TextReaderView).GetMethod("SetReadingModeAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Pump((Task)readingMode.Invoke(view, [true, false, false, null])!);
            Layout(host, 700, 800);
            Pump(view.JumpAsync(0));
            view.ShowFind();
            view.FindInput.Text = keyword;
            Pump(view.FindAsync(false));
            bool HasPaintedHighlight()
            {
                using var image = new RenderTargetBitmap(PixelSize.FromSize(view.Surface.Bounds.Size, 1));
                image.Render(view.Surface);
                using var stream = new MemoryStream();
                image.Save(stream); stream.Position = 0;
                using var pixels = SkiaSharp.SKBitmap.Decode(stream);
                var yellow = SkiaSharp.SKColor.Parse("#FFD400");
                return pixels.Pixels.Contains(yellow);
            }
            Check(view.Continuous && view.Surface.Highlight is not null && HasPaintedHighlight(),
                "Continuous TXT paints the match on the visible source line");
            var hitText = typeof(TextReadingSurface).GetMethod("FindTextAt", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var margin = (double)view.Surface.Appearance.PageMargin;
            Check(hitText.Invoke(view.Surface, [new Point(margin + 3, margin + 5)]) is long,
                "Continuous TXT can hit-test actual text in the matched viewport");
            var continuousPosition = view.Surface.Position;
            view.HideFind();
            Check(view.Surface.Position == continuousPosition && view.Surface.Highlight is null && !HasPaintedHighlight(),
                "Closing continuous TXT search clears its paint without scrolling the text");
            Pump((Task)readingMode.Invoke(view, [false, false, false, null])!);
            view.SetVertical(true);
            Layout(host, 700, 800);
            WaitUntil(() => !view.Surface.IsLoading && view.Interaction.CanNavigate);
            Pump(view.JumpAsync(0));
            view.ShowFind();
            Pump(view.FindAsync(false));
            var rightColumn = view.Surface.FirstPaper.Right - margin - 3;
            Check(hitText.Invoke(view.Surface, [new Point(rightColumn, margin + 5)]) is long,
                "Vertical TXT uses the actual right-to-left column cells for selection");
            view.HideFind();
            Check(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(hash), "TXT theme and precise highlighting leave source bytes unchanged");
        }
        finally { view.Clear(); host.Close(); }
    }
}
