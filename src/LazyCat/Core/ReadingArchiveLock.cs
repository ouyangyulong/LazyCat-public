namespace LazyCat.Core;

// One metadata-only handle for the archive currently being read. Failed acquisition is deliberately silent.
public sealed class ReadingArchiveLock : IDisposable
{
    private string? attemptedPath;
    private FileStream? handle;
    private bool disposed;

    public void Set(ContentLocation? location)
    {
        if (disposed) return;
        var path = location is { IsLocal: false } && FileFormats.IsReadableArchive(location.FilePath) ? location.FilePath : null;
        if (FileOrdering.PathComparer.Equals(attemptedPath, path)) return;
        Clear();
        attemptedPath = path;
        if (path is null) return;
        try { handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
        { /* Best effort: existing writers or exclusive handles must not add a dialog or prevent reading. */ }
    }

    public void Clear()
    {
        handle?.Dispose();
        handle = null;
        attemptedPath = null;
    }

    public void Dispose() { Clear(); disposed = true; }
}
