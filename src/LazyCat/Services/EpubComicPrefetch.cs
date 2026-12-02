using LazyCat.Core;

namespace LazyCat.Services;

// Only encoded resources are kept here. The native reader still lays out and
// decodes the visible pages using the ordinary loopback requests.
internal sealed class EpubComicPrefetch(EpubDocument book) : IDisposable
{
    private sealed class Asset(ResourceLease<byte[]> data)
    {
        public ResourceLease<byte[]> Data { get; } = data;
        public int References { get; set; } = 1;
    }
    internal sealed class BorrowedAsset(byte[] bytes, Action release) : IDisposable
    {
        public byte[] Bytes { get; } = bytes;
        private Action? releaseOnce = release;
        public void Dispose() => Interlocked.Exchange(ref releaseOnce, null)?.Invoke();
    }

    private readonly object gate = new();
    private readonly Dictionary<string, Asset> assets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> pages = new(StringComparer.Ordinal);
    private long bytes;
    private bool disposed;
    internal int Count { get { lock (gate) return pages.Count; } }

    internal BorrowedAsset? Borrow(string path)
    {
        lock (gate) if (!assets.ContainsKey(path)) return null;
        if (SourceVersion.Capture(book.Path) != new SourceVersion(true, book.SourceLength, book.SourceModifiedUtc)) return null;
        lock (gate)
        {
            if (!assets.TryGetValue(path, out var entry)) return null;
            entry.References++;
            return new(entry.Data.Value, () => { lock (gate) Release(entry); });
        }
    }

    internal async Task WarmAsync(string[] desired, CancellationToken token)
    {
        using var urgency = ContentWorkScheduler.Use(ContentWorkPriority.Prefetch);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (disposed) return;
            foreach (var old in pages.Keys.Where(path => !desired.Contains(path, StringComparer.Ordinal)).ToArray())
                pages.Remove(old);
            var retained = pages.Values.SelectMany(paths => paths).ToHashSet(StringComparer.Ordinal);
            foreach (var key in assets.Keys.Where(path => !retained.Contains(path)).ToArray()) Remove(key);
        }
        foreach (var page in desired)
        {
            token.ThrowIfCancellationRequested();
            if (ResourceBudget.Shared.UnderPressure) return;
            lock (gate) if (disposed || pages.ContainsKey(page)) continue;
            await WarmPageAsync(page, token).ConfigureAwait(false);
        }
    }

    private async Task WarmPageAsync(string page, CancellationToken token)
    {
        var acquired = new Dictionary<string, ResourceLease<byte[]>>(StringComparer.Ordinal);
        try
        {
            using var cachedPage = Borrow(page);
            if (cachedPage is null) acquired.Add(page, await book.ReadWebResourceAsync(page, token).ConfigureAwait(false));
            var markup = cachedPage?.Bytes ?? acquired[page].Value;
            var paths = new[] { page }.Concat(FindImages(page, markup)).Distinct(StringComparer.Ordinal).ToArray();
            long acquiredBytes = acquired.Values.Sum(value => (long)value.Value.Length);
            foreach (var image in paths.Skip(1))
            {
                token.ThrowIfCancellationRequested();
                lock (gate) if (assets.ContainsKey(image)) continue;
                var raw = await book.ReadWebResourceAsync(image, token).ConfigureAwait(false);
                acquired.Add(image, raw);
                acquiredBytes += raw.Value.Length;
                if (acquiredBytes > ReadingPrefetchWindow.MaximumBytes) return;
            }
            lock (gate)
            {
                if (token.IsCancellationRequested || disposed || bytes + acquiredBytes > ReadingPrefetchWindow.MaximumBytes
                    || paths.Any(path => !acquired.ContainsKey(path) && !assets.ContainsKey(path))) return;
                foreach (var (path, data) in acquired)
                {
                    assets.Add(path, new(data));
                    bytes += data.Value.Length;
                }
                pages.Add(page, paths);
                acquired.Clear();
            }
        }
        catch (ResourceLimitException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or System.Xml.XmlException or UriFormatException or NotSupportedException or TimeoutException)
        {
            System.Diagnostics.Trace.WriteLine("EPUB comic prefetch: " + error.Message);
        }
        finally { foreach (var data in acquired.Values) data.Dispose(); }
    }

    private IEnumerable<string> FindImages(string page, byte[] markup)
    {
        var type = EpubResourceServer.ResourceTypeFor(book, page);
        if (type is not ("application/xhtml+xml" or "text/html" or "image/svg+xml")) yield break;
        // A comic leaf normally has a single image. Bound work for layered
        // publications and keep source selection and CSS in the browser.
        using var parse = ResourceBudget.Shared.Reserve("epub-comic-prefetch-parse", markup.Length * 12L + 32768);
        foreach (var node in EpubDocument.ParseWebXml(markup, recoverDisplay: true).Descendants()
            .Where(node => node.Name.LocalName is "img" or "image").Take(8))
        {
            var href = node.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName ==
                (node.Name.LocalName == "img" ? "src" : "href"))?.Value;
            if (string.IsNullOrWhiteSpace(href)) continue;
            string resource;
            try { resource = book.ResolveReadingTarget(EpubDocument.Resolve(page, href)).Split('#')[0]; }
            catch (InvalidDataException) { continue; }
            if (EpubResourceServer.ResourceTypeFor(book, resource)?.StartsWith("image/", StringComparison.Ordinal) == true)
                yield return resource;
        }
    }

    private static void Release(Asset entry)
    {
        if (--entry.References == 0) entry.Data.Dispose();
    }
    private void Remove(string path)
    {
        var entry = assets[path];
        assets.Remove(path);
        bytes -= entry.Data.Value.Length;
        Release(entry);
    }
    internal void Clear()
    {
        lock (gate)
        {
            pages.Clear();
            foreach (var entry in assets.Values) Release(entry);
            assets.Clear();
            bytes = 0;
        }
    }
    public void Dispose()
    {
        lock (gate) { disposed = true; Clear(); }
    }
}
