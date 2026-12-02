using LazyCat.Core;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers.SevenZip;

namespace LazyCat.Services;

internal static class SevenZipMemberDeletion
{
    private sealed record Item(string Name, bool Directory, long Length, long Crc, DateTime? Modified);

    internal static async Task Rewrite(FileStream source, FileStream staged, IReadOnlyDictionary<string, bool> members,
        CancellationToken token, Action<ArchiveMemberDeletion.Progress>? report)
    {
        using var archive = SevenZipArchive.OpenArchive(source, new ReaderOptions { LeaveStreamOpen = true });
        if (archive.IsEncrypted) throw new NotSupportedException("加密的 7z 暂不支持删除文件。");
        _ = RarSevenZipContentSource.Index(archive, token);
        var entries = archive.Entries.ToArray();
        var removed = ArchiveMemberDeletion.ResolveSelection(entries,
            entry => RarSevenZipContentSource.Normalize(entry.Key ?? "", includeHidden: true),
            entry => entry.IsDirectory, members, token);
        var remaining = entries.Where(entry => !removed.Contains(entry)).ToArray();
        foreach (var entry in remaining)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.Key;
            if (string.IsNullOrEmpty(name) || name.StartsWith('/') || name.StartsWith('\\')
                || entry.LinkTarget is not null || RarSevenZipContentSource.IsSpecial(entry.Attrib ?? 0)
                || entry is SevenZipArchiveEntry { IsAnti: true } || entry.IsEncrypted || entry.Size < 0
                || entry.CreatedTime is not null || entry.LastAccessedTime is not null || !HasOrdinaryAttributes(entry))
                throw new NotSupportedException("此 7z 含有改写时无法完整保留的条目或属性。");
        }
        var expected = remaining.Select(Describe).ToDictionary(entry => entry.Name, StringComparer.Ordinal);
        var written = 0;
        report?.Invoke(new(ArchiveMemberDeletion.Stage.Rewriting, 0));
        void EntryWritten()
        {
            written++;
            report?.Invoke(new(ArchiveMemberDeletion.Stage.Rewriting, ArchiveMemberDeletion.Percent(written, remaining.Length)));
        }

        await using (var writer = await SevenZipWriter.OpenAsyncWriter(staged,
            new SevenZipWriterOptions { CompressionType = CompressionType.LZMA, LeaveStreamOpen = true }, token).ConfigureAwait(false))
        {
            foreach (var entry in remaining.Where(entry => entry.IsDirectory))
            {
                await writer.WriteDirectoryAsync(Name(entry), entry.LastModifiedTime, token).ConfigureAwait(false);
                EntryWritten();
            }

            if (archive.IsSolid)
            {
                // Read a solid block in sequence, without replaying it for every retained member.
                var pending = remaining.Where(entry => !entry.IsDirectory).ToDictionary(Name, StringComparer.Ordinal);
                using var reader = archive.ExtractAllEntries();
                try
                {
                    while (pending.Count > 0 && reader.MoveToNextEntry())
                    {
                        token.ThrowIfCancellationRequested();
                        if (reader.Entry.IsDirectory) continue;
                        using var data = reader.OpenEntryStream();
                        if (pending.Remove(Name(reader.Entry), out var entry))
                        {
                            await writer.WriteAsync(Name(entry), data, entry.LastModifiedTime, token).ConfigureAwait(false);
                            EntryWritten();
                        }
                        else await data.CopyToAsync(Stream.Null, token).ConfigureAwait(false);
                    }
                    if (pending.Count > 0) throw new InvalidDataException("固实 7z 部分条目无法定位。");
                    reader.Cancel();
                }
                catch { reader.Cancel(); throw; }
            }
            else
            {
                foreach (var entry in remaining.Where(entry => !entry.IsDirectory))
                {
                    token.ThrowIfCancellationRequested();
                    await using var data = await entry.OpenEntryStreamAsync(token).ConfigureAwait(false);
                    await writer.WriteAsync(Name(entry), data, entry.LastModifiedTime, token).ConfigureAwait(false);
                    EntryWritten();
                }
            }
        }

        report?.Invoke(new(ArchiveMemberDeletion.Stage.Verifying));
        staged.Position = 0;
        using var verification = SevenZipArchive.OpenArchive(staged, new ReaderOptions { LeaveStreamOpen = true });
        foreach (var entry in verification.Entries)
        {
            token.ThrowIfCancellationRequested();
            var actual = Describe(entry);
            if (!expected.Remove(actual.Name, out var old) || old.Directory != actual.Directory
                || old.Length != actual.Length || old.Modified != actual.Modified || old.Crc != 0 && old.Crc != actual.Crc)
                throw new InvalidDataException("更新后的 7z 目录或条目校验失败。");
            if (!entry.IsDirectory)
                await entry.WriteToAsync(Stream.Null, new ExtractionOptions { CheckCrc = true }, cancellationToken: token).ConfigureAwait(false);
        }
        if (expected.Count > 0) throw new InvalidDataException("更新后的 7z 缺少条目。");
    }

    private static string Name(IEntry entry) => (entry.Key ?? "").Replace('\\', '/').TrimEnd('/');
    private static Item Describe(IEntry entry) => new(Name(entry), entry.IsDirectory, entry.Size, entry.Crc, entry.LastModifiedTime);

    private static bool HasOrdinaryAttributes(IEntry entry)
    {
        var attributes = entry.Attrib ?? 0;
        // Accept conventional archive/directory bits and ordinary Unix modes as emitted by 7-Zip.
        var unix = (attributes >> 16) & 0xffff;
        return (attributes & 0xffff & ~(0x10 | 0x20 | 0x80 | 0x8000)) == 0
            && (unix == 0 || (unix & 0x0fff) == (entry.IsDirectory ? 0x1ed : 0x1a4));
    }
}
