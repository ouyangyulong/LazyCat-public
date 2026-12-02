using System.Formats.Tar;
using LazyCat.Core;

namespace LazyCat.Services;

internal static class TarMemberDeletion
{
    private sealed record Record(long Offset, long Length, string Name, TarEntryType Type, string Link, long Size)
    {
        public bool IsMetadata => Type is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes
            or TarEntryType.LongPath or TarEntryType.LongLink;
    }

    internal static Task Rewrite(FileStream source, FileStream staged, IReadOnlyDictionary<string, bool> members,
        CancellationToken token, Action<ArchiveMemberDeletion.Progress>? report)
    {
        var records = Scan(source, token);
        var removed = ArchiveMemberDeletion.ResolveSelection(records.Where(record => !record.IsMetadata),
            record => TarContentSource.Normalize(record.Name, includeHidden: true),
            record => record.Type == TarEntryType.Directory, members, token);
        var remaining = records.Where(record => !removed.Contains(record)).ToArray();
        var removedPaths = removed.Select(record => TarContentSource.Normalize(record.Name, includeHidden: true))
            .ToHashSet(StringComparer.Ordinal);
        if (remaining.Any(record => record.Type == TarEntryType.HardLink
            && TarContentSource.Normalize(record.Link, includeHidden: true) is { } target && removedPaths.Contains(target)))
            throw new NotSupportedException("包内仍有硬链接引用所选文件，请一并选择这些条目。");

        // Retain original headers and any associated GNU/PAX metadata byte for byte.
        report?.Invoke(new(ArchiveMemberDeletion.Stage.Rewriting, 0));
        var sourceLength = source.Length;
        Action<long>? copiedThrough = report is null ? null
            : offset => report(new(ArchiveMemberDeletion.Stage.Rewriting, ArchiveMemberDeletion.Percent(offset, sourceLength)));
        var buffer = new byte[64 * 1024];
        foreach (var record in remaining)
            ArchiveMemberDeletion.CopyRange(source, staged, record.Offset, record.Length, buffer, token, copiedThrough);
        staged.Write(new byte[1024]);
        report?.Invoke(new(ArchiveMemberDeletion.Stage.Verifying));
        var verified = Scan(staged, token);
        if (!remaining.Select(Describe).SequenceEqual(verified.Select(Describe)))
            throw new InvalidDataException("更新后的 TAR 目录校验失败。");
        return Task.CompletedTask;
    }

    private static (long, string, TarEntryType, string, long) Describe(Record record) =>
        (record.Length, record.Name, record.Type, record.Link, record.Size);

    private static List<Record> Scan(Stream source, CancellationToken token)
    {
        source.Position = 0;
        using var reader = new TarReader(source, leaveOpen: true);
        var records = new List<Record>();
        long metadataBytes = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var start = source.Position;
            metadataBytes += TarContentSource.ValidateHeaders(source, start, token, extracting: false);
            if (metadataBytes > 32 * 1024 * 1024) throw new NotSupportedException("TAR 扩展元数据过多。");
            var entry = reader.GetNextEntry(copyData: false);
            if (entry is null)
            {
                source.Position = start;
                Span<byte> tail = stackalloc byte[512];
                while (source.Position < source.Length)
                {
                    token.ThrowIfCancellationRequested();
                    source.ReadExactly(tail);
                    if (tail.ContainsAnyExcept((byte)0))
                        throw new NotSupportedException("暂不支持更新带附加数据或拼接的 TAR。");
                }
                return records;
            }
            if (records.Count >= ZipContentSource.MaxEntries) throw new NotSupportedException("TAR 条目过多。");
            if (entry is PaxTarEntry pax && pax.ExtendedAttributes.Keys.Any(key => key.StartsWith("GNU.sparse.", StringComparison.Ordinal)))
                throw new NotSupportedException("暂不支持更新含稀疏文件的 TAR。");
            if (source.Position <= start || source.Position > source.Length || entry.Length < 0)
                throw new InvalidDataException("TAR 条目不完整。");
            records.Add(new(start, source.Position - start, entry.Name, entry.EntryType,
                entry.EntryType is TarEntryType.HardLink or TarEntryType.SymbolicLink ? entry.LinkName : "", entry.Length));
        }
    }
}
