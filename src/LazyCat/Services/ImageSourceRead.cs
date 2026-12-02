using LazyCat.Core;

namespace LazyCat.Services;

// Owns source preparation, pixels and stream in one ordered lifetime. Metadata reads
// use the same preparation boundary as image reads; ZIP/local remain gated before open.
internal sealed class ImageSourceRead : IDisposable
{
    private IDisposable? preparation;
    private IDisposable? pixels;
    private Stream? stream;
    public Stream Stream => stream ?? throw new ObjectDisposedException(nameof(ImageSourceRead));
    public static async Task<ImageSourceRead> OpenAsync(IContentSource source, ContentLocation location,
        CancellationToken token, bool reading)
    {
        var read = new ImageSourceRead();
        try
        {
            if (source is IBufferedArchiveContentSource)
            {
                read.preparation = await ArchiveReadGate.EnterAsync(token, reading).ConfigureAwait(false);
                read.stream = await source.OpenReadAsync(location, token).ConfigureAwait(false);
            }
            read.pixels = await (reading ? ImageReadGate.EnterReadingAsync(token) : ImageReadGate.EnterAsync(token)).ConfigureAwait(false);
            read.stream ??= await source.OpenReadAsync(location, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return read;
        }
        catch { read.Dispose(); throw; }
    }
    public void Dispose()
    {
        try { Interlocked.Exchange(ref stream, null)?.Dispose(); }
        finally
        {
            Interlocked.Exchange(ref pixels, null)?.Dispose();
            Interlocked.Exchange(ref preparation, null)?.Dispose();
        }
    }
}
