using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;
using SkiaSharp;

internal static partial class Program
{
    private static void CheckAnimationPerformance(string fixture, string sample)
    {
        byte[] FileHash() { using var file = File.OpenRead(sample); return SHA256.HashData(file); }
        var sourceHash = FileHash();
        var assembly = typeof(ImagePageDecoder).Assembly;
        object Construct(string type, params object[] args) => Activator.CreateInstance(assembly.GetType(type)!,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, args, null)!;
        using var originalStream = File.OpenRead(sample);
        using var input = (SKStream)Construct("LazyCat.Services.BoundedSkiaStream", originalStream, CancellationToken.None);
        using var originalCodec = SKCodec.Create(input);
        var frames = originalCodec.FrameInfo;
        var info = new SKImageInfo(originalCodec.Info.Width, originalCodec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var target = new PixelSize(info.Width, info.Height);
        Bitmap Original(int index)
        {
            using var decoded = new SKBitmap(info);
            var result = originalCodec.GetPixels(info, decoded.GetPixels(), decoded.RowBytes, new SKCodecOptions(index, -1));
            if (result != SKCodecResult.Success) throw new Exception(result.ToString());
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, decoded.GetPixels(), target, new Vector(96, 96), decoded.RowBytes);
        }
        var hashes = new List<byte[]>();
        var pixels = new byte[checked(info.Width * info.Height * 4)];
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        byte[] Hash(Bitmap bitmap)
        {
            bitmap.CopyPixels(new PixelRect(target), pin.AddrOfPinnedObject(), pixels.Length, info.Width * 4);
            return SHA256.HashData(pixels);
        }
        double baselineMs = 0, improvedMs = 0;
        try
        {
            using (Original(0)) { } // Warm the immutable bitmap handoff before timing.
            for (var loop = 0; loop < 2; loop++)
            for (var index = 0; index < frames.Length; index++)
            {
                var start = Stopwatch.GetTimestamp();
                using var bitmap = Original(index);
                baselineMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                hashes.Add(Hash(bitmap));
            }
            using var stream = File.OpenRead(sample);
            using var decoder = (IDisposable)Construct("LazyCat.Services.SkiaAnimationDecoder", stream, false, CancellationToken.None);
            var decode = decoder.GetType().GetMethod("DecodeFrame")!;
            for (var loop = 0; loop < 2; loop++)
            for (var index = 0; index < frames.Length; index++)
            {
                var start = Stopwatch.GetTimestamp();
                using var bitmap = (Bitmap)decode.Invoke(decoder, new object[] { index, target, CancellationToken.None })!;
                improvedMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (!Hash(bitmap).SequenceEqual(hashes[loop * frames.Length + index]))
                    throw new Exception($"Sequential composition mismatch at loop={loop}, frame={index}");
            }
        }
        finally { pin.Free(); }
        var resultInfo = new { FileBytes = new FileInfo(sample).Length, info.Width, info.Height, Frames = frames.Length,
            LoopsChecked = 2, BaselineMilliseconds = baselineMs, ImprovedMilliseconds = improvedMs,
            Speedup = baselineMs / improvedMs, CompositingCanvasBytes = pixels.Length, PixelsMatch = true };
        var json = System.Text.Json.JsonSerializer.Serialize(resultInfo, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(fixture, "result.json"), json);
        Console.WriteLine(json);
        Check(FileHash().SequenceEqual(sourceHash), "Performance sample stays byte-for-byte unchanged");
        Check(true, "Every frame and loop restart matches independent reconstruction pixel-for-pixel");
    }

    private sealed class PendingPreviewProvider : ISystemThumbnailProvider
    {
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Started { get; private set; }
        public async Task<Bitmap?> ReadAsync(ContentLocation location, int width, CancellationToken token)
        { Started = true; await Release.Task.WaitAsync(token); return null; }
    }
    private sealed class EmptyAnimationIcons : ISystemIconProvider
    {
        public Task<Bitmap?> ReadAsync(ContentItem item, CancellationToken token) => Task.FromResult<Bitmap?>(null);
    }
    private sealed class SlowPreviewCover(string archivePath, string imagePath) : IContentSource, IFolderCoverStreamSource
    {
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Started { get; private set; }
        public int Cancelled { get; private set; }
        public bool CanHandle(ContentLocation location) => location.FilePath == archivePath;
        public async Task<ContentRead?> OpenCoverAsync(ContentLocation location, CancellationToken token)
        {
            Started++;
            try { await Release.Task.WaitAsync(token); }
            catch (OperationCanceledException) { Cancelled++; throw; }
            return new(new(new ContentLocation(archivePath, "cover.png"), "cover.png", false, null), File.OpenRead(imagePath));
        }
        public Task<ContentItem?> FindCoverAsync(ContentLocation location, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token) => throw new NotSupportedException();
        public ContentLocation? GetParent(ContentLocation location) => null;
    }
    private static void CheckSlowCoverScheduling(string fixture)
    {
        foreach (var interrupt in new[] { false, true })
        {
            var path = Path.Combine(fixture, interrupt ? "interrupted-cover.7z" : "slow-cover.7z");
            File.WriteAllText(path, "controlled archive cover fixture");
            var source = new SlowPreviewCover(path, Path.Combine(fixture, "expected/partial-0.png"));
            using var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(new LocalContentSource(), source)), new EmptyAnimationIcons());
            using var cover = new FileEntry(new(ContentLocation.Local(path), "slow-cover.7z", false, null));
            using var image = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "forever.gif")), "forever.gif", false, null));
            using var still = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "expected/partial-0.png")), "still.png", false, null));
            if (interrupt)
            {
                loader.SetVisible(new[] { cover });
                WaitUntil(() => source.Started == 1);
            }
            loader.SetVisible(new[] { cover, image, still });
            WaitUntil(() => image.Thumbnail is not null && still.Thumbnail is not null && source.Started > (interrupt ? 1 : 0));
            Check(cover.Thumbnail is null && (!interrupt || source.Cancelled >= 1), interrupt
                ? "New visible images cancel and defer an in-progress slow cover without increasing decode concurrency"
                : "Image thumbnails finish before a slow archive cover, even when the cover appears first in the viewport");
            source.Release.SetResult(true);
            WaitUntil(() => cover.Thumbnail is not null && !loader.HasPending);
            Check(true, "Deferred archive cover still loads normally after visible image thumbnails");
            loader.Clear();
        }
    }
    private static void CheckAnimationScheduling(string fixture)
    {
        var gate = typeof(ImagePageDecoder).Assembly.GetType("LazyCat.Services.ImageReadGate")!;
        Task<IDisposable> Enter(string method, CancellationToken token = default) =>
            ((ValueTask<IDisposable>)gate.GetMethod(method)!.Invoke(null, new object[] { token })!).AsTask();
        var held = Enter("EnterAsync").GetAwaiter().GetResult();
        var background = Enter("EnterAnimationAsync");
        using var cancellation = new CancellationTokenSource();
        var cancelled = Enter("EnterAnimationAsync", cancellation.Token); cancellation.Cancel();
        var content = Enter("EnterAsync");
        held.Dispose();
        Pump(content);
        Check(content.IsCompletedSuccessfully && !background.IsCompleted, "Pending thumbnails take priority over earlier animation ticks");
        content.Result.Dispose();
        Pump(background); background.Result.Dispose();
        Pump(cancelled.ContinueWith(_ => { }));
        Check(cancelled.IsCanceled, "A cancelled animation waiter never takes or leaks the decode slot");
        using (Enter("EnterAsync").GetAwaiter().GetResult()) { }

        var provider = new PendingPreviewProvider();
        // Background previews skip absent/cloud-only files before asking a provider.
        File.WriteAllText(Path.Combine(fixture, "pending.psd"), "controlled preview fixture");
        using var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(new LocalContentSource()), provider), new EmptyAnimationIcons());
        using var animation = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "forever.gif")), "forever.gif", false, null));
        using var document = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "pending.psd")), "pending.psd", false, null));
        using var staticImage = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "expected/partial-0.png")), "still.png", false, null));
        loader.SetVisible(new[] { animation, document, staticImage });
        try { WaitUntil(() => provider.Started && animation.Thumbnail is not null && staticImage.Thumbnail is not null); }
        catch
        {
            Console.Error.WriteLine($"Animation scheduling: provider={provider.Started}, universal={((ISystemThumbnailProvider)provider).PreferAllFiles}, animation={animation.Thumbnail?.PixelSize}, static={staticImage.Thumbnail?.PixelSize}, pressure={ResourceBudget.Shared.UnderPressure}, pending={loader.HasPending}, animationIssue={ContentDisplayIssues.Get(animation.Location, ContentDisplayScope.Preview)}, staticIssue={ContentDisplayIssues.Get(staticImage.Location, ContentDisplayScope.Preview)}");
            throw;
        }
        var first = animation.Thumbnail;
        Pump(Task.Delay(220));
        Check(ReferenceEquals(first, animation.Thumbnail), "Preview stays on the first frame while later items load");
        provider.Release.SetResult(true);
        WaitUntil(() => !loader.HasPending);
        Pump(Task.Delay(220));
        Check(ReferenceEquals(first, animation.Thumbnail),
            "Preview remains static after all items finish loading");
        loader.Clear();
    }
}
