using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckPreviewDiskCache(string fixture)
    {
        var root = Path.Combine(fixture, "disk");
        var key = new string('A', 64); var second = new string('B', 64);
        var disk = new ThumbnailDiskCache(root, 1L << 20);
        using var bitmap = ResourceBitmap();
        Pump(disk.WriteAsync(key, bitmap, disk.Generation, default));
        var read = new ThumbnailDiskCache(root, 1L << 20).ReadAsync(key, default); Pump(read);
        using (read.Result) Check(read.Result is not null && read.Result.PixelSize == bitmap.PixelSize, "Derived preview survives a fresh store with original pixel geometry");
        Pump(disk.SetCapacityAsync(disk.StoredBytes));
        Pump(disk.WriteAsync(second, bitmap, disk.Generation, default));
        var evicted = disk.ReadAsync(key, default); Pump(evicted);
        using (evicted.Result) Check(evicted.Result is null && disk.StoredBytes <= new FileInfo(Path.Combine(root, second + ".png")).Length,
            "Byte limit evicts oldest previews without an entry-count limit");
        File.WriteAllText(Path.Combine(root, second + ".png"), "damaged");
        var damaged = disk.ReadAsync(second, default); Pump(damaged);
        using (damaged.Result) Check(damaged.Result is null, "Damaged disk preview falls back to generation");
        var oldGeneration = disk.Generation; Pump(disk.ClearAsync());
        Pump(disk.WriteAsync(key, bitmap, oldGeneration, default));
        Check(disk.StoredBytes == 0 && !Directory.EnumerateFiles(root, "*.png").Any(), "Clearing rejects late writes from the prior generation");
        var freshRoot = Directory.CreateDirectory(Path.Combine(fixture, "cleared-before-use")).FullName;
        var abandonedTemporary = Path.Combine(freshRoot, Guid.NewGuid().ToString("N") + ".tmp");
        File.WriteAllText(abandonedTemporary, "abandoned preview");
        var fresh = new ThumbnailDiskCache(freshRoot, 1L << 20);
        Pump(fresh.ClearAsync()); Pump(fresh.WriteAsync(key, bitmap, fresh.Generation, default));
        Check(fresh.StoredBytes > 0 && !File.Exists(abandonedTemporary), "Clearing before first use removes abandoned temporary data and permits subsequent cache writes");
        var countDisk = new ThumbnailDiskCache(Path.Combine(fixture, "many"), 1L << 20);
        for (var n = 0; n < 30; n++) Pump(countDisk.WriteAsync(n.ToString("X64"), bitmap, countDisk.Generation, default));
        Check(Directory.EnumerateFiles(Path.Combine(fixture, "many"), "*.png").Count() == 30,
            "More than twenty previews remain cached when capacity permits");
        Pump(countDisk.SetCapacityAsync(1));
        Check(countDisk.StoredBytes == 0, "Reducing capacity immediately enforces the new byte limit");
        foreach (var capacity in PreviewCacheSettings.CapacityChoices)
        {
            var quotaRoot = Directory.CreateDirectory(Path.Combine(fixture, "quota-" + capacity)).FullName;
            for (var n = 0; n < 3; n++)
            {
                var path = Path.Combine(quotaRoot, n.ToString("X64") + ".png");
                using (var sparse = File.Create(path)) sparse.SetLength((long)capacity << 19);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(n - 10));
            }
            var quota = new ThumbnailDiskCache(quotaRoot, (long)capacity << 20);
            Pump(quota.SetCapacityAsync((long)capacity << 20));
            Check(quota.StoredBytes == (long)capacity << 20 && Directory.EnumerateFiles(quotaRoot, "*.png").Count() == 2,
                $"{capacity} MiB quota evicts the oldest entry at actual file lengths (sparse fixtures)");
            Pump(quota.ClearAsync());
        }

        var settingsPath = Path.Combine(fixture, "settings.json");
        var settings = new PreviewCacheSettingsStore(settingsPath);
        foreach (var loads in PreviewCacheSettings.LoadChoices)
        foreach (var capacity in PreviewCacheSettings.CapacityChoices)
        {
            settings.Save(new(loads, capacity));
            Check(new PreviewCacheSettingsStore(settingsPath).Load() == new PreviewCacheSettings(loads, capacity),
                $"Concurrent-load choice {loads} and disk capacity {capacity} survive restart");
        }
        File.WriteAllText(settingsPath, "{bad");
        Check(settings.Load() == new PreviewCacheSettings(), "Malformed cache settings fall back to defaults");
        settings.Save(new(-1, int.MaxValue));
        Check(settings.Load() == new PreviewCacheSettings(), "Unsupported cache settings are normalized");
        File.WriteAllText(settingsPath, "{\"ConcurrentLoads\":4,\"CapacityMiB\":128}");
        Check(settings.Load() == new PreviewCacheSettings(4, 256), "Retired 128 MiB preference migrates to the smallest supported 256 MiB choice");

        var source = Path.Combine(fixture, "digest.psd"); File.WriteAllText(source, "first");
        var stamp = File.GetLastWriteTimeUtc(source);
        var item = new ContentItem(ContentLocation.Local(source), "digest.psd", false, null);
        var provider = new ReusableCoverProvider();
        var strongDisk = new ThumbnailDiskCache(Path.Combine(fixture, "strong"), 1L << 20);
        ThumbnailMemoryCache Create() => new(new ThumbnailService(new ContentSources(new LocalContentSource()), provider), disk: strongDisk);
        void Read(ThumbnailMemoryCache cache)
        { var operation = cache.ReadAsync(item, 192, default); Pump(operation); using var result = operation.Result; Check(result is not null, "Preview is available"); }
        using (var cache = Create()) Read(cache);
        using (var cache = Create()) Read(cache);
        Check(provider.Reads == 1 && strongDisk.Hits == 1, "Fresh memory cache uses persistent preview without regenerating source pixels");
        File.WriteAllText(source, "other"); File.SetLastWriteTimeUtc(source, stamp);
        using (var cache = Create()) Read(cache);
        Check(provider.Reads == 2, "Content digest detects replacement even with identical length and modification time");
        File.Move(source, Path.Combine(fixture, "renamed.psd"));
        item = item with { Location = ContentLocation.Local(Path.Combine(fixture, "renamed.psd")), Name = "renamed.psd" };
        using (var cache = Create()) Read(cache);
        Check(provider.Reads == 3, "Rename regenerates the preview rather than transferring the old cached raster");
        var before = ResourceBudget.Shared.Snapshot().GetValueOrDefault("thumbnail-pixels");
        using (var cache = Create())
        {
            var operation = cache.ReadAsync(item, 192, default); Pump(operation); using var shown = operation.Result!;
            Pump(strongDisk.ClearAsync()); cache.Clear();
            using var saved = new MemoryStream(); shown.Bitmap.Save(saved);
            Check(saved.Length > 0, "Clearing disk and memory cache preserves the active display lease");
        }
        Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("thumbnail-pixels") == before, "Closing releases preview pixels and reservations");
        CheckThumbnailReuse(fixture);
        CheckPreviewConcurrency();
        CheckPreviewSettingsUi(fixture);
        CheckThumbnailSizes(fixture);
        CheckPdfPreviewReturnLifecycle(fixture);
        CheckPreviewLocationSwitch(fixture);
    }
    private static void CheckPreviewLocationSwitch(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "location")).FullName;
        var source = Path.Combine(area, "old-cache"); var target = Path.Combine(area, "new-cache");
        var key = new string('D', 64); var other = new string('E', 64);
        var cache = new ThumbnailDiskCache(source, 1L << 20);
        using var image = ResourceBitmap(); Pump(cache.WriteAsync(key, image, cache.Generation, default));
        var removed = new string('B', 64); Pump(cache.WriteAsync(removed, image, cache.Generation, default));
        File.Delete(Path.Combine(source, removed + ".png"));
        File.WriteAllText(Path.Combine(source, "personal.json"), "keep source data");
        Directory.CreateDirectory(target); File.Copy(Path.Combine(source, key + ".png"), Path.Combine(target, other + ".png"));
        File.WriteAllText(Path.Combine(target, "personal.json"), "keep target data");
        var child = Directory.CreateDirectory(Path.Combine(source, "personal-folder")).FullName;
        File.WriteAllText(Path.Combine(child, key + ".png"), "unrelated nested file");
        var settings = new PreviewCacheSettingsStore(Path.Combine(area, "settings.json")); settings.Save(new(8, 256, source));
        var oldGeneration = cache.Generation; var confirmed = false;
        Pump(cache.ChangeDirectoryAsync(target, 1L << 20, actual =>
        {
            Check(File.Exists(Path.Combine(source, key + ".png")) && cache.DirectoryPath == source,
                "Old cache stays active and intact until the new location is confirmed");
            settings.Save(new(8, 256, actual)); confirmed = true;
        }));
        Check(confirmed && cache.DirectoryPath == target && cache.Generation > oldGeneration && settings.Load().CacheDirectory == target,
            "Changing location persists the new directory before activating it and invalidates old writers");
        Check(cache.StoredBytes == 0 && !Directory.EnumerateFiles(target, "*.png").Any(),
            "New location starts empty without copying old previews or reusing destination previews");
        Pump(cache.PendingCleanup);
        Check(!File.Exists(Path.Combine(source, key + ".png")) && !File.Exists(Path.Combine(source, removed + ".png")),
            "Background cleanup removes old cache and tolerates externally removed previews");
        var read = cache.ReadAsync(key, default); Pump(read);
        using (read.Result) Check(read.Result is null, "Old preview is a miss at the new location and must be rebuilt");
        Pump(cache.WriteAsync(key, image, cache.Generation, default));
        read = new ThumbnailDiskCache(target, 1L << 20).ReadAsync(key, default); Pump(read);
        using (read.Result) Check(read.Result is not null, "Freshly rebuilt previews persist at the new location");
        Check(File.ReadAllText(Path.Combine(source, "personal.json")) == "keep source data" && File.ReadAllText(Path.Combine(target, "personal.json")) == "keep target data"
            && File.ReadAllText(Path.Combine(child, key + ".png")) == "unrelated nested file",
            "Location switching and silent cleanup preserve unrelated files and subdirectories");
        Pump(cache.WriteAsync(new string('F', 64), image, oldGeneration, default));
        Check(!File.Exists(Path.Combine(target, new string('F', 64) + ".png")), "A pre-switch generation cannot write into the new location");
        var blocked = Path.Combine(area, "blocked"); File.WriteAllText(blocked, "not a directory");
        try { Pump(cache.ChangeDirectoryAsync(blocked, 1L << 20)); throw new Exception("Expected location failure"); }
        catch (IOException) { }
        Check(cache.DirectoryPath == target && File.Exists(Path.Combine(target, key + ".png")), "Unavailable destination leaves the active cache intact");
        try { Pump(cache.ChangeDirectoryAsync(Path.Combine(area, "save-failed"), 1L << 20, _ => throw new IOException("settings cannot be saved"))); throw new Exception("Expected persistence failure"); }
        catch (IOException) { }
        Check(cache.DirectoryPath == target && settings.Load().CacheDirectory == target && File.Exists(Path.Combine(target, key + ".png")),
            "Settings save failure cannot activate the destination or delete the active cache");
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            try { Pump(cache.ChangeDirectoryAsync(Path.Combine(area, "cancelled"), 1L << 20, token: cancellation.Token)); throw new Exception("Expected cancellation"); }
            catch (OperationCanceledException) { }
            Check(cache.DirectoryPath == target && File.Exists(Path.Combine(target, key + ".png")), "Cancelled location change preserves the active cache");
        }
        var link = Path.Combine(area, "linked-parent"); Directory.CreateSymbolicLink(link, area);
        var generation = cache.Generation;
        Pump(cache.ChangeDirectoryAsync(Path.Combine(link, "new-cache"), 1L << 20));
        Check(cache.DirectoryPath == target && cache.Generation == generation && File.Exists(Path.Combine(target, key + ".png")),
            "An alias to the current location resolves to its real path without resetting or deleting cache");
        try { Pump(cache.ChangeDirectoryAsync(Path.Combine(link, "new-cache", "nested"), 1L << 20)); throw new Exception("Expected nesting failure"); }
        catch (IOException) { }
        Check(cache.DirectoryPath == target && File.Exists(Path.Combine(target, key + ".png")), "Nested destinations are rejected even through parent symlinks");
        var temporary = Path.Combine(area, "temporary-cache");
        Pump(cache.ChangeDirectoryAsync(temporary, 1L << 20));
        Pump(cache.ChangeDirectoryAsync(target, 1L << 20));
        Pump(cache.WriteAsync(key, image, cache.Generation, default)); Pump(cache.PendingCleanup);
        Check(File.Exists(Path.Combine(target, key + ".png")), "Switching back cannot let an old cleanup delete newly active previews");
        var race = new ThumbnailDiskCache(Path.Combine(area, "queued-old"), 1L << 20);
        Pump(race.WriteAsync(key, image, race.Generation, default));
        var permits = new List<IDisposable>();
        var cachedCapacity = ContentWorkScheduler.Shared.Snapshot().Single(s => s.Lane == "cached-preview-pixels").Capacity;
        for (var n = 0; n < cachedCapacity; n++)
        { var permit = ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.CachedPreviewPixels).AsTask(); Pump(permit); permits.Add(permit.Result); }
        var queued = race.ReadAsync(key, default);
        try
        {
            WaitUntil(() => ContentWorkScheduler.Shared.Snapshot().Single(s => s.Lane == "cached-preview-pixels").Waiting == 1);
            Pump(race.ChangeDirectoryAsync(Path.Combine(area, "queued-new"), 1L << 20));
            Check(race.StoredBytes == 0, "A queued cached decode cannot block switching to a fresh location");
        }
        finally { foreach (var permit in permits) permit.Dispose(); }
        Pump(queued); Pump(race.PendingCleanup);
        using (queued.Result) Check(queued.Result is null, "Cached reads queued before a location change cannot publish old-location pixels");
        Pump(cache.ClearAsync());
        Check(!Directory.EnumerateFiles(target, "*.png").Any() && File.Exists(Path.Combine(target, "personal.json")), "Clearing after relocation targets only the new owned cache");
        settings.Save(new(8, 256, target));
        Check(new PreviewCacheSettingsStore(Path.Combine(area, "settings.json")).Load() == new PreviewCacheSettings(8, 256, target),
            "Location and new segmented choices survive restart");
        Check(new PreviewCacheSettings(15).Normalize().ConcurrentLoads == 8, "Legacy fifteen-job preference migrates to the supported eight-worker choice");
        var dimensions = new ThumbnailSettingsStore(Path.Combine(area, "dimensions.json"));
        File.WriteAllText(Path.Combine(area, "dimensions.json"), "{\"Size\":3,\"Width\":64,\"Height\":512}");
        Check(dimensions.LoadDimensions() == new ThumbnailDimensions(150, 500), "Legacy custom dimensions clamp to the new 150 to 500 range");
        File.WriteAllText(Path.Combine(area, "dimensions.json"), "{\"Size\":1}");
        Check(dimensions.Load() == ThumbnailSize.Small && dimensions.LoadDimensions() == new ThumbnailDimensions(190, 190), "Legacy medium preference maps to the new 190-pixel small preset");
        var panel = new LazyCat.Controls.PreviewSettingsPanel(); var opened = 0; var changed = 0;
        panel.OpenLocationRequested += () => opened++; panel.LocationRequested += () => changed++;
        var pathButton = panel.FindControl<Button>("PreviewCacheLocationChoice")!;
        pathButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(opened == 1 && changed == 0, "Clicking the path requests opening the current folder, without selecting a new location");
        var changeButton = panel.FindControl<Button>("ChangePreviewCacheLocationButton")!;
        changeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(opened == 1 && changed == 1 && (string)changeButton.Content! == "变更缓存位置" && pathButton.ContextMenu is null,
            "The change-location button requests a new cache location and the path has no context menu");
        panel.SetBusy(true);
        Check(!pathButton.IsEnabled && !changeButton.IsEnabled, "Cache operations disable both opening and changing the location until completion");
        panel.SetBusy(false);
    }

    private static void ProbePreviewGrid(string source, string output)
    {
        var settings = new PreviewCacheSettingsStore(Path.Combine(output, "settings.json")); settings.Save(new(8, 512));
        var disk = new ThumbnailDiskCache(Path.Combine(output, "cache"), 512L << 20);
        var window = new MainWindow(new RecentFilesStore(Path.Combine(output, "recent.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(output, "window.json")),
            locationProvider: () => [new BrowserLocation("LS", source)], previewCacheSettings: settings, previewCache: disk);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethods(flags).Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(window, args);
        var loader = (VisibleThumbnailLoader)typeof(MainWindow).GetField("thumbnailLoader", flags)!.GetValue(window)!;
        var list = window.FindControl<LazyCat.Controls.FileGrid>("FileList")!;
        window.Show(); Layout(window, 1300, 900);
        try
        {
            Pump((Task)Call("OpenDirectory", source, null)!, 60000); Layout(window, 1300, 900);
            WaitUntil(() => !loader.HasPending, 60000);
            var initialWrites = disk.Writes;
            Check(initialWrites > 0 && loader.PeakConcurrentLoads <= 8, "Real LS directory viewport uses the configured loading queue and disk cache");
            // Scrolling only drives the visible grid; no recursive background scan.
            for (var n = 1; n <= 6; n++)
            {
                list.RestoreView([], new Vector(0, n * 650)); Layout(window, 1300, 900); Pump(Task.Delay(30));
                WaitUntil(() => !loader.HasPending, 60000);
            }
            var finalWrites = disk.Writes;
            Check(finalWrites > initialWrites && finalWrites > 20, "Scrolling adds previews beyond twenty entries without a count-based eviction");
            Pump((Task)Call("ApplyPreviewCacheSettingsAsync", new PreviewCacheSettings(4, 1024))!);
            Check(settings.Load() == new PreviewCacheSettings(4, 1024), "Real settings change applies and saves the new concurrency and capacity");
            var personal = Path.Combine(output, "txt-appearance.json"); File.WriteAllText(personal, "keep typography");
            var bookmarks = Path.Combine(output, "txt-bookmarks.json"); File.WriteAllText(bookmarks, "keep bookmarks");
            Pump((Task)Call("ClearPreviewCacheAsync")!, 60000);
            Check(disk.StoredBytes == 0 && File.ReadAllText(personal) == "keep typography" && File.ReadAllText(bookmarks) == "keep bookmarks",
                "Clearing through the real settings command removes previews and preserves independent personal data");
            File.WriteAllText(Path.Combine(output, "grid.json"), JsonSerializer.Serialize(new { InitialWrites = initialWrites, FinalWrites = finalWrites, loader.PeakConcurrentLoads }));
        }
        finally { window.Close(); }
    }
    private static void CheckPreviewConcurrency()
    {
        var scheduler = new ContentWorkScheduler();
        foreach (var limit in PreviewCacheSettings.LoadChoices)
        {
            scheduler.SetPreviewConcurrency(limit);
            var permits = Enumerable.Range(0, limit).Select(_ => scheduler.EnterAsync(ContentWorkLane.Thumbnails).AsTask().Result).ToArray();
            using var cancel = new CancellationTokenSource();
            var waiting = scheduler.EnterAsync(ContentWorkLane.Thumbnails, cancel.Token).AsTask();
            Check(!waiting.IsCompleted && scheduler.Snapshot().Single(s => s.Lane == "thumbnails").Active == limit,
                $"Thumbnail scheduler admits {limit} simultaneous jobs and queues the next");
            cancel.Cancel();
            try { Pump(waiting); throw new Exception("Expected queued cancellation"); } catch (OperationCanceledException) { }
            foreach (var permit in permits) permit.Dispose();
        }
        scheduler.SetPreviewConcurrency(20);
        var old = Enumerable.Range(0, 20).Select(_ => scheduler.EnterAsync(ContentWorkLane.Thumbnails).AsTask().Result).ToArray();
        scheduler.SetPreviewConcurrency(5);
        var next = scheduler.EnterAsync(ContentWorkLane.Thumbnails).AsTask();
        foreach (var permit in old.Take(15)) permit.Dispose();
        Check(!next.IsCompleted, "Lowering concurrency keeps active producers owned and waits for the new limit");
        old[15].Dispose(); Pump(next); next.Result.Dispose();
        foreach (var permit in old.Skip(16)) permit.Dispose();
        Check(scheduler.Snapshot().All(s => s.Active == 0 && s.Waiting == 0), "Concurrency change and cancellation leave no permits stranded");
    }
    private static void CheckPreviewSettingsUi(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "live-ui")).FullName;
        var source = Directory.CreateDirectory(Path.Combine(area, "images")).FullName;
        var sample = SchedulingImage(source);
        for (var n = 0; n < 36; n++) File.Copy(sample, Path.Combine(source, $"picture-{n:00}.bmp"), true);
        var thumbnailStore = new ThumbnailSettingsStore(Path.Combine(area, "thumbnails.json"));
        var previewStore = new PreviewCacheSettingsStore(Path.Combine(area, "preview.json"));
        var windowStore = new WindowSettingsStore(Path.Combine(area, "window.json"));
        var cacheRoot = Directory.CreateDirectory(Path.Combine(area, "cache")).FullName;
        for (var n = 0; n < 3; n++)
        {
            var path = Path.Combine(cacheRoot, n.ToString("X64") + ".png");
            using (var sparse = File.Create(path)) sparse.SetLength(300L << 20);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(n - 10));
        }
        var disk = new ThumbnailDiskCache(cacheRoot, 1024L << 20);
        MainWindow Create() => new(new RecentFilesStore(Path.Combine(area, "recent.json")), thumbnailSettings: thumbnailStore,
            windowSettings: windowStore, locationProvider: () => [new BrowserLocation("样本", source)], previewCacheSettings: previewStore, previewCache: disk);
        var window = Create();
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var folderLauncher = new RecordingCacheFolderLauncher();
        typeof(MainWindow).GetField("launcher", flags)!.SetValue(window, folderLauncher);
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethods(flags).Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(window, args);
        Window Dialog() => (Window)typeof(MainWindow).GetField("sidebarSettingsWindow", flags)!.GetValue(window)!;
        T Named<T>(Window dialog, string name) where T : Control => dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        void OpenSettings() { window.FindControl<Button>("SidebarSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Layout(Dialog(), 640, 420); }
        void WaitSaved(int width, int height, int loads, int capacity)
        {
            WaitUntil(() => thumbnailStore.LoadDimensions() == new ThumbnailDimensions(width, height)
                && previewStore.Load().ConcurrentLoads == loads && previewStore.Load().CapacityMiB == capacity, 10000);
        }
        window.Show(); Layout(window, 1300, 900);
        try
        {
            Pump((Task)Call("OpenDirectory", source, null)!, 10000); Layout(window, 1300, 900);
            var list = window.FindControl<LazyCat.Controls.FileGrid>("FileList")!;
            var loader = (VisibleThumbnailLoader)typeof(MainWindow).GetField("thumbnailLoader", flags)!.GetValue(window)!;
            WaitUntil(() => !loader.HasPending, 10000);
            Check(disk.StoredBytes > 512L << 20, "Live capacity test starts with a cache above the lower quota");
            OpenSettings(); var dialog = Dialog();
            void Select(string name) => Named<RadioButton>(dialog, name).IsChecked = true;
            var width = Named<NumericUpDown>(dialog, "PreviewWidthChoice");
            var height = Named<NumericUpDown>(dialog, "PreviewHeightChoice");
            var locationButton = Named<Button>(dialog, "PreviewCacheLocationChoice");
            locationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => folderLauncher.Opened.Count == 1 && locationButton.IsEnabled);
            Check(folderLauncher.Opened[0] == ContentLocation.Local(disk.DirectoryPath) && folderLauncher.Revealed == 0,
                "The real path click opens the actual cache folder itself through the system launcher");
            var cacheOptions = Named<StackPanel>(dialog, "PreviewSettingsOptions");
            Check(cacheOptions.GetVisualDescendants().OfType<RadioButton>().Count() == 8, "Cache settings show four actual-concurrency choices and four capacity choices");
            Check(!cacheOptions.GetVisualDescendants().Any(c => c is ComboBox)
                && !dialog.GetVisualDescendants().OfType<Control>().Any(c => c.Name == "SidebarDisplayChoice"),
                "The reference layout omits sidebar controls and the cache tab has no dropdowns");
            Check(!dialog.GetVisualDescendants().OfType<Button>().Any(b => b.Content is string text && text is "应用" or "取消" or "关闭"),
                "Settings have no extra action buttons");
            width.Text = "240"; height.Text = "160"; Select("PreviewLoads8"); Select("PreviewCapacity512");
            Check(list.ThumbnailWidth == 240 && list.ThumbnailHeight == 160, "Width and height change the visible grid immediately without confirmation");
            WaitSaved(240, 160, 8, 512); Pump(list.WaitForLayoutAsync()); Layout(window, 1300, 900);
            WaitUntil(() => disk.StoredBytes <= 512L << 20 && !loader.HasPending, 10000);
            Check(ContentWorkScheduler.Shared.Snapshot().Single(s => s.Lane == "thumbnails").Capacity == 8,
                "Selecting eight immediately changes real preview processing capacity");
            Check(disk.StoredBytes <= 512L << 20 && Enumerable.Range(0, 3).Count(n => File.Exists(Path.Combine(cacheRoot, n.ToString("X64") + ".png"))) == 1,
                "Selecting a lower capacity trims existing disk content without an Apply button");
            var entry = list.GetVisualDescendants().OfType<Border>().Select(b => b.DataContext).OfType<FileEntry>().First(e => e.HasThumbnail);
            Check(entry.ThumbnailWidth == 240 && entry.ThumbnailHeight == 160 && entry.TileHeight >= 224,
                "Realized tiles use independent width/height and retain room for filenames");
            var preview = list.GetVisualDescendants().OfType<Image>().First(i => ReferenceEquals(i.Source, entry.Thumbnail));
            var box = (Control)preview.Parent!;
            Check(box.Bounds.Width == 240 && box.Bounds.Height == 160 && preview.Bounds.Width <= 240 && preview.Bounds.Height <= 160
                && Math.Abs(preview.Bounds.Width / preview.Bounds.Height - (double)entry.Thumbnail!.PixelSize.Width / entry.Thumbnail.PixelSize.Height) < .001,
                "Rectangular preview displays the image within the requested box with original proportions");
            // Rapid combined edits must converge to one final preference snapshot.
            width.Value = 300; height.Value = 220; Select("PreviewLoads4"); Select("PreviewCapacity2048");
            width.Value = 180; height.Value = 280; Select("PreviewLoads8"); Select("PreviewCapacity512");
            WaitSaved(180, 280, 8, 512); Pump(list.WaitForLayoutAsync()); Layout(window, 1300, 900);
            WaitUntil(() => !loader.HasPending, 10000);
            Check(list.ThumbnailWidth == 180 && list.ThumbnailHeight == 280, "Rapid landscape-to-portrait edits converge to the final grid");
            Named<Button>(dialog, "ClearPreviewCacheButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => Named<Button>(dialog, "ClearPreviewCacheButton").IsEnabled, 10000);
            Check(disk.StoredBytes == 0 && thumbnailStore.LoadDimensions() == new ThumbnailDimensions(180, 280),
                "Immediate cache clear preserves the saved custom dimensions");
            var relocated = Path.Combine(area, "relocated", "LazyCat-Previews-v1");
            var previousWrites = disk.Writes;
            Pump((Task)Call("ApplyPreviewCacheSettingsAsync", new PreviewCacheSettings(8, 512, relocated))!, 10000);
            Check(disk.DirectoryPath == relocated && previewStore.Load().CacheDirectory == relocated,
                "The real settings command switches and persists the cache location");
            WaitUntil(() => !loader.HasPending && disk.Writes > previousWrites, 10000);
            Check(Directory.EnumerateFiles(relocated, "*.png").Any(), "Visible covers are regenerated into the new location after a directory switch");
            locationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => folderLauncher.Opened.Count == 2 && locationButton.IsEnabled);
            Check(folderLauncher.Opened[1] == ContentLocation.Local(relocated), "After a switch the same path click opens the new actual cache folder");
            // Last input immediately followed by closing still persists.
            width.Value = 256; height.Value = 160; dialog.Close();
            WaitSaved(256, 160, 8, 512);
            WaitUntil(() => typeof(MainWindow).GetField("sidebarSettingsWindow", flags)!.GetValue(window) is null);
            Check(list.ThumbnailWidth == 256 && list.ThumbnailHeight == 160, "Closing keeps the last immediate edit rather than canceling it");
            OpenSettings(); dialog = Dialog();
            Check(Named<NumericUpDown>(dialog, "PreviewWidthChoice").Value == 256
                && Named<NumericUpDown>(dialog, "PreviewHeightChoice").Value == 160, "Reopening settings restores custom width and height");
            Check(Named<TextBlock>(dialog, "PreviewCacheLocationText").Text == relocated, "Reopening settings shows the actual relocated cache directory");
            Check(window.FindControl<MenuItem>("ThumbnailSizeMenu")!.Items.OfType<MenuItem>().Count() == 2,
                "Thumbnail menu contains exactly the small and large fixed presets");
            void Snapshot(string file, Avalonia.Styling.ThemeVariant theme)
            {
                dialog.RequestedThemeVariant = theme; Layout(dialog, 640, 420);
                using var image = new RenderTargetBitmap(PixelSize.FromSize(dialog.Bounds.Size, 1)); image.Render(dialog);
                image.Save(Path.Combine(fixture, file));
            }
            Snapshot("cache-settings.png", Avalonia.Styling.ThemeVariant.Light);
            Snapshot("cache-settings-dark.png", Avalonia.Styling.ThemeVariant.Dark);
            dialog.Close();
            WaitUntil(() => typeof(MainWindow).GetField("sidebarSettingsWindow", flags)!.GetValue(window) is null);
        }
        finally { window.Close(); }
        window = Create(); window.Show(); Layout(window, 1300, 900);
        try
        {
            var list = window.FindControl<LazyCat.Controls.FileGrid>("FileList")!;
            Check(list.ThumbnailWidth == 256 && list.ThumbnailHeight == 160 && list.ThumbnailSize == ThumbnailSize.Custom,
                "A fresh window restores the persisted rectangular thumbnail preference");
            list.SetThumbnailSize(ThumbnailSize.Small); thumbnailStore.Save(ThumbnailSize.Small);
            Check(list.ThumbnailWidth == 190 && list.ThumbnailHeight == 190 && thumbnailStore.LoadDimensions() == new ThumbnailDimensions(190,190),
                "Existing thumbnail size presets replace custom geometry and remain compatible");
        }
        finally { window.Close(); }
    }

    private sealed class RecordingCacheFolderLauncher : IPlatformFileLauncher
    {
        public List<ContentLocation> Opened { get; } = [];
        public int Revealed;
        public void Open(ContentLocation location)
        { if (!Directory.Exists(location.FilePath)) throw new DirectoryNotFoundException(location.FilePath); Opened.Add(location); }
        public Task RevealAsync(ContentLocation location) { Revealed++; return Task.CompletedTask; }
    }

    private sealed class CountingPreviewProvider(ISystemThumbnailProvider inner) : ISystemThumbnailProvider
    {
        public bool PreferAllFiles => inner.PreferAllFiles;
        public bool Supports(ContentLocation location) => inner.Supports(location);
        public int Calls;
        private int active;
        public int PeakActive;
        public async Task<Bitmap?> ReadAsync(ContentLocation location, int width, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            var count = Interlocked.Increment(ref active);
            lock (this) PeakActive = Math.Max(PeakActive, count);
            try { return await inner.ReadAsync(location, width, token); }
            finally { Interlocked.Decrement(ref active); }
        }
    }
    private static void ProbePreviewLoading(string source, string output, int concurrency, string pass, bool directDecode = false, int pixelSide = 192)
    {
        Check(PreviewCacheSettings.LoadChoices.Contains(concurrency), "Probe concurrency is one of the user choices");
        // Spread image samples across directories; do not copy, edit or recursively
        // pre-cache the user's complete collection. Filenames stay out of reports.
        var folders = Directory.EnumerateDirectories(source).Where(p => !Path.GetFileName(p).StartsWith('.')).OrderBy(p => p, StringComparer.Ordinal).ToArray();
        var images = folders.SelectMany(p => Directory.EnumerateFiles(p).Where(f => FileFormats.Classify(f) == FileFamily.Image)
            .OrderBy(f => f, StringComparer.Ordinal).Take(2)).Take(256);
        var pdfs = Directory.EnumerateFiles(source, "*.pdf").OrderBy(p => new FileInfo(p).Length).Take(directDecode ? 0 : 8);
        var selected = images.Concat(pdfs).Select(p => new ContentItem(ContentLocation.Local(p), Path.GetFileName(p), false, null))
            .Concat(folders.Take(16).Select(p => new ContentItem(ContentLocation.Local(p), Path.GetFileName(p), true, null))).ToArray();
        var disk = new ThumbnailDiskCache(Path.Combine(output, "cache"), 512L << 20);
        var provider = new CountingPreviewProvider(new MacSystemThumbnailProvider());
        using var cache = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(new LocalContentSource()), directDecode ? null : provider),
            capacity: int.MaxValue, disk: disk);
        ContentWorkScheduler.Shared.SetPreviewConcurrency(concurrency);
        var started = Stopwatch.StartNew(); var latencies = new List<double>();
        var active = 0; var peak = 0; var successful = 0; var failed = 0;
        var initialWorkingSet = Process.GetCurrentProcess().WorkingSet64; var peakWorkingSet = initialWorkingSet;
        async Task Run()
        {
            await Parallel.ForEachAsync(selected, new ParallelOptions { MaxDegreeOfParallelism = concurrency }, async (item, token) =>
            {
                var count = Interlocked.Increment(ref active);
                lock (latencies) peak = Math.Max(peak, count);
                var timer = Stopwatch.StartNew();
                try
                {
                    using var lease = await cache.ReadAsync(item, pixelSide, token).ConfigureAwait(false);
                    if (lease is null) Interlocked.Increment(ref failed); else Interlocked.Increment(ref successful);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                { Interlocked.Increment(ref failed); }
                finally
                {
                    Interlocked.Decrement(ref active);
                    lock (latencies)
                    {
                        latencies.Add(timer.Elapsed.TotalMilliseconds);
                        peakWorkingSet = Math.Max(peakWorkingSet, Process.GetCurrentProcess().WorkingSet64);
                    }
                }
            });
        }
        var operation = Run(); Pump(operation, 120000); started.Stop(); latencies.Sort();
        var result = new
        {
            Pass = pass, DirectDecode = directDecode, PixelSide = pixelSide, Concurrency = concurrency, Sample = selected.Length, Images = selected.Count(i => !i.IsDirectory && FileFormats.Classify(i.Name) == FileFamily.Image),
            Pdfs = selected.Count(i => !i.IsDirectory && FileFormats.IsPdf(i.Name)), Folders = selected.Count(i => i.IsDirectory),
            Successful = successful, Failed = failed, Seconds = started.Elapsed.TotalSeconds, PeakActive = peak,
            MedianMs = latencies[latencies.Count / 2], P95Ms = latencies[(int)(latencies.Count * .95)],
            disk.Hits, disk.Misses, disk.Writes, disk.StoredBytes, ProviderCalls = provider.Calls, PeakProviderLoads = provider.PeakActive,
            InitialWorkingSet = initialWorkingSet, PeakWorkingSet = peakWorkingSet, Lanes = ContentWorkScheduler.Shared.Snapshot()
        };
        File.WriteAllText(Path.Combine(output, pass + "-" + concurrency + ".json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(JsonSerializer.Serialize(result));
        Check(peak <= concurrency && successful > 20 && disk.StoredBytes <= 512L << 20, "Real mixed-directory load respects task/capacity limits and retains more than twenty previews");
        if (pass == "warm") Check(disk.Hits > 20 && disk.Writes == 0 && provider.Calls == 0, "Fresh-process warm load reuses previews without calling the native generator");
    }
}
