using System.Formats.Tar;

namespace LazyCat.Core;

// Seekable, request-owned TAR data streams: index headers without copying member payloads.
public sealed class TarContentSource : IArchiveContentSource
{
    private sealed record Member(string Path, TarEntry? Entry, bool Directory);
    public sealed record ExtractionEntry(string Name, string MemberPath, bool Link);
    public bool CanHandle(ContentLocation location) => !location.IsLocal && FileFormats.IsTar(location.FilePath);
    public ContentLocation? GetParent(ContentLocation location) => new ZipContentSource().GetParent(location);

    internal static string? Normalize(string raw, bool includeHidden = false)
    {
        var path = raw.Replace('\\', '/').TrimEnd('/');
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        var parts = path.Split('/');
        if (path.Length == 0 || path == "." || path.StartsWith('/') || path.Contains('\0') || parts.Length > 128
            || (parts[0].Length > 1 && parts[0][1] == ':')
            || parts.Any(part => part.Length == 0 || part is "." or ".." || !includeHidden && (part == "__MACOSX" || part.StartsWith('.')))) return null;
        return path;
    }

    // TarReader does not enforce header checksums. Check each header (including PAX/GNU metadata)
    // before parsing, and bound extension metadata before the framework can allocate it.
    internal static long ValidateHeaders(Stream file, long offset, CancellationToken token, bool extracting)
    {
        var saved = file.Position;
        try
        {
            file.Position = offset;
            var header = new byte[512];
            long metadataBytes = 0;
            var metadataCount = 0;
            while (file.Position < file.Length)
            {
                token.ThrowIfCancellationRequested();
                file.ReadExactly(header);
                if (header.All(value => value == 0)) return metadataBytes;
                long expected = Octal(header.AsSpan(148, 8));
                long unsigned = 0, signed = 0;
                for (var i = 0; i < header.Length; i++)
                {
                    var value = i is >= 148 and < 156 ? (byte)32 : header[i];
                    unsigned += value; signed += unchecked((sbyte)value);
                }
                if (expected != unsigned && expected != signed) throw new InvalidDataException("TAR 头部校验失败。");
                // 7-Zip 24.08 interprets a nonempty old-GNU atime field as a USTAR path prefix.
                // Never pass such archives to the current native adapter with mismatched member names.
                if (extracting && header.AsSpan(257, 8).SequenceEqual("ustar  \0"u8) && header[345] != 0)
                    throw new NotSupportedException("暂不支持此格式的文件提取");
                if (header[156] == (byte)'S') throw new NotSupportedException("暂不支持 TAR 稀疏文件。");
                if (header[156] is not ((byte)'x' or (byte)'g' or (byte)'L' or (byte)'K')) return metadataBytes;
                var length = Octal(header.AsSpan(124, 12));
                metadataBytes += length;
                if (++metadataCount > 64 || metadataBytes > 4 * 1024 * 1024)
                    throw new NotSupportedException("TAR 扩展元数据过大，暂无法读取。");
                var padded = checked((length + 511) / 512 * 512);
                if (padded > file.Length - file.Position) throw new InvalidDataException("TAR 扩展头不完整。");
                file.Seek(padded, SeekOrigin.Current);
            }
            return metadataBytes;
        }
        finally { file.Position = saved; }
    }

    private static long Octal(ReadOnlySpan<byte> field)
    {
        long result = 0;
        foreach (var value in field)
        {
            if (value is 0 or 32) continue;
            if (value is < (byte)'0' or > (byte)'7') throw new InvalidDataException("TAR 头部数值无效。");
            result = checked(result * 8 + value - (byte)'0');
        }
        return result;
    }

    private static Dictionary<string, Member> Index(TarReader reader, Stream file, CancellationToken token,
        List<ExtractionEntry>? extractionEntries = null, bool allowLegacyGnuTimes = false)
    {
        var index = new Dictionary<string, Member>(StringComparer.Ordinal);
        var count = 0;
        long nextHeader = 0;
        long metadataBytes = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            metadataBytes += ValidateHeaders(file, nextHeader, token, extractionEntries is not null && !allowLegacyGnuTimes);
            if (metadataBytes > 32 * 1024 * 1024) throw new NotSupportedException("TAR 扩展元数据总量过大，暂无法读取。");
            var entry = reader.GetNextEntry(copyData: false);
            if (entry is null) break;
            // On a seekable stream TarReader leaves the source after this entry's padded data;
            // DataStream retains its own bounded view of the earlier payload.
            if (entry.Length < 0 || file.Position > file.Length)
                throw new InvalidDataException("TAR 条目不完整。");
            nextHeader = file.Position;
            if (++count > ZipContentSource.MaxEntries) throw new NotSupportedException("TAR 条目过多，暂无法浏览。");
            if (entry.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes or TarEntryType.LongPath or TarEntryType.LongLink) continue;
            if (entry is PaxTarEntry pax && pax.ExtendedAttributes.Keys.Any(key => key.StartsWith("GNU.sparse.", StringComparison.Ordinal)))
                throw new NotSupportedException("暂不支持 TAR 稀疏文件。");
            // Browsing hides dotfiles and invalid paths, but extraction must inspect every selected
            // descendant. Keep the tool's exact name separately from the visible normalized path.
            var memberPath = entry.Name.Replace('\\', '/').TrimEnd('/');
            while (memberPath.StartsWith("./", StringComparison.Ordinal)) memberPath = memberPath[2..];
            extractionEntries?.Add(new(entry.Name.TrimEnd('/', '\\') + (entry.EntryType == TarEntryType.Directory ? "/" : ""), memberPath,
                entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory)));
            var path = Normalize(entry.Name);
            if (path is null) continue;
            var parts = path.Split('/');
            for (var i = 1; i < parts.Length; i++)
            {
                var parent = string.Join('/', parts.Take(i));
                if (index.TryGetValue(parent, out var old) && !old.Directory)
                    throw new InvalidDataException("TAR 内存在文件与文件夹同名冲突。");
                index.TryAdd(parent, new(parent, null, true));
            }
            var directory = entry.EntryType == TarEntryType.Directory;
            if (index.TryGetValue(path, out var existing) && (!existing.Directory || !directory))
                throw new InvalidDataException("TAR 内存在重复名称或文件夹冲突，无法唯一定位条目。");
            index[path] = new(path, entry, directory);
            if (index.Count > ZipContentSource.MaxEntries) throw new NotSupportedException("TAR 文件及虚拟目录数量过多。");
        }
        return index;
    }

    public static Task<ExtractionEntry[]> ExtractionEntriesAsync(ContentLocation location, CancellationToken token, bool allowLegacyGnuTimes = false) =>
        ArchiveHealth.Observe(location, () => Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            using var file = new CheckedTarFile(location.FilePath, token);
            using var reader = new TarReader(file, leaveOpen: true);
            try
            {
                var entries = new List<ExtractionEntry>();
                Prefix(location, Index(reader, file, token, entries, allowLegacyGnuTimes));
                return entries.ToArray();
            }
            catch (EndOfStreamException ex) { throw new InvalidDataException("TAR 数据不完整。", ex); }
        }, token));

    private static Task<T> WithArchive<T>(ContentLocation location, CancellationToken token,
        Func<Dictionary<string, Member>, T> action) => ArchiveHealth.Observe(location, () => Task.Run(async () =>
    {
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Directory, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        using var file = new CheckedTarFile(location.FilePath, token);
        using var reader = new TarReader(file, leaveOpen: true);
        try { return action(Index(reader, file, token)); }
        catch (EndOfStreamException ex) { throw new InvalidDataException("TAR 数据不完整。", ex); }
    }, token));

    private static string Prefix(ContentLocation location, Dictionary<string, Member> index)
    {
        if (location.MemberPath == "") return "";
        if (location.MemberPath is null || !index.TryGetValue(location.MemberPath, out var member) || !member.Directory)
            throw new DirectoryNotFoundException("包内文件夹已不存在，请刷新或返回上一级。");
        return location.MemberPath + "/";
    }
    private static ContentItem Describe(string file, Member member, string name) =>
        new(new(file, member.Path), name, member.Directory, member.Directory ? null : member.Entry?.Length,
            member.Entry?.ModificationTime.UtcDateTime);

    public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false) =>
        WithArchive<IReadOnlyList<ContentItem>>(location, token, index =>
        {
            var prefix = Prefix(location, index);
            return index.Values.Where(member => member.Path.StartsWith(prefix, StringComparison.Ordinal) && member.Path.Length > prefix.Length
                    && !member.Path[prefix.Length..].Contains('/') && (!directoriesOnly || member.Directory))
                .Select(member => Describe(location.FilePath, member, member.Path[prefix.Length..]))
                .OrderByDescending(item => item.IsDirectory).ThenBy(item => item.Name, Comparer<string>.Create(FileOrdering.CompareNames)).ToArray();
        });

    public Task<IReadOnlyList<ContentItem>> ReadingItemsAsync(ContentLocation location, CancellationToken token) =>
        WithArchive<IReadOnlyList<ContentItem>>(location, token, index =>
        {
            var prefix = Prefix(location, index);
            return index.Values.Where(member => !member.Directory && member.Path.StartsWith(prefix, StringComparison.Ordinal))
                .Select(member => Describe(location.FilePath, member, member.Path[prefix.Length..]))
                .OrderBy(item => item.Name, Comparer<string>.Create(FileOrdering.CompareNames)).ToArray();
        });

    private static Member? Cover(ContentLocation location, Dictionary<string, Member> index)
    {
        var prefix = Prefix(location, index);
        return index.Values.Where(member => IsRegular(member) && member.Path.StartsWith(prefix, StringComparison.Ordinal)
                && FileFormats.CanReadInternally(member.Path))
            .OrderBy(member => member.Path[prefix.Length..], Comparer<string>.Create(FileOrdering.CompareNames)).FirstOrDefault();
    }
    private static bool IsRegular(Member member) => member.Entry?.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile;
    public Task<ContentItem?> FindCoverAsync(ContentLocation location, CancellationToken token) =>
        WithArchive(location, token, index => Cover(location, index) is { } member ? Describe(location.FilePath, member, member.Path) : null);
    public Task<ContentRead?> OpenCoverAsync(ContentLocation location, CancellationToken token) =>
        WithArchive(location, token, index => Cover(location, index) is { } member
            ? new ContentRead(Describe(location.FilePath, member, member.Path), Read(member, token)) : null);
    public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token) => WithArchive(location, token, index =>
    {
        if (location.MemberPath is null || !index.TryGetValue(location.MemberPath, out var member) || member.Directory)
            throw new FileNotFoundException("包内文件已不存在，请刷新。");
        return Read(member, token);
    });

    private static Stream Read(Member member, CancellationToken token)
    {
        if (!IsRegular(member)) throw new NotSupportedException("暂不读取包内链接或特殊文件。");
        var entry = member.Entry!;
        if (entry.Length < 0 || entry.Length > ZipContentSource.MaxMemberBytes)
            throw new NotSupportedException("TAR 单个条目超过 128 MiB，无法在内存中读取。");
        var result = new SegmentedMemoryStream();
        try
        {
            var buffer = new byte[81920];
            long remaining = entry.Length;
            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                var read = entry.DataStream?.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining)) ?? 0;
                if (read == 0) throw new InvalidDataException("TAR 条目不完整。");
                result.Write(buffer, 0, read);
                remaining -= read;
            }
            token.ThrowIfCancellationRequested();
            result.Position = 0;
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private sealed class CheckedTarFile(string path, CancellationToken token) : ResidentReadStream(path)
    {
        public override int Read(byte[] buffer, int offset, int count) { token.ThrowIfCancellationRequested(); return base.Read(buffer, offset, count); }
        public override int Read(Span<byte> buffer) { token.ThrowIfCancellationRequested(); return base.Read(buffer); }
        public override int ReadByte() { token.ThrowIfCancellationRequested(); return base.ReadByte(); }
        public override long Seek(long offset, SeekOrigin origin) { token.ThrowIfCancellationRequested(); return base.Seek(offset, origin); }
    }
}
