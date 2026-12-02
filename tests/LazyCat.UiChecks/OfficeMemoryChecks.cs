using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media.Imaging;
using LazyCat.Controls;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckOfficeMemory(string fixture)
    {
        Check(typeof(MiniSoftware.MiniPdf).Assembly.GetName().Name == "LazyCat.OfficeRenderer", "Office conversion uses the source-pinned renderer with on-demand fonts");
        if (OperatingSystem.IsWindows())
        {
            var renderer = typeof(MiniSoftware.MiniPdf).Assembly;
            var metadata = renderer.GetType("MiniSoftware.SystemFontNameTables")!.GetMethod("Read")!;
            var names = renderer.GetType("MiniSoftware.PdfWriter")!.GetMethod("ReadFontNames", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            var fontRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
            foreach (var filename in new[] { "arial.ttf", "msyh.ttc" })
            {
                var fontPath = Path.Combine(fontRoot, filename);
                if (!File.Exists(fontPath)) continue;
                var views = (IReadOnlyList<byte[]>)metadata.Invoke(null, [fontPath])!;
                Check(views.Count > 0 && views.Sum(view => (long)view.Length) < new FileInfo(fontPath).Length / 2,
                    "Installed font discovery reads small name tables instead of glyph programs: " + filename);
                Check(views.All(view => names.Invoke(null, [view, 0]) is ValueTuple<string, string> pair && !string.IsNullOrWhiteSpace(pair.Item1)),
                    "Name-only discovery preserves parseable family names for system TTF/TTC faces: " + filename);
            }
        }
        var files = new[] { "中文文档.docx", "中文幻灯片.pptx", "中文表格.xlsx" }.Select(name => Path.Combine(fixture, name)).ToArray();
        foreach (var path in files) if (!File.Exists(path)) throw new FileNotFoundException("Run --office-ui with this fixture directory first.", path);
        void Report(string stage)
        {
            using var process = Process.GetCurrentProcess(); process.Refresh();
            Console.WriteLine($"MEMORY {stage}: private={process.PrivateMemorySize64 / 1048576d:F1}MiB; working={process.WorkingSet64 / 1048576d:F1}MiB; peakWorking={process.PeakWorkingSet64 / 1048576d:F1}MiB; managed={GC.GetTotalMemory(false) / 1048576d:F1}MiB");
        }
        Report("start");
        for (var round = 0; round < 4; round++)
        {
            var references = new List<WeakReference>();
            foreach (var path in files)
            {
                var allocated = GC.GetTotalAllocatedBytes(true);
                var reference = OpenAndReleaseOfficeMemorySample(path);
                references.Add(reference);
                var delta = GC.GetTotalAllocatedBytes(true) - allocated;
                Report($"round={round} open={Path.GetExtension(path)} allocated={delta / 1048576d:F1}MiB");
                if (OperatingSystem.IsWindows()) Check(delta < 128L * 1024 * 1024,
                    $"Small {Path.GetExtension(path)} round {round} avoids loading hundreds of MiB of unused fonts");
            }
            Report($"round={round} closed");
            // Diagnostic/test only: production never forces GC to disguise allocations.
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            Check(references.All(reference => !reference.IsAlive), $"Closed Office models and pinned-page owners are collectible after round {round}");
            Report($"round={round} collected-diagnostic-only");
        }
        foreach (var family in new[] { "Arial", "LazyCat-Missing-Font-20261026" })
        {
            var path = Path.Combine(fixture, family == "Arial" ? "installed-font.docx" : "missing-font.docx");
            File.Copy(files[0], path, true);
            using (var zip = new ZipArchive(File.Open(path, FileMode.Open, FileAccess.ReadWrite), ZipArchiveMode.Update))
            {
                var entry = zip.GetEntry("word/document.xml")!; string contents;
                using (var input = new StreamReader(entry.Open())) contents = input.ReadToEnd();
                entry.Delete();
                using var output = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
                output.Write(contents.Replace("<w:r>", $"<w:r><w:rPr><w:rFonts w:ascii=\"{family}\" w:eastAsia=\"{family}\"/></w:rPr>"));
            }
            var before = GC.GetTotalAllocatedBytes(true);
            OpenAndReleaseOfficeMemorySample(path);
            var bytes = GC.GetTotalAllocatedBytes(true) - before;
            Report($"family={family} allocated={bytes / 1048576d:F1}MiB");
            if (OperatingSystem.IsWindows()) Check(bytes < 128L * 1024 * 1024, "Installed/missing font discovery reads names without loading the full font catalogue: " + family);
        }
        Console.WriteLine("Office memory checks complete.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndReleaseOfficeMemorySample(string path)
    {
        if (Path.GetExtension(path) == ".xlsx")
        {
            var workbook = SpreadsheetDocument.Read(path, default);
            var surface = new SpreadsheetSurface(); surface.SetSheet(workbook.Sheets[0]); Layout(surface, 800, 600);
            using var image = new RenderTargetBitmap(new PixelSize(800, 600)); image.Render(surface);
            surface.SetSheet(null);
            return new WeakReference(workbook);
        }
        var open = OfficeDocumentPages.OpenAsync(path, default); Pump(open, 60000);
        using var pages = open.Result;
        using var first = pages.Render(0, new(1200, 1200), default);
        Check(pages.Sizes.Count == 2 && first.PixelSize.Width > 0, "Repeated document conversion retains readable pages: " + Path.GetFileName(path));
        return new WeakReference(pages);
    }
}
