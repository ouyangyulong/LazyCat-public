using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

// Opt-in measurements use the real desktop loop, isolated settings and synthetic inputs.
// Native physical-footprint/RSS sampling is performed by mac_resource_sample.py.
internal sealed class MacResourceProfile : App
{
    public sealed record Settings(string Fixture, string Scenario = "reading", int Rounds = 30,
        bool Animation = true, double Width = 1180, double Height = 800, int IdleSeconds = 10);
    private static Settings settings = null!;
    private static readonly Stopwatch watch = Stopwatch.StartNew();
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, Private)!.GetValue(instance)!;
    private static Task Call(MainWindow window, string name, params object[] args) =>
        (Task)typeof(MainWindow).GetMethod(name, Private)!.Invoke(window, args)!;
    private static void Click(MainWindow window, string name) => window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    public static int Run(string config)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("This native desktop profile is for macOS.");
        settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(config))!;
        if (settings.Rounds is < 1 or > 200 || settings.IdleSeconds is < 1 or > 60
            || settings.Scenario is not ("reading" or "grid")) throw new ArgumentException("Invalid profile settings.");
        return AppBuilder.Configure<MacResourceProfile>().UsePlatformDetect().StartWithClassicDesktopLifetime(Array.Empty<string>());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // App's default window would use personal settings. Create the same production
        // MainWindow with private stores instead, retaining App.Initialize's resources.
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var fixture = Path.GetFullPath(settings.Fixture);
        var stores = Directory.CreateDirectory(Path.Combine(fixture, "profile-settings")).FullName;
        Window window;
        if (settings.Scenario == "reading")
        {
            var reader = new MainWindow(new RecentFilesStore(Path.Combine(stores, "recent.json")),
                new SortSettingsStore(Path.Combine(stores, "sort.json")),
                thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(stores, "thumbs.json")),
                themeSettings: new ThemeSettingsStore(Path.Combine(stores, "theme.json")),
                playbackSettings: new PlaybackSettingsStore(Path.Combine(stores, "playback.json")));
            typeof(MainWindow).GetMethod("InstallMacApplicationMenu", Private)!.Invoke(reader, new object[] { this });
            typeof(MainWindow).GetField("pageTurnAnimationEnabled", Private)!.SetValue(reader, settings.Animation);
            window = reader;
        }
        else window = new Window { Content = new FileGrid() };
        window.Width = settings.Width; window.Height = settings.Height;
        window.Title = "LazyCat · Mac resource self-check";
        desktop.MainWindow = window;
        window.Opened += async (_, _) =>
        {
            try
            {
                await Task.Delay(1000);
                Console.WriteLine("PROFILE " + JsonSerializer.Serialize(new { settings, pid = Environment.ProcessId,
                    client = window.ClientSize.ToString(), scaling = window.RenderScaling }));
                Sample("startup", window);
                if (window is MainWindow reader) await Reading(reader, fixture);
                else await Grid(window, (FileGrid)window.Content!);
                window.Close();
                await Task.Delay(3000);
                Sample("closed", window);
                desktop.Shutdown(0);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); window.Close(); desktop.Shutdown(1); }
        };
    }

    private static async Task Until(Func<bool> condition)
    {
        var timeout = Stopwatch.StartNew();
        while (!condition())
        {
            if (timeout.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException("Resource profile operation did not settle.");
            await Task.Delay(20);
        }
    }

    private static void Sample(string phase, Window window)
    {
        using var process = Process.GetCurrentProcess();
        var gc = GC.GetGCMemoryInfo();
        var cache = window is MainWindow reader ? Field<ReadingPageCache>(reader, "pageCache") : null;
        var images = window is MainWindow w ? new[] { w.FindControl<Image>("PageImage")!, w.FindControl<Image>("SecondPageImage")! } : Array.Empty<Image>();
        Console.WriteLine("RESOURCE " + JsonSerializer.Serialize(new { phase, seconds = watch.Elapsed.TotalSeconds,
            cpuSeconds = process.TotalProcessorTime.TotalSeconds, managed = GC.GetTotalMemory(false),
            allocated = GC.GetTotalAllocatedBytes(), heap = gc.HeapSizeBytes, fragmented = gc.FragmentedBytes,
            collections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) },
            cacheCount = cache?.Count, cacheBytes = cache?.CachedBytes, decodes = cache?.DecodeCount,
            pending = cache is null ? 0 : Field<System.Collections.IDictionary>(cache, "pending").Count,
            displayedBytes = images.Sum(image => image.Source is Bitmap bitmap ? (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4 : 0),
            displayedCount = images.Count(image => image.Source is not null),
            skiaCpuCache = SkiaSharp.SKGraphics.GetResourceCacheTotalBytesUsed() }));
    }

    private static async Task Reading(MainWindow window, string fixture)
    {
        var paths = Directory.GetFiles(fixture).Where(FileFormats.CanReadInternally).Order().ToArray();
        var archive = Directory.GetFiles(fixture, "*.zip").First();
        var cache = Field<ReadingPageCache>(window, "pageCache");
        var session = Field<ReadingSession>(window, "reading");
        var grid = window.FindControl<FileGrid>("FileList")!;
        var thumbnails = Field<VisibleThumbnailLoader>(window, "thumbnailLoader");
        async Task Ready() => await Until(() => window.FindControl<TextBlock>("StatusText")!.Text == "阅读中"
            && window.FindControl<Image>("PageImage")!.Source is not null && !window.FindControl<PageTurnOverlay>("PageTurnEffect")!.IsVisible);
        for (var round = 0; round < settings.Rounds; round++)
        {
            await Call(window, "OpenFilePath", round % 2 == 0 ? paths[(round / 2) % paths.Length] : archive);
            await Ready();
            if (round % 3 == 2) { Click(window, "PageLayoutMenu"); await Ready(); }
            if (session.SpreadEnd < session.Pages.Count - 1) { Click(window, "NextPageMenu"); await Ready(); }
            Sample($"reading-{round + 1}", window);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await Until(() => grid.IsVisible && !thumbnails.HasPending
                && Field<System.Collections.IDictionary>(cache, "pending").Count == 0);
            await Task.Delay(250);
            if (cache.Count != 0 || cache.CachedBytes != 0 || window.FindControl<Image>("PageImage")!.Source is not null
                || window.FindControl<Image>("SecondPageImage")!.Source is not null)
                throw new Exception("Returning from reading retained decoded pages.");
            Sample($"return-{round + 1}", window);
        }
        for (var i = 0; i < settings.IdleSeconds; i++) { await Task.Delay(1000); Sample($"idle-{i + 1}", window); }
    }

    private static async Task Grid(Window window, FileGrid grid)
    {
        var entries = Enumerable.Range(0, 10000).Select(i => new FileEntry(new ContentItem(
            ContentLocation.Local(Path.Combine(Path.GetTempPath(), $"profile-{i}.jpg")),
            $"{i:00000}-完整中文名称-" + new string('测', 64) + (i % 2 == 0 ? ".jpg" : ".png"), false, i))).ToArray();
        var names = await grid.PrepareNamesAsync(entries, CancellationToken.None);
        grid.SetEntries(entries, names); await grid.WaitForLayoutAsync();
        for (var round = 0; round < settings.Rounds; round++)
        {
            foreach (var size in new[] { ThumbnailSize.Small, ThumbnailSize.Large, ThumbnailSize.Medium })
            { grid.SetThumbnailSize(size); await grid.WaitForLayoutAsync(); }
            grid.SetGrouping(ContentGroupField.Type); await grid.WaitForLayoutAsync();
            grid.SetGrouping(ContentGroupField.None); await grid.WaitForLayoutAsync();
            window.Width = settings.Width - 150; await Task.Delay(50); await grid.WaitForLayoutAsync();
            window.Width = settings.Width; await Task.Delay(50); await grid.WaitForLayoutAsync();
            Sample($"grid-{round + 1}", window);
        }
        grid.SetEntries(Array.Empty<FileEntry>()); await grid.WaitForLayoutAsync();
        foreach (var entry in entries) entry.Dispose();
        Console.WriteLine($"GRID CLEARED rows={grid.FindControl<ListBox>("RowsList")!.Items.Count}");
        for (var i = 0; i < settings.IdleSeconds; i++) { await Task.Delay(1000); Sample($"idle-{i + 1}", window); }
    }
}
