using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckPdfPageTreeRepair(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "broken-page-tree")).FullName;
        var path = Path.Combine(area, "missing-reference.pdf");
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 3 /Kids [3 0 R 99 0 R 4 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /Resources <<>> >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /Resources <<>> >>"
        };
        var source = new StringBuilder("%PDF-1.7\n"); var offsets = new List<int> { 0 };
        for (var i = 0; i < objects.Length; i++)
        { offsets.Add(source.Length); source.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        var xref = source.Length; source.Append($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) source.Append($"{offset:D10} 00000 n \n");
        source.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(path, source.ToString(), Encoding.ASCII);
        var original = File.ReadAllBytes(path);
        var open = OfficeDocumentPages.OpenPdfAsync(path, null, default); Pump(open, 30000);
        using (var pages = open.Result)
        {
            Check(OperatingSystem.IsMacOS() ? pages.Sizes.Count == 2 && pages.RestoredPageReferences == 1 : pages.Sizes.Count == 3,
                "Quartz normalizes the malformed page-tree tail at open; PDFium defers repair until lookup");
            var render = pages.RenderAsync(1, new(400, 600), default); Pump(render, 30000);
            using (render.Result) Check(pages.Sizes.Count == 2 && pages.RestoredPageReferences == 1,
                "A missing page reference triggers a view-only page index repair");
        }
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(area, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(area, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(area, "play.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(area, "window.json")), locationProvider: () => [])
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        try
        {
            window.Show(); Layout(window, 1100, 800);
            var reading = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
            reading.DoublePage = true;
            var opening = (Task)typeof(MainWindow).GetMethod("OpenOffice", flags)!.Invoke(window, [ContentLocation.Local(path)])!;
            Pump(opening, 30000);
            WaitUntil(() => reading.Pages.Count == 2 && window.FindControl<Image>("SecondPageImage")!.IsVisible
                && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible, 30000);
            Check(reading.SpreadStart == 0 && reading.SpreadEnd == 1 && !window.FindControl<Border>("VacantPage")!.IsVisible,
                "Page tree repair restores a real double-page pair without adding a jump-related blank partner");
        }
        finally { window.Close(); }
        Check(original.SequenceEqual(File.ReadAllBytes(path)), "Page index repair leaves the source PDF byte-identical");
    }
}
