using System.Text.RegularExpressions;
using System.Runtime.InteropServices;

namespace LazyCat.Core;

public interface IContentSource
{
    bool CanHandle(ContentLocation location);
    Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false);
    Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token);
    ContentLocation? GetParent(ContentLocation location);
}

public interface IFolderCoverSource
{
    Task<ContentItem?> FindCoverAsync(ContentLocation location, CancellationToken token);
}

public interface IArchiveContentSource : IContentSource, IFolderCoverStreamSource
{
    Task<IReadOnlyList<ContentItem>> ReadingItemsAsync(ContentLocation location, CancellationToken token);
}

// These sources finish bounded extraction and integrity checking before returning
// an owned in-memory member stream. Archive preparation may run without a pixel slot.
public interface IBufferedArchiveContentSource : IArchiveContentSource { }

// Request-scoped discovery/read. Disposing the result releases its stream; no index survives the request.
public sealed record ContentRead(ContentItem Item, Stream Stream) : IDisposable
{
    public void Dispose() => Stream.Dispose();
}

public interface IFolderCoverStreamSource : IFolderCoverSource
{
    Task<ContentRead?> OpenCoverAsync(ContentLocation location, CancellationToken token);
}

public sealed class ContentSources(params IContentSource[] sources)
{
    public IContentSource Resolve(ContentLocation location) =>
        sources.FirstOrDefault(source => source.CanHandle(location))
        ?? throw new NotSupportedException($"尚未支持此内容来源：{location.DisplayPath}");
}

public static class FileOrdering
{
    public static bool IsVisible(FileSystemInfo info) =>
        (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !info.Name.StartsWith('.');
    public static string SortKey(string name) => Regex.Replace(name, @"\d+", match => match.Value.PadLeft(20, '0'));
    public static int CompareNames(string left, string right)
    {
        if (OperatingSystem.IsWindows()) return StrCmpLogicalW(left, right);
        if (OperatingSystem.IsMacOS()) return MacFileNameComparer.Compare(left, right);
        return StringComparer.OrdinalIgnoreCase.Compare(SortKey(left), SortKey(right));
    }
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string left, string right);
    public static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}

public sealed class LocalContentSource : IContentSource, IFolderCoverSource
{
    public bool CanHandle(ContentLocation location) => location.IsLocal;

    public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false) =>
        Task.Run<IReadOnlyList<ContentItem>>(async () =>
        {
            using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Directory, token).ConfigureAwait(false);
            MacFileSystem.RequireBrowsableDirectory(location.FilePath);
            var entries = new List<ContentItem>();
            long metadataBytes = 0;
            void Add(ContentItem item)
            {
                var estimate = 512L + (item.Name.Length + (item.FolderDisplayName?.Length ?? 0)) * 2L + item.Location.FilePath.Length * 2L;
                metadataBytes = checked(metadataBytes + estimate);
                if (metadataBytes > Math.Min(ResourceBudget.Shared.Limit / 4, 128L << 20))
                    throw new ResourceLimitException("目录条目超出当前内存预算，未显示不完整列表。请打开更小的子目录。");
                ResourceBudget.Shared.Track(item, "directory-index", estimate);
                entries.Add(item);
            }
            var directory = new DirectoryInfo(location.FilePath);
            IEnumerable<FileSystemInfo> infos = directory.EnumerateFileSystemInfos();
            foreach (var info in infos)
            {
                token.ThrowIfCancellationRequested();
                if (!FileOrdering.IsVisible(info)) continue;
                if (directoriesOnly && info is FileInfo)
                {
                    // The tree needs directory/archive names, not every file's length.
                    if (FileFormats.IsReadableArchive(info.Name))
                        Add(new(ZipContentSource.Root(info.FullName), info.Name, true, null, info.LastWriteTimeUtc));
                    continue;
                }
                var item = Describe(info);
                if (!directoriesOnly || item.IsDirectory) Add(item);
            }
            CancellableStableSort.Sort(entries, (left, right) => left.IsDirectory == right.IsDirectory
                ? FileOrdering.CompareNames(left.DisplayName, right.DisplayName) : left.IsDirectory ? -1 : 1, token);
            return entries;
        }, token);

    public Task<ContentItem?> FindCoverAsync(ContentLocation location, CancellationToken token) => Task.Run(() =>
    {
        MacFileSystem.RequireBrowsableDirectory(location.FilePath);
        FileInfo? first = null;
        foreach (var file in new DirectoryInfo(location.FilePath).EnumerateFiles())
        {
            token.ThrowIfCancellationRequested();
            if (!FileFormats.CanReadInternally(file.Name) || !FileOrdering.IsVisible(file)) continue;
            if ((first is null || FileOrdering.CompareNames(file.Name, first.Name) < 0)
                && FileAvailability.CanPreviewPath(file.FullName)) first = file;
        }
        return first is null ? null : new ContentItem(ContentLocation.Local(first.FullName), first.Name, false, null);
    }, token);

    internal static ContentItem Describe(FileSystemInfo info, string? folderDisplayName = null)
    {
        var package = info is DirectoryInfo && MacFileSystem.IsPackage(info.FullName);
        return new(ContentLocation.Local(info.FullName), info.Name, info is DirectoryInfo && !package,
            info is FileInfo file ? file.Length : null, info.LastWriteTimeUtc, package)
        {
            FolderDisplayName = folderDisplayName ?? (info is DirectoryInfo directory ? WindowsShellFileInfo.ReadFolderDisplayName(directory) : null)
        };
    }

    public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<Stream>(BackgroundFileRead.Open(location.FilePath, FileShare.Read));
    }

    public ContentLocation? GetParent(ContentLocation location)
    {
        var parent = Directory.GetParent(location.FilePath);
        return parent is null ? null : ContentLocation.Local(parent.FullName);
    }
}
