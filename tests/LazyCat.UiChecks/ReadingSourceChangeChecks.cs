using Avalonia.Media.Imaging;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class ReplacingImageSource(string path, byte[] replacement) : IContentSource
    {
        private readonly LocalContentSource local = new();
        public bool CanHandle(ContentLocation location) => location.IsLocal;
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false)
            => local.ListAsync(location, token, directoriesOnly);
        public ContentLocation? GetParent(ContentLocation location) => local.GetParent(location);
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token)
        {
            var original = File.ReadAllBytes(path);
            File.WriteAllBytes(path, replacement);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            return Task.FromResult<Stream>(new MemoryStream(original));
        }
    }
    private static void CheckReadingSourceChanges(string fixture)
    {
        byte[] Png(int width)
        {
            using var pixels = new SkiaSharp.SKBitmap(width, 30);
            using var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }
        var path = Path.Combine(fixture, "versioned.png");
        File.WriteAllBytes(path, Png(20));
        var location = ContentLocation.Local(path);
        using (var cache = new ReadingPageCache(new ImagePageDecoder(new ContentSources(new LocalContentSource()))))
        {
            var initial = cache.ReadAsync(location, default, default); Pump(initial);
            using (var image = initial.Result) Check(!FilePlaceholderPages.IsPlaceholder(image.Bitmap), "Initial page version renders normally");
            File.WriteAllBytes(path, Png(40)); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            var changed = cache.ReadAsync(location, default, default); Pump(changed);
            using (var image = changed.Result) Check(FilePlaceholderPages.IsSourceChanged(image.Bitmap) && cache.DecodeCount == 1,
                "A changed page uses its file icon instead of a cached image or newly replaced pixels");
            cache.Clear();
            var reopened = cache.ReadAsync(location, default, default); Pump(reopened);
            using (var image = reopened.Result) Check(FilePlaceholderPages.IsSourceChanged(image.Bitmap),
                "Returning to preview and clearing bitmaps does not silently accept a changed source");
            Check(ContentDisplayIssues.Get(location, ContentDisplayScope.Reading) is null, "Changed-source icons do not add a change notification");
            cache.ResetSourceVersions();
            var refreshed = cache.ReadAsync(location, default, default); Pump(refreshed);
            using (var image = refreshed.Result) Check(!FilePlaceholderPages.IsPlaceholder(image.Bitmap) && image.Bitmap.PixelSize.Width == 40,
                "Explicit refresh accepts and renders the new page version");
        }
        File.WriteAllBytes(path, Png(20));
        using (var cache = new ReadingPageCache(new ImagePageDecoder(new ContentSources(new ReplacingImageSource(path, Png(40))))))
        {
            var racing = cache.ReadAsync(location, default, default); Pump(racing);
            using var image = racing.Result;
            Check(FilePlaceholderPages.IsSourceChanged(image.Bitmap) && cache.Count == 0,
                "Replacement during decoding cannot publish or cache the obsolete image");
        }
    }
}
