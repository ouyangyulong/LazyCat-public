using System.IO.Compression;

namespace LazyCat.Core;

// Read-only virtual directories. No member path is ever extracted to the filesystem.
public sealed class ZipContentSource : IArchiveContentSource
{
    public const long MaxMemberBytes = 128L * 1024 * 1024;
    public const int MaxEntries = 100000;
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(value =>
    {
        var crc = (uint)value;
        for (var bit = 0; bit < 8; bit++) crc = (crc & 1) == 0 ? crc >> 1 : 0xedb88320u ^ (crc >> 1);
        return crc;
    }).ToArray();
    public bool CanHandle(ContentLocation location) => !location.IsLocal && FileFormats.IsZip(location.FilePath);
    public static ContentLocation Root(string path) => new(Path.GetFullPath(path), "");
    public static string Name(ContentLocation location) => location.MemberPath is { Length: > 0 } member
        ? member.Split('/').Last() : Path.GetFileName(location.FilePath);

    public ContentLocation? GetParent(ContentLocation location)
    {
        if (location.MemberPath is not { Length: > 0 } member)
            return Directory.GetParent(location.FilePath) is { } parent ? ContentLocation.Local(parent.FullName) : null;
        var separator = member.LastIndexOf('/');
        return new(location.FilePath, separator < 0 ? "" : member[..separator]);
    }

    private sealed record Member(string Path, int? EntryIndex, long? Size, DateTime? ModifiedUtc);
    private static Dictionary<string, Member> Index(ZipArchive archive, Stream file, string archivePath, CancellationToken token)
    {
        if (archive.Entries.Count > MaxEntries) throw new NotSupportedException($"ZIP 条目超过 {MaxEntries} 项，暂无法浏览。");
        var result = new Dictionary<string, Member>(StringComparer.Ordinal);
        var names = ZipNames.Read(file, token).Names;
        if (names.Length != archive.Entries.Count) throw new InvalidDataException("ZIP 目录索引不一致。");
        for (var ordinal = 0; ordinal < names.Length; ordinal++)
        {
            var entry = archive.Entries[ordinal];
            var name = names[ordinal];
            token.ThrowIfCancellationRequested();
            var path = Normalize(name);
            if (path is null) continue;
            var directory = name.EndsWith('/') || name.EndsWith('\\');
            var parts = path.Split('/');
            for (var i = 1; i < parts.Length; i++)
            {
                var parent = string.Join('/', parts.Take(i));
                if (result.TryGetValue(parent, out var old) && old.EntryIndex is not null)
                    throw new InvalidDataException("ZIP 内存在文件与文件夹同名冲突。");
                result.TryAdd(parent, new(parent, null, null, null));
            }
            var item = new Member(path, directory ? null : ordinal,
                directory ? null : entry.Length, entry.LastWriteTime.UtcDateTime);
            if (result.TryGetValue(path, out var existing))
            {
                if (existing.EntryIndex is not null || !directory)
                    throw new InvalidDataException("ZIP 内存在重复名称或文件夹冲突，无法唯一定位条目。");
                result[path] = item;
            }
            else result.Add(path, item);
            if (result.Count > MaxEntries) throw new NotSupportedException("ZIP 的文件及虚拟目录数量过多。");
        }
        return result;
    }

    internal static string? Normalize(string raw, bool includeHidden = false)
    {
        var path = raw.Replace('\\', '/').TrimEnd('/');
        if (path.Length == 0 || path.StartsWith('/') || path.Contains('\0')) return null;
        var parts = path.Split('/');
        if (parts.Length > 128) return null;
        if (parts[0].Length > 1 && parts[0][1] == ':') return null;
        if (parts.Any(part => part.Length == 0 || part is "." or ".." || !includeHidden && (part == "__MACOSX" || part.StartsWith('.')))) return null;
        return path;
    }

    private static Stream OpenFile(string path) => BackgroundFileRead.Open(path);

    private static void RequireDirectory(ContentLocation location, Dictionary<string, Member> index)
    {
        if (location.MemberPath == "") return;
        if (location.MemberPath is null || Normalize(location.MemberPath) != location.MemberPath
            || !index.TryGetValue(location.MemberPath, out var item) || item.EntryIndex is not null)
            throw new DirectoryNotFoundException("ZIP 内文件夹已不存在，请刷新或返回上一级。");
    }

    public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false) =>
        ArchiveHealth.Observe(location, () => Task.Run<IReadOnlyList<ContentItem>>(async () =>
        {
            using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Directory, token).ConfigureAwait(false);
            using var file = OpenFile(location.FilePath);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            var index = Index(archive, file, location.FilePath, token);
            RequireDirectory(location, index);
            var prefix = location.MemberPath!.Length == 0 ? "" : location.MemberPath + "/";
            return index.Values.Where(item => item.Path.StartsWith(prefix, StringComparison.Ordinal))
                .Where(item => item.Path.Length > prefix.Length && !item.Path[prefix.Length..].Contains('/'))
                .Where(item => !directoriesOnly || item.EntryIndex is null)
                .Select(item => Describe(location.FilePath, item, item.Path[prefix.Length..]))
                .OrderByDescending(item => item.IsDirectory)
                .ThenBy(item => item.Name, Comparer<string>.Create(FileOrdering.CompareNames)).ToArray();
        }, token));

    public Task<IReadOnlyList<ContentItem>> ReadingItemsAsync(ContentLocation location, CancellationToken token) =>
        ArchiveHealth.Observe(location, () => Task.Run<IReadOnlyList<ContentItem>>(async () =>
        {
            using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Directory, token).ConfigureAwait(false);
            using var file = OpenFile(location.FilePath);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            var index = Index(archive, file, location.FilePath, token);
            RequireDirectory(location, index);
            var prefix = location.MemberPath!.Length == 0 ? "" : location.MemberPath + "/";
            return index.Values.Where(item => item.EntryIndex is not null && item.Path.StartsWith(prefix, StringComparison.Ordinal))
                .Select(item => Describe(location.FilePath, item, item.Path[prefix.Length..]))
                .OrderBy(item => item.Name, Comparer<string>.Create(FileOrdering.CompareNames)).ToArray();
        }, token));

    private static ContentItem Describe(string file, Member item, string name) =>
        new(new(file, item.Path), name, item.EntryIndex is null, item.Size, item.ModifiedUtc);

    public Task<ContentItem?> FindCoverAsync(ContentLocation location, CancellationToken token) =>
        ArchiveHealth.Observe(location, () => Task.Run(() =>
        {
            using var file = OpenFile(location.FilePath);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            var index = Index(archive, file, location.FilePath, token);
            return FindCover(location, index, token);
        }, token));

    private static ContentItem? FindCover(ContentLocation location, Dictionary<string, Member> index, CancellationToken token)
    {
        RequireDirectory(location, index);
        var prefix = location.MemberPath!.Length == 0 ? "" : location.MemberPath + "/";
        Member? first = null;
        foreach (var item in index.Values)
        {
            token.ThrowIfCancellationRequested();
            if (item.EntryIndex is null || !item.Path.StartsWith(prefix, StringComparison.Ordinal)
                || !FileFormats.CanReadInternally(item.Path)) continue;
            if (first is null || FileOrdering.CompareNames(item.Path[prefix.Length..], first.Path[prefix.Length..]) < 0)
                first = item;
        }
        return first is null ? null : Describe(location.FilePath, first, first.Path[prefix.Length..]);
    }

    public Task<ContentRead?> OpenCoverAsync(ContentLocation location, CancellationToken token) => Task.Run(async () =>
    {
        var observed = location;
        try
        {
            token.ThrowIfCancellationRequested();
            using var file = OpenFile(location.FilePath);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            var index = Index(archive, file, location.FilePath, token);
            var cover = FindCover(location, index, token);
            if (cover is null) return null;
            observed = cover.Location;
            var entry = archive.Entries[index[cover.Location.MemberPath!].EntryIndex!.Value];
            var stream = await ReadMemberAsync(entry, token, location.FilePath, archive.Entries.IndexOf(entry));
            return new ContentRead(cover, stream);
        }
        catch (InvalidDataException) { ArchiveHealth.Mark(observed); throw; }
    }, token);

    public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token) => ArchiveHealth.Observe(location, () => Task.Run<Stream>(async () =>
    {
        token.ThrowIfCancellationRequested();
        using var file = OpenFile(location.FilePath);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        var index = Index(archive, file, location.FilePath, token);
        if (location.MemberPath is null || !index.TryGetValue(location.MemberPath, out var item) || item.EntryIndex is null)
            throw new FileNotFoundException("ZIP 内图片已不存在，请刷新。");
        var entry = archive.Entries[item.EntryIndex.Value];
        return await ReadMemberAsync(entry, token, location.FilePath, archive.Entries.IndexOf(entry));
    }, token));

    private static async Task<Stream> ReadMemberAsync(ZipArchiveEntry entry, CancellationToken token, string path, int index)
    {
        token.ThrowIfCancellationRequested();
        if (entry.IsEncrypted)
        {
            var password = ZipPasswords.Get(path) ?? throw new ArchiveEncryptedException();
            try { return await ZipPasswords.ReadAsync(path, index, password, token); }
            catch (ICSharpCode.SharpZipLib.Zip.ZipException ex)
            { throw new ArchiveDecryptionException(ex); }
        }
        if (entry.Length > MaxMemberBytes) throw new NotSupportedException("ZIP 单个条目超过 128 MiB，无法在内存中读取。");
        var result = new SegmentedMemoryStream();
        try
        {
            Stream input;
            try { input = entry.Open(); }
            catch (InvalidDataException ex) when (ex.Message.Contains("compression method", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("压缩方法", StringComparison.Ordinal) || ex.Message.Contains("压缩方式", StringComparison.Ordinal))
            { throw new NotSupportedException("ZIP 条目的压缩方式暂不支持。", ex); }
            using var memberStream = input;
            var buffer = new byte[81920];
            var crc = uint.MaxValue;
            int read;
            while ((read = await input.ReadAsync(buffer, token)) > 0)
            {
                if (result.Length + read > MaxMemberBytes || result.Length + read > entry.Length)
                    throw new InvalidDataException("ZIP 条目实际大小与索引不符或超过读取限制。");
                for (var i = 0; i < read; i++) crc = CrcTable[(crc ^ buffer[i]) & 255] ^ (crc >> 8);
                await result.WriteAsync(buffer.AsMemory(0, read), token);
            }
            if (result.Length != entry.Length) throw new InvalidDataException("ZIP 条目不完整。");
            if ((crc ^ uint.MaxValue) != entry.Crc32) throw new InvalidDataException("ZIP 条目的 CRC 校验失败。");
            result.Position = 0;
            return result;
        }
        catch (InvalidDataException ex)
        {
            result.Dispose();
            throw new InvalidDataException($"ZIP 条目数据损坏：{ex.Message}", ex);
        }
        catch { result.Dispose(); throw; }
    }
}
