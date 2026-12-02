using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void ProbeReaderBugs(string path, string output)
    {
        var text = "包豪斯\uf022大师和学生们.pdf　𠮷𡃁𰻞 日本語かな 한국어";
        using (var layout = GlyphSafeText.CreateLayout(text, Typeface.Default, 18, Brushes.Black, 800))
            foreach (var line in layout.TextLines)
                foreach (var run in line.TextRuns)
                {
                    var glyphs = run.GetType().GetProperty("GlyphRun")?.GetValue(run) as GlyphRun;
                    Console.WriteLine($"FONT RUN {run.GetType().Name}: {glyphs?.GlyphTypeface.FamilyName}, glyphs={glyphs?.GlyphInfos.Count}, missing={glyphs?.GlyphInfos.Count(info => info.GlyphIndex == 0)}");
                }
        foreach (var rune in text.EnumerateRunes().Distinct())
        {
            var found = FontManager.Current.TryMatchCharacter(rune.Value, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, null, null, out var face);
            Console.WriteLine($"GLYPH U+{rune.Value:X}: {found} {face.FontFamily}");
        }
        var window = new MainWindow(new RecentFilesStore(Path.Combine(output, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(output, "sort.json")), thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(output, "thumb.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(output, "theme.json")), playbackSettings: new PlaybackSettingsStore(Path.Combine(output, "play.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(output, "window.json")), locationProvider: () => [])
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            window.Show();
            var open = typeof(MainWindow).GetMethod("OpenFilePath", flags)!;
            Pump((Task)open.Invoke(window, [path])!, 120000); Layout(window, 1400, 1000); Pump(Task.Delay(500));
            Console.WriteLine("OPEN STATUS " + window.FindControl<TextBlock>("StatusText")!.Text);
            Console.WriteLine("TXT " + window.FindControl<TextReaderView>("TextView")!.IsVisible);
            Console.WriteLine("DOCUMENT " + (typeof(MainWindow).GetField("officePages", flags)!.GetValue(window) is not null));
            if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                typeof(MainWindow).GetMethod("ShowFolderView", flags)!.Invoke(window, null); Layout(window, 1400, 1000);
                var entries = (IEnumerable<FileEntry>)typeof(MainWindow).GetField("currentEntries", flags)!.GetValue(window)!;
                var grid = window.FindControl<FileGrid>("FileList")!;
                grid.Select(entries.First(entry => FileOrdering.PathComparer.Equals(entry.Location.FilePath, path)));
                grid.RevealReturnedSelection(); Layout(window, 1400, 1000); Pump(Task.Delay(500));
            }
            using var image = new RenderTargetBitmap(new PixelSize(1400, 1000)); window.Opacity = 1; image.Render(window); image.Save(Path.Combine(output, "reader.png")); window.Opacity = 0;
        }
        finally { window.Close(); }
    }
}
