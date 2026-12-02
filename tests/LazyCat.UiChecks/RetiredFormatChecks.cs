using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckRetiredFormats(string fixture)
    {
        var assembly = typeof(MainWindow).Assembly;
        Check(assembly.GetTypes().All(type => !type.Name.StartsWith("Ofd", StringComparison.Ordinal)), "Retired OFD implementations are absent from the application assembly");
        var dependencies = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "LazyCat.deps.json"));
        Check(!new[] { "SixLabors.ImageSharp", "Ofdrw.Net", "PdfSharpCore", "Docnet.Core", "DocSharp", "b2xtranslator" }.Any(dependencies.Contains),
            "Application runtime dependency graph contains no OFD or legacy Office conversion packages");
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "retired-recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(fixture, "retired-sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "retired-thumbs.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "retired-theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "retired-play.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(fixture, "retired-window.json")), locationProvider: () => [])
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            window.Show(); Layout(window, 1000, 700);
            foreach (var extension in new[] { ".ofd", ".doc", ".xls", ".ppt" })
            {
                var path = Path.Combine(fixture, "unsupported" + extension);
                File.WriteAllText(path, "Deliberately not a document: the deferred parser must never be called.");
                var hash = SHA256.HashData(File.ReadAllBytes(path));
                Check(!FileFormats.IsDocumentReadable(path), extension + " does not enter document reading");
                Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [path])!, 30000);
                WaitUntil(() => typeof(MainWindow).GetField("bitmap", flags)!.GetValue(window) is Bitmap, 30000);
                var bitmap = (Bitmap)typeof(MainWindow).GetField("bitmap", flags)!.GetValue(window)!;
                Check(window.FindControl<Control>("ImageViewer")!.IsVisible && FilePlaceholderPages.IsPlaceholder(bitmap)
                    && FilePlaceholderPages.FileName(bitmap) == Path.GetFileName(path), extension + " opens as the existing file icon and name placeholder");
                Check(typeof(MainWindow).GetField("officePages", flags)!.GetValue(window) is null
                    && !window.FindControl<TextReaderView>("TextView")!.IsVisible, extension + " does not activate PDF, Office or TXT readers");
                Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), extension + " placeholder viewing leaves source bytes unchanged");
            }
        }
        finally { window.Close(); }
    }
}
