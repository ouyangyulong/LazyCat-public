using System.Collections;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static readonly Type ResourceGate = typeof(ImagePageDecoder).Assembly.GetType("LazyCat.Services.ImageReadGate")!;
    private static Task<IDisposable> ResourceEnter(string method, CancellationToken token = default) =>
        ((ValueTask<IDisposable>)ResourceGate.GetMethod(method)!.Invoke(null, [token])!).AsTask();
    private static int ResourceQueue(string name)
    {
        var priority = name switch
        {
            "reading" => ContentWorkPriority.Reading,
            "speculative" => ContentWorkPriority.Prefetch,
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };
        return ContentWorkScheduler.Shared.Snapshot().Single(lane => lane.Lane == "pixels").Queued.GetValueOrDefault(priority);
    }
    private static Bitmap ResourceBitmap() => new WriteableBitmap(new PixelSize(8, 8), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    private sealed class ResourceDecoder : IPageDecoder
    {
        public int Calls;
        public bool Fail;
        public Task<Bitmap> DecodeAsync(ContentLocation location, CancellationToken token) => DecodeAsync(location, token, default);
        public async Task<Bitmap> DecodeAsync(ContentLocation location, CancellationToken token, PageDecodeSize size)
        {
            using var permit = await ResourceEnter("EnterReadingAsync", token);
            Interlocked.Increment(ref Calls);
            if (Fail) return await FilePlaceholderPages.FromFailureAsync(location, new IOException("Transient fixture"), token);
            ContentDisplayIssues.Set(location, ContentDisplayScope.Reading, null, ContentDisplayIssues.Capture(location));
            return ResourceBitmap();
        }
    }

    private sealed class ResourceIcons : ISystemIconProvider
    {
        public List<TaskCompletionSource<Bitmap?>> Pending { get; } = new();
        public Task<Bitmap?> ReadAsync(ContentItem item, CancellationToken token)
        {
            var pending = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Pending.Add(pending); return pending.Task; // Mimic a native handler that cannot stop immediately.
        }
    }

    private static void CheckResources(string fixture)
    {
        CheckThumbnailReuse(fixture);
        CheckReadingSourceChanges(fixture);
        using (var pixels = new SkiaSharp.SKBitmap(2, 3))
        using (var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
            File.WriteAllBytes(Path.Combine(fixture, "dimensions.bmp"), encoded.ToArray());
        CheckReadingCache(fixture);
        CheckLargeDecodeCoordination(fixture);
        CheckForegroundImagePriority();
        CheckStaleThumbnails(fixture);
        var held = ResourceEnter("EnterAsync"); Pump(held);
        using (var cancellation = new CancellationTokenSource())
        {
            var obsolete = Enumerable.Range(0, 1000).Select(_ => ResourceEnter("EnterReadingAsync", cancellation.Token)).ToArray();
            cancellation.Cancel();
            WaitUntil(() => obsolete.All(task => task.IsCanceled));
            Check(ResourceQueue("reading") == 0 && obsolete.All(task => task.IsCanceled), "Canceled requests leave no stale nodes in the decode queue");
        }
        held.Result.Dispose();

        var pages = Enumerable.Range(0, 8).Select(i => new ContentItem(ContentLocation.Local(Path.Combine(fixture, $"{i}.png")), $"{i}.png", false, null)).ToArray();
        var decoder = new ResourceDecoder();
        var beforePressure = ResourceBudget.Shared.Snapshot().GetValueOrDefault("reading-pixels");
        using (var pressured = new ReadingPageCache(new ResourceDecoder()))
        {
            pressured.Configure(pages, 0, 0, default, 1);
            var shown = pressured.ReadAsync(pages[0].Location, default, default); Pump(shown);
            using var display = shown.Result;
            try
            {
                ResourceBudget.Shared.UpdatePressure(95, 100, 0);
                pressured.TrimForPressure();
                Check(pressured.Count == 0 && ResourceBudget.Shared.Snapshot()["reading-pixels"] == beforePressure + 256,
                    "Pressure eviction retains the reservation for a bitmap still held by the visible display");
                using var saved = new MemoryStream(); display.Bitmap.Save(saved);
                Check(saved.Length > 0, "Pressure retreat leaves the displayed page usable after cache eviction");
                pressured.StartPrefetch(); Pump(Task.Delay(25));
                Check(pressured.Count == 0, "Memory pressure suppresses speculative page decoding");
            }
            finally { ResourceBudget.Shared.UpdatePressure(0, 100, 0); }
            display.Dispose();
            WaitUntil(() => ResourceBudget.Shared.Snapshot()["reading-pixels"] == beforePressure);
            Check(true, "The last display lease releases its global pixel reservation");
        }
        using (var cache = new ReadingPageCache(decoder))
        {
            cache.Configure(pages, 0, 0, default, 1);
            var first = cache.ReadAsync(pages[0].Location, default, default); Pump(first); first.Result.Dispose();
            held = ResourceEnter("EnterAsync"); Pump(held);
            cache.StartPrefetch(); WaitUntil(() => ResourceQueue("speculative") == 1);
            var preview = ResourceEnter("EnterAsync");
            var foreground = ResourceEnter("EnterReadingAsync");
            held.Result.Dispose(); Pump(foreground);
            Check(!preview.IsCompleted && decoder.Calls == 1, "Foreground page precedes both thumbnail work and queued prefetch");
            foreground.Result.Dispose(); Pump(preview);
            cache.Configure(pages, 1, 1, default, 1);
            var promoted = cache.ReadAsync(pages[1].Location, default, default);
            WaitUntil(() => ResourceQueue("reading") == 1);
            Check(ResourceQueue("speculative") == 0, "A prefetched page moves to the foreground queue when requested");
            preview.Result.Dispose(); Pump(promoted); promoted.Result.Dispose();
            Check(decoder.Calls == 2, "Foreground promotion reuses the pending decode without restarting it");
        }
        using (var cache = new ReadingPageCache(new ResourceDecoder()))
        using (var cancellation = new CancellationTokenSource())
        {
            held = ResourceEnter("EnterAsync"); Pump(held);
            var abandoned = cache.ReadAsync(pages[0].Location, default, cancellation.Token);
            WaitUntil(() => ResourceQueue("reading") == 1);
            cancellation.Cancel();
            WaitUntil(() => abandoned.IsCanceled && ResourceQueue("reading") == 0);
            Check(true, "Canceling the last page waiter cancels its queued decode immediately");
            held.Result.Dispose();
        }
        decoder = new ResourceDecoder();
        using (var cache = new ReadingPageCache(decoder, budget: 300))
        {
            cache.Configure(pages, 0, 0, default, 1);
            var first = cache.ReadAsync(pages[0].Location, default, default); Pump(first); first.Result.Dispose();
            cache.StartPrefetch(); Pump(Task.Delay(40));
            Check(cache.CachedBytes == 256 && decoder.Calls == 1, "Cache estimates the next raster and avoids decoding neighbors that will not fit");
        }
        decoder = new ResourceDecoder { Fail = true };
        using (var cache = new ReadingPageCache(decoder))
        {
            var documentPage = ContentLocation.Local(Path.Combine(fixture, "retry.pdf")) with { DocumentPageIndex = 1 };
            var failed = cache.ReadAsync(documentPage, default, default); Pump(failed); failed.Result.Dispose();
            decoder.Fail = false;
            var retry = cache.ReadAsync(documentPage, default, default); Pump(retry);
            using (var lease = retry.Result) Check(!FilePlaceholderPages.IsPlaceholder(lease.Bitmap) && decoder.Calls == 2,
                "Transient document-page failure is retried without changing the file timestamp");
        }
        var icons = new ResourceIcons();
        using (var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(new LocalContentSource())), icons))
        {
            var entries = Enumerable.Range(0, 1000).Select(i => new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, $"tile{i}.txt")), $"tile{i}.txt", false, null))).ToArray();
            loader.SetVisible(entries); WaitUntil(() => icons.Pending.Count == 2);
            var reads = (IDictionary)typeof(VisibleThumbnailLoader).GetField("reads", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(loader)!;
            Check(reads.Count == 2, "A thousand preview entries create only two running worker tasks");
            loader.SetVisible(entries[^2..]);
            Check(reads.Count == 2 && icons.Pending.Count == 2, "A new viewport waits for old native handlers without starting more workers");
            icons.Pending[0].SetResult(null); icons.Pending[1].SetResult(null);
            WaitUntil(() => icons.Pending.Count == 4);
            Check(true, "Obsolete queued thumbnails are discarded before source access");
            icons.Pending[2].SetResult(null); icons.Pending[3].SetResult(null);
            WaitUntil(() => !loader.HasPending);
            var pause = loader.PauseAsync(); Pump(pause); loader.Clear(); loader.Resume();
            Check(!loader.HasPending && reads.Count == 0, "Pause, clear and resume drain workers without reviving removed entries");
            foreach (var entry in entries) entry.Dispose();
        }

        CheckLargePdfResources(fixture);
    }

    private static void CheckLargePdfResources(string fixture)
    {
        var path = Path.Combine(fixture, "large-many-pages.pdf");
        const int count = 20005;
        using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            void Write(string text) => output.Write(Encoding.ASCII.GetBytes(text));
            var offsets = new List<long> { 0 };
            void Object(int number, string value) { offsets.Add(output.Position); Write($"{number} 0 obj\n{value}\nendobj\n"); }
            Write("%PDF-1.7\n");
            Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
            Object(2, $"<< /Type /Pages /Count {count} /Kids [{string.Join(' ', Enumerable.Range(4, count).Select(i => $"{i} 0 R"))}] >>");
            offsets.Add(output.Position);
            const long unused = 300L * 1024 * 1024;
            Write($"3 0 obj\n<< /Length {unused} >>\nstream\n");
            output.Seek(unused, SeekOrigin.Current); Write("\nendstream\nendobj\n");
            for (var index = 0; index < count; index++)
                Object(index + 4, index == 1 ? "(broken page dictionary)" : "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /Resources <<>> >>");
            var xref = output.Position;
            Write($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
            foreach (var offset in offsets.Skip(1)) Write($"{offset:D10} 00000 n \n");
            Write($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        }
        var allocated = GC.GetTotalAllocatedBytes(true);
        var open = OfficeDocumentPages.OpenPdfAsync(path, null, default); Pump(open, 30000);
        using (var document = open.Result)
        {
            var initialRead = document.SourceBytesRead;
            var initialAllocation = GC.GetTotalAllocatedBytes(true) - allocated;
            Console.WriteLine($"Large PDF open: file={new FileInfo(path).Length}, read={initialRead}, managed allocation={initialAllocation} bytes");
            Check(new FileInfo(path).Length > 256L * 1024 * 1024 && document.Sizes.Count == (OperatingSystem.IsMacOS() ? count - 1 : count),
                "A PDF over 300 MiB and 20000 pages opens through random access");
            Check(document.SourceBytesRead < 8L * 1024 * 1024 && GC.GetTotalAllocatedBytes(true) - allocated < 32L * 1024 * 1024,
                "Opening the large PDF does not read or allocate the entire file");
            var decoder = new OfficePageDecoder(new ResourceDecoder(), () => document);
            using var cache = new ReadingPageCache(decoder);
            var badPage = ContentLocation.Local(path) with { DocumentPageIndex = 1 };
            var bad = cache.ReadAsync(badPage, new(400, 600), default); Pump(bad);
            using (var lease = bad.Result) Check(!FilePlaceholderPages.IsPlaceholder(lease.Bitmap) && document.Sizes.Count == count - 1,
                "A missing page-tree reference is omitted while real pages remain readable");
            var lastPage = ContentLocation.Local(path) with { DocumentPageIndex = document.Sizes.Count - 1 };
            var last = cache.ReadAsync(lastPage, new(400, 600), default); Pump(last);
            using (var lease = last.Result) Check(!FilePlaceholderPages.IsPlaceholder(lease.Bitmap), "Reading can jump past a bad page to the end of a large PDF");
            Check(document.SourceBytesRead < 48L * 1024 * 1024, "Repairing the malformed page tree and rendering its end avoids reading the large unused stream");
            Console.WriteLine($"Large PDF through last page: read={document.SourceBytesRead} bytes");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-60));
            var changed = decoder.DecodeAsync(lastPage, default, new(400, 600)); Pump(changed);
            using (var image = changed.Result) Check(FilePlaceholderPages.IsPlaceholder(image), "A changed PDF yields a retryable page error instead of mixing old and new source data");
            Check(ContentDisplayIssues.Get(lastPage, ContentDisplayScope.Reading) is null,
                "A changed PDF shows its file icon without a change notification");
        }
        // Exclusive reopening proves that the native document released its file reader.
        Pump(open.Result.DisposeAsync().AsTask(), 10000);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(true, "Closing a random-access PDF releases its source handle");
    }
}
