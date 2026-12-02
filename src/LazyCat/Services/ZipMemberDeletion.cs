using System.Text;
using LazyCat.Core;
using ICSharpCode.SharpZipLib.Zip;

namespace LazyCat.Services;

internal static class ZipMemberDeletion
{
    internal static Task Rewrite(FileStream source, FileStream staged, IReadOnlyDictionary<string, bool> members,
        CancellationToken token, Action<ArchiveMemberDeletion.Progress>? report)
    {
        // Preserve the original bytes of legacy entry names. Resolve the selected
        // paths with the same decoding rules used by the browser.
        var codec = StringCodec.FromEncoding(Encoding.Latin1).WithZipArchiveCommentEncoding(Encoding.Latin1);
        var names = ZipNames.Read(source, token).Names;
        source.Position = 0;
        using var zip = new ZipFile(source, leaveOpen: true, codec);
        if (zip.IsEmbeddedArchive || zip.Cast<ZipEntry>().Any(entry => entry.IsCrypted))
            throw new NotSupportedException("当前压缩包不支持删除文件，仅支持未加密的普通 ZIP／CBZ。");

        var entries = zip.Cast<ZipEntry>().ToArray();
        var remove = new bool[entries.Length];
        var removed = ArchiveMemberDeletion.ResolveSelection(Enumerable.Range(0, entries.Length),
            i => ZipContentSource.Normalize(names[i], includeHidden: true),
            i => names[i].EndsWith('/') || names[i].EndsWith('\\'), members, token);
        var remaining = new List<(string Name, long Size, long CompressedSize, long Crc, int Attributes)>();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < entries.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[i];
            if (!unique.Add(entry.Name))
                throw new NotSupportedException("压缩包中有同名条目，无法安全删除。");
            remove[i] = removed.Contains(i);
            if (!remove[i])
                remaining.Add((names[i], entry.Size, entry.CompressedSize, entry.Crc, entry.ExternalFileAttributes));
        }

        report?.Invoke(new(ArchiveMemberDeletion.Stage.Rewriting, 0));
        var sourceLength = source.Length;
        ZipArchiveRewrite.Write(source, staged, entries, remove, token, report is null ? null
            : offset => report(new(ArchiveMemberDeletion.Stage.Rewriting, ArchiveMemberDeletion.Percent(offset, sourceLength))));
        report?.Invoke(new(ArchiveMemberDeletion.Stage.Verifying));
        staged.Position = 0;
        var updatedNames = ZipNames.Read(staged, token).Names;
        using var updatedZip = new ZipFile(staged, leaveOpen: true, codec);
        var updated = updatedZip.Cast<ZipEntry>().Select((entry, i) =>
            (updatedNames[i], entry.Size, entry.CompressedSize, entry.Crc, entry.ExternalFileAttributes));
        if (updatedNames.Length != remaining.Count || !updated.SequenceEqual(remaining) || !updatedZip.TestArchive(testData: false))
            throw new InvalidDataException("更新后的压缩包校验失败，原压缩包未替换。");
        return Task.CompletedTask;
    }
}
