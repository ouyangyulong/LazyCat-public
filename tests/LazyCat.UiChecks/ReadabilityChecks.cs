using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class ReadabilityProvider : ISystemThumbnailProvider
    {
        public bool PreferAllFiles => true;
        public int Calls;
        public Task<Bitmap?> ReadAsync(ContentLocation location, int width, CancellationToken token)
        { Calls++; return Task.FromResult<Bitmap?>(ResourceBitmap()); }
    }
    private sealed class ResidentProviderAvailability : IContentFileAvailability
    {
        public bool IsDataLess(ContentLocation location) => false;
        public FileAvailability ReadAvailability(ContentLocation location) => new(FileResidence.Local, true, Managed: true);
        public Task PrepareAsync(ContentLocation location, CancellationToken token) => Task.CompletedTask;
    }
    private static void CheckReadability(string fixture)
    {
        var budgetBefore = ResourceBudget.Shared.Used - ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-metadata");
        byte[] cover;
        using (var bitmap = ResourceBitmap()) using (var output = new MemoryStream())
        { bitmap.Save(output); cover = output.ToArray(); }
        void Epub(string path, bool declared, bool large = false, bool missing = false)
        {
            using var file = File.Create(path);
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
            {
                void Text(string name, string text) { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(text); }
                Text("META-INF/container.xml", "<container><rootfiles><rootfile full-path='book.opf'/></rootfiles></container>");
                Text("book.opf", "<package><metadata><title>Fixture</title></metadata><manifest><item id='body' href='body.xhtml' media-type='application/xhtml+xml'/>" +
                    (declared ? "<item id='cover' href='cover.png' media-type='image/png' properties='cover-image'/>" : "") +
                    (large ? "<item id='large' href='unused-0.png' media-type='image/png'/>" : "") + "</manifest><spine><itemref idref='body'/></spine></package>");
                Text("body.xhtml", "<html xmlns='http://www.w3.org/1999/xhtml'><body>readable</body></html>");
                if (declared && !missing) { using var entry = zip.CreateEntry("cover.png").Open(); entry.Write(cover); }
                if (large)
                {
                    var zero = new byte[1 << 20];
                    for (var i = 0; i < 17; i++)
                    { using var entry = zip.CreateEntry($"unused-{i}.png", CompressionLevel.Fastest).Open(); for (var j = 0; j < 33; j++) entry.Write(zero); }
                }
            }
            if (!large) file.SetLength(8192); // Same-length replacement proof below.
        }
        var path = Path.Combine(fixture, "cover.epub"); Epub(path, false);
        var modified = File.GetLastWriteTimeUtc(path);
        var provider = new ReadabilityProvider();
        var disk = new ThumbnailDiskCache(Path.Combine(fixture, "cache"), 1L << 20);
        using (var cache = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(new LocalContentSource()), provider), disk: disk))
        {
            var item = new ContentItem(ContentLocation.Local(path), "cover.epub", false, null);
            var identity = (Task)typeof(ThumbnailMemoryCache).GetMethod("Identify", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(cache, [item, 192, default(CancellationToken), null, false])!; Pump(identity);
            var observation = identity.GetType().GetProperty("Result")!.GetValue(identity)!;
            var legacy = observation.GetType().GetProperty("Key")!.GetValue(observation)!;
            var oldKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(legacy, legacy.GetType())));
            using (var oldPreview = ResourceBitmap()) Pump(disk.WriteAsync(oldKey, oldPreview, disk.Generation, default));
            var first = cache.ReadAsync(item, 192, default); Pump(first);
            Check(first.Result is null && provider.Calls == 0 && ContentDisplayIssues.Get(item.Location, ContentDisplayScope.Preview) is null,
                "A cover-free EPUB ignores legacy system covers and returns an icon without native/body-image search");
            Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("thumbnail-empty-status") > 0,
                "Confirmed absence has a bounded, budgeted session result");
            var again = cache.ReadAsync(item, 192, default); Pump(again);
            Check(again.Result is null && provider.Calls == 0, "Returning to a confirmed cover-free file does not launch native work");
            Epub(path, true); File.SetLastWriteTimeUtc(path, modified);
            var changed = cache.ReadAsync(item, 192, default); Pump(changed);
            using (changed.Result) Check(changed.Result is not null && provider.Calls == 0,
                "Same-length/time replacement invalidates cover absence and uses its new declared image");
            cache.Clear();
            Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("thumbnail-empty-status") == 0,
                "Clearing releases absent-cover status and proof ownership");
        }
        var emptyArchive = Path.Combine(fixture, "no-images.zip");
        using (var archive = ZipFile.Open(emptyArchive, ZipArchiveMode.Create)) archive.CreateEntry("notes.txt");
        using (var cache = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(new ZipContentSource()), provider), disk: disk))
        {
            var item = new ContentItem(ContentLocation.Local(emptyArchive), "no-images.zip", false, null);
            var work = cache.ReadAsync(item, 192, default); Pump(work);
            Check(work.Result is null && ResourceBudget.Shared.Snapshot().GetValueOrDefault("thumbnail-empty-status") > 0,
                "A valid archive without readable images also retains an icon-only result");
        }
        var malformed = Path.Combine(fixture, "missing-cover.epub"); Epub(malformed, true, missing: true);
        using (var cache = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(new LocalContentSource()), provider)))
        {
            var work = cache.ReadAsync(new(ContentLocation.Local(malformed), "missing-cover.epub", false, null), 192, default); Pump(work);
            Check(work.Result is null && ResourceBudget.Shared.Snapshot().GetValueOrDefault("thumbnail-empty-status") == 0,
                "A missing declared resource is not cached as confirmed absence");
        }
        var largePath = Path.Combine(fixture, "large-package.epub"); Epub(largePath, true, large: true);
        var open = EpubDocument.OpenAsync(largePath, default); Pump(open, 15000);
        Check(open.Result.Spine.Count == 1, "Unrequested package resources above 512 MiB do not reject the readable spine");
        var resource = open.Result.ReadWebResourceAsync("unused-0.png", default);
        try { Pump(resource); resource.Result.Dispose(); throw new Exception("Oversized requested resource was accepted"); }
        catch (ContentReadLimitException) { Check(true, "Actual requested resource retains its 32 MiB read limit"); }
        using (var server = new EpubResourceServer(open.Result))
        using (var client = new HttpClient())
        {
            var response = client.GetAsync(server.Url("unused-0.png")); Pump(response);
            Check((int)response.Result.StatusCode == 413, "Oversized requested resources return 413 without claiming file corruption"); response.Result.Dispose();
            var body = client.GetAsync(server.Url("body.xhtml")); Pump(body);
            Check(body.Result.IsSuccessStatusCode, "An oversized unused resource does not poison later chapter requests"); body.Result.Dispose();
        }
        using (var zip = ZipFile.Open(largePath, ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry("book.opf")!; string text;
            using (var reader = new StreamReader(entry.Open())) text = reader.ReadToEnd();
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("book.opf").Open());
            writer.Write(text.Replace("href='cover.png'", "href='unused-0.png'"));
        }
        var oversizedCover = EpubDocument.ReadCoverAsync(largePath, default);
        try { Pump(oversizedCover); oversizedCover.Result?.Dispose(); throw new Exception("Oversized declared cover accepted"); }
        catch (ContentReadLimitException) { Check(true, "Declared covers enforce their resource limit before reserving or allocating input buffers"); }
        Check(ContentDisplayIssues.Reason(ContentLocation.Local(largePath), new ContentReadLimitException("资源读取限制")) == "资源读取限制",
            "Read limits retain their cause instead of claiming damage or an unknown image format");
        Check(ContentDisplayIssues.Reason(ContentLocation.Local(largePath), new InvalidDataException()) == "EPUB 内容无法解析。",
            "Malformed EPUB errors are identified as document errors");

        // Same-path requests for two thumbnail sizes must not hash the file twice.
        var source = Path.Combine(fixture, "shared.psd"); using (var file = File.Create(source)) file.SetLength(64L << 20);
        var proofSupported = typeof(ThumbnailMemoryCache).Assembly.GetType("LazyCat.Services.LocalPreviewRevision")!
            .GetMethod("Capture", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [source]) is not null;
        var managedThumbnails = new ThumbnailService(new ContentSources(new LocalContentSource()), provider, new ResidentProviderAvailability());
        var sharedItem = new ContentItem(ContentLocation.Local(source), "shared.psd", false, 64L << 20);
        if (OperatingSystem.IsWindows() && proofSupported)
        {
            using var cache = new ThumbnailMemoryCache(managedThumbnails, disk: disk);
            var small = cache.ReadAsync(sharedItem, 192, default);
            var bigger = cache.ReadAsync(sharedItem, 256, default);
            Pump(Task.WhenAll(small, bigger), 15000);
            using (small.Result) using (bigger.Result)
                Check(small.Result is not null && bigger.Result is not null && cache.ValidationBytes == 0,
                    "Both thumbnail sizes reuse the trusted Windows file version without hashing");
        }
        else
        {
            using (var cache = new ThumbnailMemoryCache(managedThumbnails, disk: disk))
            {
                var block = ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.LargePreviewValidation).AsTask(); Pump(block);
                var small = cache.ReadAsync(sharedItem, 192, default); var bigger = cache.ReadAsync(sharedItem, 256, default);
                WaitUntil(() => ContentWorkScheduler.Shared.Snapshot().Single(x => x.Lane == "large-preview-validation").Waiting == 1);
                block.Result.Dispose(); Pump(Task.WhenAll(small, bigger), 15000);
                using (small.Result) using (bigger.Result)
                    Check(!proofSupported || cache.ValidationBytes == 64L << 20, "Concurrent sizes share one complete source fingerprint on supported local filesystems");
            }
            using (var cache = new ThumbnailMemoryCache(managedThumbnails, disk: disk))
            using (var cancel = new CancellationTokenSource())
            {
                var block = ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.LargePreviewValidation).AsTask(); Pump(block);
                var abandoned = cache.ReadAsync(sharedItem, 192, cancel.Token);
                var retained = cache.ReadAsync(sharedItem, 256, default);
                WaitUntil(() => ContentWorkScheduler.Shared.Snapshot().Single(x => x.Lane == "large-preview-validation").Waiting == 1);
                cancel.Cancel();
                try { Pump(abandoned); throw new Exception("Cancelled proof waiter completed normally"); }
                catch (OperationCanceledException) { Check(true, "A cancelled source-proof waiter exits without retaining its hash slot"); }
                block.Result.Dispose(); Pump(retained, 15000);
                using (retained.Result) Check(retained.Result is not null, "Cancelling one proof waiter does not cancel another thumbnail size");
            }
        }
        Pump(disk.ClearAsync());
        CheckReadAheadBudget(fixture);
        Pump(Task.Delay(100));
        if (ResourceBudget.Shared.Used - ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-metadata") != budgetBefore) Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(ResourceBudget.Shared.Snapshot()));
        Check(ResourceBudget.Shared.Used - ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-web-metadata") == budgetBefore, "Readability checks release cache, status, source and page reservations");
        Console.WriteLine("Readability checks passed.");
    }
    private sealed class ReadAheadDecoder : IPageDecoder
    {
        public int Calls;
        public Task<Bitmap> DecodeAsync(ContentLocation location, CancellationToken token)
        {
            Calls++;
            return Task.FromResult<Bitmap>(new WriteableBitmap(new PixelSize(4096, 4096), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul));
        }
    }
    private static void CheckReadAheadBudget(string fixture)
    {
        var path = Path.Combine(fixture, "read-ahead.zip"); File.WriteAllText(path, "identity only");
        var pages = Enumerable.Range(0, 3).Select(i => new ContentItem(new(path, $"{i}.jpg"), $"{i}.jpg", false, 128L << 20)).ToArray();
        var decoder = new ReadAheadDecoder();
        using var cache = new ReadingPageCache(decoder);
        cache.Configure(pages, 0, 0, new(4096, 4096), 1);
        var current = cache.ReadAsync(pages[0].Location, new(4096, 4096), default); Pump(current);
        using var shown = current.Result;
        var available = ResourceBudget.Shared.Limit * 28 / 100;
        using var competing = ResourceBudget.Shared.Reserve("test-other-content", Math.Max(0, ResourceBudget.Shared.Limit - ResourceBudget.Shared.Used - available));
        Check(!ResourceBudget.Shared.UnderPressure, "Read-ahead fixture is below the generic 75 percent pressure threshold");
        cache.StartPrefetch(); Pump(Task.Delay(100));
        Check(decoder.Calls == 1 && cache.Count == 1, "Encoded input plus decode scratch stops speculative work before allocating another page");
    }
}
