using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;
using ICSharpCode.SharpZipLib.Zip;

internal static partial class Program
{
    private static void CheckCloudRefresh(string fixture)
    {
        var localPath = Path.Combine(fixture, "local.png");
        using (var pixels = new SkiaSharp.SKBitmap(24, 36))
        using (var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(localPath, encoded.ToArray());
        var cloudPath = Path.Combine(fixture, "waiting.png"); File.Copy(localPath, cloudPath);
        var local = ContentLocation.Local(localPath); var cloud = ContentLocation.Local(cloudPath);
        var availability = new WaitingCloudFile(cloud);
        var sources = new ContentSources(new LocalContentSource(), new ZipContentSource());
        var decoder = new ImagePageDecoder(sources, availability);
        var thumbnails = new ThumbnailService(sources, availability: availability);
        Check(!decoder.CanPrefetch(cloud) && decoder.CanPrefetch(local), "Background reading prefetch skips cloud-only sources without blocking local neighbors");
        var wrapped = new OfficePageDecoder(decoder, () => null);
        using (var cache = new ReadingPageCache(wrapped))
        {
            cache.Configure([new(local, "local.png", false, null), new(cloud, "waiting.png", false, null)], 0, 0, default, 1);
            cache.StartPrefetch(); Pump(Task.Delay(80));
            Check(!wrapped.CanPrefetch(cloud) && availability.Waiters == 0,
                "The window's Office decoder wrapper preserves cloud prefetch restrictions before any preparation starts");
        }
        using (var cancellation = new CancellationTokenSource())
        {
            var waiting = decoder.DecodeAsync(cloud, cancellation.Token);
            Check(!waiting.IsCompleted && availability.Waiters == 1, "An explicit cloud open waits for materialization before decoding");
            var page = decoder.DecodeAsync(local, default); Pump(page);
            using (page.Result) Check(page.Result.PixelSize == new PixelSize(24, 36) && !waiting.IsCompleted,
                "The same reader decodes a local page while a cloud request is still waiting");
            var thumb = thumbnails.ReadAsync(new(local, "local.png", false, null), default); Pump(thumb);
            using (thumb.Result) Check(thumb.Result is not null && !waiting.IsCompleted,
                "A cloud download wait holds neither the global image permit nor the thumbnail pipeline");
            var cloudThumb = thumbnails.ReadAsync(new(cloud, "waiting.png", false, null), cancellation.Token);
            Pump(cloudThumb);
            Check(cloudThumb.Result is null && availability.Waiters == 1,
                "Automatic cloud image previews do not start a download or acquire preparation slots");
            var archiveThumb = thumbnails.ReadAsync(new(new(cloudPath, ""), "waiting.zip", false, null), cancellation.Token);
            Pump(archiveThumb);
            Check(archiveThumb.Result is null && availability.Waiters == 1,
                "Automatic cloud archive previews never open the container or start hydration");
            cancellation.Cancel();
            try { Pump(Task.WhenAll(new Task[] { waiting, cloudThumb, archiveThumb })); throw new Exception("Cloud wait ignored cancellation"); }
            catch (OperationCanceledException) { Check(true, "Switching away cancels the caller without waiting for cloud data"); }
        }
        availability.Ready.TrySetResult(); availability.Offline = false;
        var residentAvailability = new WaitingCloudFile(cloud) { Offline = false, WaitingForAccess = true };
        var residentDecoder = new ImagePageDecoder(sources, residentAvailability);
        using (var cancellation = new CancellationTokenSource())
        {
            var waitingPage = residentDecoder.DecodeAsync(cloud, cancellation.Token);
            var waitingThumbnail = new ThumbnailService(sources, availability: residentAvailability)
                .ReadAsync(new(cloud, "waiting.png", false, null), cancellation.Token);
            var page = residentDecoder.DecodeAsync(local, default); Pump(page);
            using (page.Result) Check(!waitingPage.IsCompleted && !waitingThumbnail.IsCompleted && residentAvailability.Waiters == 2,
                "A resident cloud provider waiting for access does not block local reading or own the image permit");
            cancellation.Cancel();
            try { Pump(Task.WhenAll(new Task[] { waitingPage, waitingThumbnail })); throw new Exception("Resident provider access ignored cancellation"); }
            catch (OperationCanceledException) { Check(true, "Resident cloud access probes cancel promptly for both reading and preview"); }
        }
        var retry = decoder.DecodeAsync(cloud, default); Pump(retry);
        using (retry.Result) Check(!FilePlaceholderPages.IsPlaceholder(retry.Result), "A materialized file can be retried in the same reader");
        availability.Failure = new IOException("temporary provider failure");
        var failed = decoder.DecodeAsync(cloud, default); Pump(failed);
        using (failed.Result) Check(FilePlaceholderPages.IsPlaceholder(failed.Result)
            && ContentDisplayIssues.Get(cloud, ContentDisplayScope.Reading) is not null,
            "A cloud preparation failure uses the existing failure page and remains retryable");
        availability.Failure = null;
        retry = decoder.DecodeAsync(cloud, default); Pump(retry);
        using (retry.Result) Check(!FilePlaceholderPages.IsPlaceholder(retry.Result)
            && ContentDisplayIssues.Get(cloud, ContentDisplayScope.Reading) is null,
            "Retrying a transient cloud failure clears the stale failure notice");
        Check(!MacFileSystem.IsDataLess(localPath) && !MacFileSystem.IsDataLess(Path.Combine(fixture, "missing.png")),
            "The platform placeholder query accepts resident files and missing paths without downloading");
        CheckCloudThumbnailScheduling(fixture, local, cloud);
        CheckCloudAvailabilityDuringIconRequest(localPath, cloud);
        CheckManualCloudRefresh(fixture, localPath);
        CheckCloudBadges(fixture, localPath);
        CheckLocalFilesHaveNoCloudBadges(fixture, localPath);
        CheckForegroundImagePriority();
        CheckIndependentTreeRefresh(fixture);
        CheckBoundedTreeRefresh(fixture);
        CheckReadingRefreshSnapshot(fixture, localPath);
        if (OperatingSystem.IsMacOS()) { CheckSystemFileStatus(fixture); CheckSystemZipEncodings(fixture); CheckResidentCloudSamples(); }
    }

    private sealed class WaitingCloudFile(ContentLocation cloud) : IContentFileAvailability
    {
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Waiters;
        public HashSet<string> OtherPaths = new();
        public volatile bool Offline = true;
        public bool WaitingForAccess;
        public Exception? Failure;
        private bool Matches(ContentLocation location) => location.FilePath == cloud.FilePath || OtherPaths.Contains(location.FilePath);
        public bool IsDataLess(ContentLocation location) => Offline && Matches(location);
        public FileAvailability ReadAvailability(ContentLocation location) => Matches(location)
            ? Offline ? new(FileResidence.Cloud, false, Managed: true) : new(FileResidence.Local, true, Managed: true)
            : FileAvailability.Read(location.FilePath);
        public Task PrepareAsync(ContentLocation location, CancellationToken token)
        {
            if (!Matches(location)) return Task.CompletedTask;
            if (Failure is not null) return Task.FromException(Failure);
            if (!Offline && !WaitingForAccess) return Task.CompletedTask;
            Waiters++;
            return Ready.Task.WaitAsync(token);
        }
    }
    private static void CheckCloudBadges(string fixture, string imagePath)
    {
        var states = new[] { new FileAvailability(FileResidence.Local, true, Managed: true), new(FileResidence.Pinned, true, Managed: true),
            new(FileResidence.Cloud, false, Managed: true), new(FileResidence.Local, true, true, Managed: true), new(FileResidence.Unknown, false, Managed: true) };
        var entries = states.Select((state, i) =>
        {
            var entry = new FileEntry(new(ContentLocation.Local(imagePath), new[] { "已在本地", "始终在本地", "仅云端", "同步中", "状态未知" }[i], false, null));
            entry.SetAvailability(state);
            if (state.CanPreview) entry.SetThumbnail(new Bitmap(imagePath));
            return entry;
        }).ToArray();
        var grid = new LazyCat.Controls.FileGrid();
        var window = new Window { Width = 1450, Height = 360, Content = grid, RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light };
        try
        {
            window.Show(); grid.SetEntries(entries); Pump(grid.LayoutCompletion); Pump(Task.Delay(80));
            Check(entries[0].LocallyAvailable && entries[1].AlwaysAvailable && entries[2].CloudOnly && entries[3].Syncing && entries[4].AvailabilityUnknown,
                "The grid exposes distinct hollow, solid, cloud, transferring and unknown badges");
            Check(entries[3].HasThumbnail && !entries[2].HasThumbnail, "A transferring local file keeps its cover while a cloud-only file does not");
            entries[2].SetThumbnail(new Bitmap(imagePath));
            Check(!entries[2].HasThumbnail, "A late cover cannot revive a file already reported as cloud-only");
            using var preview = new RenderTargetBitmap(new PixelSize(1450, 360));
            preview.Render((Control)window.Content!); preview.Save(Path.Combine(fixture, "cloud-badges.png"));
            var badges = grid.GetVisualDescendants().OfType<Grid>().Where(control => control.Width == 22 && control.Height == 22).ToArray();
            for (var i = 0; i < badges.Length; i++)
            {
                badges[i].DataContext = badges[i].DataContext;
                ((Panel)badges[i].Parent!).Children.Remove(badges[i]);
                badges[i].Margin = default;
                badges[i].HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
                badges[i].VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
                badges[i].Measure(new Size(22, 22)); badges[i].Arrange(new Rect(0, 0, 22, 22));
                using var detail = new RenderTargetBitmap(new PixelSize(88, 88), new Vector(384, 384));
                detail.Render(badges[i]); detail.Save(Path.Combine(fixture, $"cloud-badge-{i}.png"));
            }
        }
        finally { window.Close(); grid.SetEntries(Array.Empty<FileEntry>()); foreach (var entry in entries) entry.Dispose(); }
    }

    private static void CheckCloudThumbnailScheduling(string fixture, ContentLocation local, ContentLocation cloud)
    {
        var otherPath = Path.Combine(fixture, "other-cloud.png"); File.Copy(local.FilePath, otherPath);
        var availability = new WaitingCloudFile(cloud) { WaitingForAccess = true };
        availability.OtherPaths.Add(otherPath);
        using var first = new FileEntry(new(cloud, "waiting.png", false, null));
        using var second = new FileEntry(new(ContentLocation.Local(otherPath), "other-cloud.png", false, null));
        using var ready = new FileEntry(new(local, "local.png", false, null));
        using var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(new LocalContentSource()), availability: availability));
        loader.SetVisible([first, second, ready]);
        WaitUntil(() => ready.HasThumbnail && !loader.HasPending);
        Check(!first.HasThumbnail && !second.HasThumbnail && availability.Waiters == 0,
            "Cloud-only entries leave local cover work available without starting downloads");
        availability.Offline = false; availability.WaitingForAccess = false;
        availability.Ready.TrySetResult();
        loader.MaintainResources();
        WaitUntil(() => first.HasThumbnail && second.HasThumbnail);
        Check(ready.HasThumbnail && first.Availability.CanPreview && second.Availability.CanPreview,
            "Externally downloaded files regain covers without discarding other covers");
        availability.Offline = true; loader.MaintainResources();
        WaitUntil(() => !first.HasThumbnail && !second.HasThumbnail && first.CloudOnly && second.CloudOnly);
        Check(ready.HasThumbnail, "Releasing local cloud content removes stale covers while keeping unrelated local covers");
    }

    private static void CheckCloudAvailabilityDuringIconRequest(string localPath, ContentLocation cloud)
    {
        var availability = new WaitingCloudFile(cloud);
        var icons = new PendingCloudIcon(localPath);
        using var entry = new FileEntry(new(cloud, "waiting.png", false, null));
        using var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(new LocalContentSource()),
            availability: availability), icons);
        try
        {
            loader.SetVisible([entry]);
            WaitUntil(() => entry.CloudOnly && icons.Started);
            availability.Offline = false;
            loader.MaintainResources();
            WaitUntil(() => entry.LocallyAvailable && entry.HasThumbnail);
            Check(icons.Token.IsCancellationRequested && !icons.Release.Task.IsCompleted,
                "A downloaded file replaces an in-flight cloud icon and loads its own thumbnail");
        }
        finally { icons.Release.TrySetResult(); }
        WaitUntil(() => !loader.HasPending);
        Check(entry.LocallyAvailable && entry.HasThumbnail && entry.SystemIcon is null && availability.Waiters == 0,
            "A late cloud icon cannot overwrite the new thumbnail or cause content preparation");
    }

    private sealed class PendingCloudIcon(string image) : ISystemIconProvider
    {
        public bool Started { get; private set; }
        public CancellationToken Token { get; private set; }
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<Bitmap?> ReadAsync(ContentItem item, CancellationToken token)
        {
            Started = true;
            Token = token;
            await Release.Task; // Simulate a native handler still returning its resources after cancellation.
            return new Bitmap(image);
        }
    }

    private static void CheckManualCloudRefresh(string fixture, string image)
    {
        var folder = Directory.CreateDirectory(Path.Combine(fixture, "refresh-folder")).FullName;
        var path = Path.Combine(folder, "refresh-item.png");
        File.Copy(image, path, overwrite: true);
        var stamp = SourceVersion.Capture(path);
        var availability = new WaitingCloudFile(ContentLocation.Local(path));
        var source = new BoundedRefreshSource();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "manual-recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(fixture, "manual-sort.json")), contentSources: new ContentSources(source),
            locationProvider: () => [new BrowserLocation("Refresh fixture", folder)],
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "manual-thumbs.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "manual-theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "manual-playback.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(fixture, "manual-window.json")), thumbnailAvailability: availability)
            { Opacity = 0, ShowInTaskbar = false, Position = new(-20000, -20000) };
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        ((Avalonia.Threading.DispatcherTimer)typeof(MainWindow).GetField("resourceTimer", flags)!.GetValue(window)!).Stop();
        var grid = window.FindControl<LazyCat.Controls.FileGrid>("FileList")!;
        var loader = (VisibleThumbnailLoader)typeof(MainWindow).GetField("thumbnailLoader", flags)!.GetValue(window)!;
        FileEntry Current() => ((List<FileEntry>)typeof(MainWindow).GetField("currentEntries", flags)!.GetValue(window)!).Single();
        window.Show();
        Layout(window, 1100, 650);
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, null, [typeof(string), typeof(string)], null)!;
            Pump((Task)open.Invoke(window, [folder, null])!);
            Layout(window, 1100, 650);
            var old = Current();
            WaitUntil(() => old.CloudOnly && !loader.HasPending);
            grid.Select(old);
            var folderRefresh = window.FindControl<Button>("RefreshFolderButton")!;
            source.Block = true;
            availability.Offline = false;
            folderRefresh.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => old.LocallyAvailable && old.HasThumbnail);
            Check(source.Started > 0 && ReferenceEquals(old, Current()) && grid.SelectedEntry == old,
                "Manual refresh updates the visible badge and thumbnail before directory relisting returns");
            source.Release.TrySetResult();
            WaitUntil(() => !ReferenceEquals(old, Current()) && Current().LocallyAvailable && Current().HasThumbnail
                && grid.SelectedEntry == Current() && !loader.HasPending);
            Check(SourceVersion.Capture(path) == stamp && availability.Waiters == 0,
                "The refreshed grid preserves selection and recognizes residency without a size or timestamp change");
        }
        finally { source.Release.TrySetResult(); window.Close(); }
    }

    private static void CheckForegroundImagePriority()
    {
        var type = typeof(ImagePageDecoder).Assembly.GetType("LazyCat.Services.ImageReadGate")!;
        Task<IDisposable> Enter(string method, CancellationToken token = default) =>
            ((ValueTask<IDisposable>)type.GetMethod(method)!.Invoke(null, [token])!).AsTask();
        var held = Enter("EnterAsync"); Pump(held);
        var background = Enter("EnterAsync");
        var animation = Enter("EnterAnimationAsync");
        using var cancelled = new CancellationTokenSource();
        var obsolete = Enter("EnterReadingAsync", cancelled.Token); cancelled.Cancel();
        var foreground = Enter("EnterReadingAsync");
        held.Result.Dispose(); Pump(foreground);
        Check(obsolete.IsCanceled && !background.IsCompleted && !animation.IsCompleted,
            "The current reading page precedes queued previews and cancelled requests without adding concurrent decoders");
        foreground.Result.Dispose(); Pump(background);
        Check(!animation.IsCompleted, "Pending previews still precede animation continuation");
        background.Result.Dispose(); Pump(animation); animation.Result.Dispose();
        var next = Enter("EnterAsync"); Pump(next); next.Result.Dispose();
        Check(true, "Priority and cancelled requests leave the single decode permit usable");
    }

    private sealed class SlowRefreshSource(string slow) : IContentSource, IFolderCoverSource
    {
        private readonly LocalContentSource local = new();
        public readonly TaskCompletionSource<IReadOnlyList<ContentItem>> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Block;
        public int Waiting;
        public int FastRefreshes;
        public bool CanHandle(ContentLocation location) => location.IsLocal;
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false)
        {
            if (Block && directoriesOnly)
            {
                if (location.FilePath == slow) { Waiting++; return Release.Task.WaitAsync(token); }
                FastRefreshes++;
            }
            return local.ListAsync(location, token, directoriesOnly);
        }
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token) => local.OpenReadAsync(location, token);
        public Task<ContentItem?> FindCoverAsync(ContentLocation location, CancellationToken token) => local.FindCoverAsync(location, token);
        public ContentLocation? GetParent(ContentLocation location) => local.GetParent(location);
    }

    private sealed class BoundedRefreshSource : IContentSource
    {
        private readonly LocalContentSource local = new();
        public bool Block;
        public int Active, Peak, Started;
        public TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CanHandle(ContentLocation location) => location.IsLocal;
        public async Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false)
        {
            if (!Block) return await local.ListAsync(location, token, directoriesOnly);
            Started++; Active++; Peak = Math.Max(Peak, Active);
            try { await Release.Task.WaitAsync(token); return await local.ListAsync(location, token, directoriesOnly); }
            finally { Active--; }
        }
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token) => local.OpenReadAsync(location, token);
        public Task<ContentItem?> FindCoverAsync(ContentLocation location, CancellationToken token) => local.FindCoverAsync(location, token);
        public ContentLocation? GetParent(ContentLocation location) => local.GetParent(location);
    }
    private static void CheckBoundedTreeRefresh(string fixture)
    {
        var source = new BoundedRefreshSource(); var sources = new ContentSources(source);
        var nodes = Enumerable.Range(0, 20).Select(i => new FolderNode("branch" + i,
            ContentLocation.Local(Directory.CreateDirectory(Path.Combine(fixture, "bounded-tree", i.ToString())).FullName), sources)
            { IsExpanded = true }).ToArray();
        Pump(Task.WhenAll(nodes.Select(node => node.LoadChildrenAsync())));
        var section = new FolderNode("bounded", ContentLocation.Local(fixture), sources, section: true);
        section.SetSectionChildren(nodes); source.Block = true;
        var refresh = FolderNode.RefreshRootsAsync(nodes, default);
        WaitUntil(() => source.Active == 4);
        Check(source.Started == 4 && !refresh.IsCompleted, "Tree refresh across separate roots admits only four branches while native reads remain pending");
        source.Release.SetResult(); Pump(refresh);
        Check(source.Started == 20 && source.Peak <= 4 && nodes.All(node => node.HasLoaded),
            "Bounded tree workers refresh every branch without truncation or excess in-flight reads");
        source.Release = new(TaskCreationOptions.RunContinuationsAsynchronously); source.Started = 0;
        using var cancellation = new CancellationTokenSource();
        refresh = section.RefreshLoadedAsync(cancellation.Token); WaitUntil(() => source.Active == 4); cancellation.Cancel();
        try { Pump(refresh); throw new Exception("Canceled tree traversal completed successfully"); }
        catch (OperationCanceledException)
        { Check(source.Active == 0 && source.Started == 4, "Canceling a tree refresh drains its workers and never starts queued branches"); }
    }
    private static void CheckIndependentTreeRefresh(string fixture)
    {
        var slowPath = Directory.CreateDirectory(Path.Combine(fixture, "slow-tree")).FullName;
        var fastPath = Directory.CreateDirectory(Path.Combine(fixture, "fast-tree")).FullName;
        var controlled = new SlowRefreshSource(slowPath); var sources = new ContentSources(controlled);
        var slow = new FolderNode("slow", ContentLocation.Local(slowPath), sources) { IsExpanded = true };
        var fast = new FolderNode("fast", ContentLocation.Local(fastPath), sources) { IsExpanded = true };
        Pump(Task.WhenAll(slow.LoadChildrenAsync(), fast.LoadChildrenAsync()));
        var section = new FolderNode("位置", ContentLocation.Local(fixture), sources, section: true);
        section.SetSectionChildren([slow, fast]);
        controlled.Block = true;
        Directory.CreateDirectory(Path.Combine(fastPath, "fresh"));
        var refresh = section.RefreshLoadedAsync(default);
        WaitUntil(() => fast.HasLoaded && fast.Children.Any(node => node.Name == "fresh"));
        Check(controlled.Waiting == 1 && controlled.FastRefreshes == 1 && !refresh.IsCompleted,
            "A slow cloud tree branch does not delay an independent local branch refresh");
        controlled.Release.TrySetResult([]); Pump(refresh);
        Check(slow.HasLoaded && fast.HasLoaded, "A complete refresh still waits for and retains both branch results");
    }

    private static void CheckReadingRefreshSnapshot(string fixture, string image)
    {
        var slowPath = Directory.CreateDirectory(Path.Combine(fixture, "window-slow-tree")).FullName;
        var controlled = new SlowRefreshSource(slowPath); var sources = new ContentSources(controlled, new ZipContentSource());
        var archive = Path.Combine(fixture, "refresh-reading.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
        { using var output = zip.CreateEntry("page.png").Open(); using var input = File.OpenRead(image); input.CopyTo(output); }
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(fixture, "sort.json")), contentSources: sources,
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumbs.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "playback.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")))
            { Opacity = 0, ShowInTaskbar = false, Position = new(-20000, -20000) };
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        window.Show();
        try
        {
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [archive])!, 15000);
            WaitUntil(() => window.FindControl<Image>("PageImage")!.Source is not null);
            var slow = new FolderNode("slow", ContentLocation.Local(slowPath), sources) { IsExpanded = true };
            Pump(slow.LoadChildrenAsync());
            var section = new FolderNode("已打开文件夹", ContentLocation.Local(fixture), sources, section: true);
            section.SetSectionChildren([slow]);
            var roots = (System.Collections.ObjectModel.ObservableCollection<FolderNode>)typeof(MainWindow).GetField("folderRoots", flags)!.GetValue(window)!;
            roots.Add(section); controlled.Block = true;
            var page = window.FindControl<Image>("PageImage")!.Source;
            var refresh = (Task)typeof(MainWindow).GetMethod("RefreshCurrentDirectory", flags)!.Invoke(window, null)!;
            Pump(refresh, 15000);
            Check(controlled.Waiting == 0 && window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible
                && !window.FindControl<LazyCat.Controls.FileGrid>("FileList")!.IsVisible,
                "Refreshing while reading keeps the reading snapshot and does not start sidebar content work");
            Check(ReferenceEquals(page, window.FindControl<Image>("PageImage")!.Source),
                "Refreshing while reading preserves the current page without reloading the archive");
        }
        finally { controlled.Release.TrySetResult([]); window.Close(); }
    }

    private static void CheckSystemZipEncodings(string fixture)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            foreach (var page in new[] { 936, 932, 65001 })
            {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(page == 932 ? "ja-JP" : "zh-CN");
                var archive = Path.Combine(fixture, "legacy-" + page + ".zip");
                var member = page == 932 ? "さあ、やってみよう/画像01.txt" : "来来日本語かな/画像01.txt";
                using (var zip = new ZipOutputStream(File.Create(archive), StringCodec.FromCodePage(page).WithForcedLegacyEncoding()))
                {
                    zip.PutNextEntry(new ZipEntry(member) { IsUnicodeText = false });
                    zip.Write(Encoding.UTF8.GetBytes("selected bytes")); zip.CloseEntry();
                    zip.PutNextEntry(new ZipEntry("outside.txt") { IsUnicodeText = false }); zip.WriteByte(42); zip.CloseEntry(); zip.Finish();
                }
                var before = SHA256.HashData(File.ReadAllBytes(archive));
                var tool = new MacSystemArchiveTool(); var can = tool.CanExtractAsync(archive, default); Pump(can);
                Check(can.Result, "System ZIP extraction accepts the same filename encoding as LazyCat: " + page);
                var destination = Path.Combine(fixture, "extracted-" + page);
                Pump(ZipExtraction.ExtractAsync(tool, new(archive, member[..member.LastIndexOf('/')]), [new(new(archive, member), "画像01.txt", false, null)],
                    destination, ExtractionConflict.Ask, default));
                Check(File.ReadAllText(Path.Combine(destination, member)) == "selected bytes" && !File.Exists(Path.Combine(destination, "outside.txt")),
                    "Real system ZIP extraction preserves exact selected encoded paths: " + page);
                Check(SHA256.HashData(File.ReadAllBytes(archive)).SequenceEqual(before), "Encoded ZIP source remains unchanged: " + page);
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }

    private static void CheckResidentCloudSamples()
    {
        var imagePath = Environment.GetEnvironmentVariable("LAZYCAT_TEST_CLOUD_IMAGE");
        var archivePath = Environment.GetEnvironmentVariable("LAZYCAT_TEST_CLOUD_ZIP");
        if (imagePath is null || archivePath is null)
        { Console.WriteLine("SKIP: set LAZYCAT_TEST_CLOUD_IMAGE and LAZYCAT_TEST_CLOUD_ZIP for read-only resident-provider sample checks"); return; }
        var imageHash = SHA256.HashData(File.ReadAllBytes(imagePath));
        var archiveHash = SHA256.HashData(File.ReadAllBytes(archivePath));
        var location = ContentLocation.Local(imagePath);
        var sources = new ContentSources(new LocalContentSource(), new ZipContentSource());
        var page = new ImagePageDecoder(sources).DecodeAsync(location, default); Pump(page, 15000);
        using (page.Result) Check(!FilePlaceholderPages.IsPlaceholder(page.Result), "The provided resident OneDrive image decodes through the real provider access path");
        var thumbnail = new ThumbnailService(sources).ReadAsync(new(location, Path.GetFileName(imagePath), false, null), default); Pump(thumbnail, 15000);
        using (thumbnail.Result) Check(thumbnail.Result is not null, "The provided resident OneDrive image also produces its preview");
        var list = new ZipContentSource().ListAsync(ZipContentSource.Root(archivePath), default); Pump(list, 15000);
        var capability = new MacSystemArchiveTool().CanExtractAsync(archivePath, default); Pump(capability);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(archivePath))
            Check(zip.Entries.Any(entry => entry.IsEncrypted) && !capability.Result && list.Result.Count > 0,
                "The provided encrypted ZIP remains browsable while system extraction correctly stays disabled");
        Check(SHA256.HashData(File.ReadAllBytes(imagePath)).SequenceEqual(imageHash)
            && SHA256.HashData(File.ReadAllBytes(archivePath)).SequenceEqual(archiveHash),
            "Read-only real OneDrive sample checks preserve both original files byte for byte");
    }
}
