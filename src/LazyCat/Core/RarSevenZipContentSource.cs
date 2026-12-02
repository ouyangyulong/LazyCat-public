using System.Collections.Concurrent;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace LazyCat.Core;

// Request-owned archive/indices only. Solid streams replay predecessors without retaining them or writing a cache.
public sealed class RarSevenZipContentSource : IBufferedArchiveContentSource
{
    public const long MaxReplayBytes = 1024L * 1024 * 1024;
    private sealed record Credential(long Size, DateTime Modified, string Password);
    private static readonly ConcurrentDictionary<string, Credential> passwords = new(FileOrdering.PathComparer);
    public static void ClearPasswords() => passwords.Clear();
    internal static bool HasCachedPassword(string path) => Password(path) is not null;
    private static string? Password(string path)
    {
        var file = new FileInfo(path);
        if (passwords.TryGetValue(file.FullName, out var value) && file.Length == value.Size && file.LastWriteTimeUtc == value.Modified)
            return value.Password;
        passwords.TryRemove(file.FullName, out _);
        return null;
    }

    public bool CanHandle(ContentLocation location) => !location.IsLocal && FileFormats.IsRarOrSevenZip(location.FilePath);
    public ContentLocation? GetParent(ContentLocation location) => new ZipContentSource().GetParent(location);

    // Use streams rather than filenames: a single volume never silently searches for adjacent private files.
    internal static IArchive Open(Stream file, string path, string? password)
    {
        var options = new ReaderOptions { Password = password, LeaveStreamOpen = true };
        return Path.GetExtension(path).ToLowerInvariant() is ".rar" or ".cbr"
            ? RarArchive.OpenArchive(file, options) : SevenZipArchive.OpenArchive(file, options);
    }

    internal sealed record Member(string Path, IArchiveEntry? Entry);
    internal static Dictionary<string, Member> Index(IArchive archive, CancellationToken token)
    {
        var result = new Dictionary<string, Member>(StringComparer.Ordinal);
        var count = 0;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (++count > ZipContentSource.MaxEntries) throw new NotSupportedException("压缩包条目超过 100000 项，暂无法浏览。");
            if (entry.IsSplitAfter || entry.VolumeIndexFirst != entry.VolumeIndexLast || !entry.IsComplete)
                throw new NotSupportedException("暂不支持分卷或不完整的 RAR／7z，请先使用压缩工具合并或提取。");
            var path = Normalize(entry.Key ?? "");
            if (path is null) continue;
            var parts = path.Split('/');
            for (var i = 1; i < parts.Length; i++)
            {
                var parent = string.Join('/', parts.Take(i));
                if (result.TryGetValue(parent, out var old) && old.Entry is not null)
                    throw new InvalidDataException("压缩包内存在文件与文件夹同名冲突。");
                result.TryAdd(parent, new(parent, null));
            }
            if (result.TryGetValue(path, out var existing) && (existing.Entry is not null || !entry.IsDirectory))
                throw new InvalidDataException("压缩包内存在重复名称或文件夹冲突，无法唯一定位条目。");
            result[path] = new(path, entry.IsDirectory ? null : entry);
            if (result.Count > ZipContentSource.MaxEntries) throw new NotSupportedException("压缩包文件及虚拟目录数量过多。");
        }
        return result;
    }

    internal static string? Normalize(string raw, bool includeHidden = false)
    {
        var path = raw.Replace('\\', '/').TrimEnd('/');
        var parts = path.Split('/');
        if (path.Length == 0 || path.StartsWith('/') || path.Contains('\0') || parts.Length > 128
            || (parts[0].Length > 1 && parts[0][1] == ':')
            || parts.Any(part => part.Length == 0 || part is "." or ".." || !includeHidden && (part == "__MACOSX" || part.StartsWith('.')))) return null;
        return path;
    }

    private static string Prefix(ContentLocation location, Dictionary<string, Member> index)
    {
        if (location.MemberPath == "") return "";
        if (location.MemberPath is null || !index.TryGetValue(location.MemberPath, out var item) || item.Entry is not null)
            throw new DirectoryNotFoundException("包内文件夹已不存在，请刷新或返回上一级。");
        return location.MemberPath + "/";
    }
    private static ContentItem Describe(string file, Member item, string name) =>
        new(new(file, item.Path), name, item.Entry is null, item.Entry?.Size, item.Entry?.LastModifiedTime?.ToUniversalTime());

    private static Task<T> WithArchive<T>(ContentLocation location, CancellationToken token,
        Func<IArchive, Dictionary<string, Member>, T> action) => ArchiveHealth.Observe(location, () => Task.Run(async () =>
    {
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Directory, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        try
        {
            using var file = new CheckedArchiveFile(location.FilePath, token);
            using var archive = Open(file, location.FilePath, Password(location.FilePath));
            return action(archive, Index(archive, token));
        }
        catch (SharpCompress.Common.CryptographicException ex)
        { throw Password(location.FilePath) is null ? new ArchiveEncryptedException() : new ArchiveDecryptionException(ex); }
        catch (Exception ex) when (ex is SharpCompressException or System.Security.Cryptography.CryptographicException)
        { throw new InvalidDataException("压缩包数据不完整、损坏或压缩方式暂不支持。", ex); }
    }, token));

    public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false) =>
        WithArchive<IReadOnlyList<ContentItem>>(location, token, (_, index) =>
        {
            var prefix = Prefix(location, index);
            return index.Values.Where(item => item.Path.StartsWith(prefix, StringComparison.Ordinal) && item.Path.Length > prefix.Length
                    && !item.Path[prefix.Length..].Contains('/') && (!directoriesOnly || item.Entry is null))
                .Select(item => Describe(location.FilePath, item, item.Path[prefix.Length..]))
                .OrderByDescending(item => item.IsDirectory).ThenBy(item => item.Name, Comparer<string>.Create(FileOrdering.CompareNames)).ToArray();
        });

    public Task<IReadOnlyList<ContentItem>> ReadingItemsAsync(ContentLocation location, CancellationToken token) =>
        WithArchive<IReadOnlyList<ContentItem>>(location, token, (_, index) =>
        {
            var prefix = Prefix(location, index);
            return index.Values.Where(item => item.Entry is not null && item.Path.StartsWith(prefix, StringComparison.Ordinal))
                .Select(item => Describe(location.FilePath, item, item.Path[prefix.Length..]))
                .OrderBy(item => item.Name, Comparer<string>.Create(FileOrdering.CompareNames)).ToArray();
        });

    private static Member? Cover(ContentLocation location, Dictionary<string, Member> index)
    {
        var prefix = Prefix(location, index);
        return index.Values.Where(item => item.Entry is not null && item.Path.StartsWith(prefix, StringComparison.Ordinal)
                && FileFormats.CanReadInternally(item.Path))
            .OrderBy(item => item.Path[prefix.Length..], Comparer<string>.Create(FileOrdering.CompareNames)).FirstOrDefault();
    }
    public Task<ContentItem?> FindCoverAsync(ContentLocation location, CancellationToken token) =>
        WithArchive(location, token, (_, index) => Cover(location, index) is { } item ? Describe(location.FilePath, item, item.Path) : null);
    public Task<ContentRead?> OpenCoverAsync(ContentLocation location, CancellationToken token) =>
        WithArchive(location, token, (archive, index) => Cover(location, index) is { } item
            ? new ContentRead(Describe(location.FilePath, item, item.Path), Read(archive, item.Entry!, token, Password(location.FilePath), location.FilePath)) : null);
    public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token) => WithArchive(location, token, (archive, index) =>
    {
        if (location.MemberPath is null || !index.TryGetValue(location.MemberPath, out var item) || item.Entry is null)
            throw new FileNotFoundException("包内文件已不存在，请刷新。");
        return Read(archive, item.Entry, token, Password(location.FilePath), location.FilePath);
    });

    internal sealed record ExtractionEntry(string Name, int Attributes, bool Link);
    internal static Task<ExtractionEntry[]> ExtractionEntriesAsync(ContentLocation location, CancellationToken token) =>
        WithArchive(location, token, (archive, index) =>
        {
            Prefix(location, index);
            return archive.Entries.Select(entry => new ExtractionEntry((entry.Key ?? "").TrimEnd('/', '\\') + (entry.IsDirectory ? "/" : ""),
                entry.Attrib ?? 0, entry.LinkTarget is not null || IsSpecial(entry.Attrib ?? 0))).ToArray();
        });

    internal static bool IsSpecial(int attributes)
    {
        var mode = (attributes >> 16) & 0xf000;
        var lowMode = attributes & 0xf000; // Unix RAR stores its mode in the low word.
        return mode is not (0 or 0x8000 or 0x4000) || lowMode is not (0 or 0x8000 or 0x4000)
            || (attributes & (int)FileAttributes.ReparsePoint) != 0;
    }

    private static Stream Read(IArchive archive, IArchiveEntry target, CancellationToken token, string? password, string path)
    {
        if (target.IsEncrypted && password is null) throw new ArchiveEncryptedException();
        if (target.Size < 0 || target.Size > ZipContentSource.MaxMemberBytes)
            throw new NotSupportedException("压缩包单个条目超过 128 MiB 或大小未知，无法在内存中读取。");
        if (target.LinkTarget is not null || IsSpecial(target.Attrib ?? 0)) throw new NotSupportedException("暂不读取包内链接或特殊文件。");
        if (target.IsEncrypted && archive is RarArchive { MinVersion: >= 5 })
            return UnrarReader.Read(path, target.Key ?? "", target.Size, password!, token);
        var result = new SegmentedMemoryStream();
        try
        {
            long replayed = 0;
            if (archive is SevenZipArchive)
            {
                if (archive.IsSolid)
                {
                    foreach (var entry in archive.Entries)
                    {
                        token.ThrowIfCancellationRequested();
                        if (entry.Size < 0 || entry.Size > MaxReplayBytes - replayed)
                            throw new NotSupportedException("固实压缩包本次读取需解压超过 1 GiB，请先提取后阅读。");
                        replayed += entry.Size;
                        if (ReferenceEquals(entry, target)) break;
                    }
                }
                // The extraction-to-stream API validates optional 7z CRC metadata, including a stored CRC of zero.
                // Its async skip path observes cancellation while replaying a solid block.
                using var output = new BoundedMemberOutput(result, target.Size, token);
                target.WriteToAsync(output, new ExtractionOptions { CheckCrc = true }, cancellationToken: token).AsTask().GetAwaiter().GetResult();
                if (result.Length != target.Size) throw new InvalidDataException("压缩包条目不完整。");
                result.Position = 0;
                return result;
            }
            if (archive.IsSolid)
            {
                // RAR solid members depend on earlier entries. Consume them explicitly so replay remains bounded/cancellable.
                using var reader = archive.ExtractAllEntries();
                while (reader.MoveToNextEntry())
                {
                    token.ThrowIfCancellationRequested();
                    var entry = reader.Entry;
                    if (entry.IsDirectory) continue;
                    var selected = StringComparer.Ordinal.Equals(entry.Key, target.Key);
                    var input = reader.OpenEntryStream();
                    try { CopyChecked(input, entry, selected ? result : null, ref replayed, token); }
                    catch { reader.Cancel(); throw; }
                    finally { input.Dispose(); }
                    if (selected) { result.Position = 0; return result; }
                }
                throw new InvalidDataException("固实压缩包内的目标文件无法定位。");
            }
            using (var input = target.OpenEntryStream()) CopyChecked(input, target, result, ref replayed, token);
            result.Position = 0;
            return result;
        }
        catch (Exception ex) when (target.IsEncrypted && ex is InvalidDataException or SharpCompressException or System.Security.Cryptography.CryptographicException)
        { result.Dispose(); throw new ArchiveDecryptionException(ex); }
        catch { result.Dispose(); throw; }
    }

    private static void CopyChecked(Stream input, IEntry entry, Stream? output, ref long replayed, CancellationToken token)
    {
        if (entry.Size < 0 || entry.Size > MaxReplayBytes - replayed)
            throw new NotSupportedException("固实压缩包本次读取需解压超过 1 GiB，请先提取后阅读。");
        var crc = new ICSharpCode.SharpZipLib.Checksum.Crc32();
        var buffer = new byte[81920];
        long length = 0;
        int read;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            read = input.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            length += read; replayed += read;
            if (length > entry.Size || replayed > MaxReplayBytes || output is not null && length > ZipContentSource.MaxMemberBytes)
                throw new InvalidDataException("压缩包条目实际大小与索引不符或超过读取限制。");
            crc.Update(new ArraySegment<byte>(buffer, 0, read));
            output?.Write(buffer, 0, read);
        }
        if (length != entry.Size) throw new InvalidDataException("压缩包条目不完整。");
        // Plain RAR CRC/BLAKE2 is validated by the decoder. Its encrypted RAR4 stream needs an explicit CRC check.
        if (entry.IsEncrypted && unchecked((uint)entry.Crc) != (uint)crc.Value)
            throw new InvalidDataException("压缩包条目的 CRC 校验失败。");
    }

    private sealed class BoundedMemberOutput(Stream output, long expected, CancellationToken token) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => output.Length;
        public override long Position { get => output.Position; set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            if (buffer.Length > expected - output.Length || buffer.Length > ZipContentSource.MaxMemberBytes - output.Length)
                throw new InvalidDataException("压缩包条目实际大小与索引不符或超过读取限制。");
            output.Write(buffer);
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); Write(buffer.Span); return ValueTask.CompletedTask; }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); Write(buffer, offset, count); return Task.CompletedTask; }
        public override void Flush() => output.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        // The request owns the segmented result, not this checking wrapper.
    }

    public static Task<bool> NeedsPasswordAsync(string path, CancellationToken token) => Task.Run(() =>
    {
        if (Password(path) is not null) return false;
        token.ThrowIfCancellationRequested();
        try
        {
            using var file = new CheckedArchiveFile(path, token);
            using var archive = Open(file, path, null);
            var index = Index(archive, token);
            return index.Values.Any(item => item.Entry?.IsEncrypted == true);
        }
        catch (SharpCompress.Common.CryptographicException) { return true; }
        catch (SharpCompressException ex) { throw new InvalidDataException("压缩包数据不完整、损坏或压缩方式暂不支持。", ex); }
    }, token);

    public static Task UnlockAsync(string path, string password, CancellationToken token) => Task.Run(() =>
    {
        var info = new FileInfo(path);
        var size = info.Length; var modified = info.LastWriteTimeUtc;
        using var file = new CheckedArchiveFile(path, token);
        using var archive = Open(file, path, password);
        var index = Index(archive, token);
        var entry = index.Values.Where(item => item.Entry?.IsEncrypted == true).OrderBy(item => item.Entry!.Size).FirstOrDefault();
        if (entry is not null) { using var verified = Read(archive, entry.Entry!, token, password, path); }
        token.ThrowIfCancellationRequested();
        info.Refresh();
        if (info.Length != size || info.LastWriteTimeUtc != modified) throw new IOException("压缩包已改变，请重新打开。");
        if (passwords.Count >= 100) passwords.Clear();
        passwords[info.FullName] = new(size, modified, password);
    }, token);

    // Library metadata and synchronous solid decoders also see cancellation during physical reads/seeks.
    private sealed class CheckedArchiveFile(string path, CancellationToken token) : ResidentReadStream(path)
    {
        public override int Read(byte[] buffer, int offset, int count) { token.ThrowIfCancellationRequested(); return base.Read(buffer, offset, count); }
        public override int Read(Span<byte> buffer) { token.ThrowIfCancellationRequested(); return base.Read(buffer); }
        public override int ReadByte() { token.ThrowIfCancellationRequested(); return base.ReadByte(); }
        public override long Seek(long offset, SeekOrigin origin) { token.ThrowIfCancellationRequested(); return base.Seek(offset, origin); }
    }
}
