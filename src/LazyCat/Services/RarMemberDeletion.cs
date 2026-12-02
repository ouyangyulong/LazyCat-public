using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;
using LazyCat.Core;
using ICSharpCode.SharpZipLib.Checksum;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Readers;

namespace LazyCat.Services;

internal static class RarMemberDeletion
{
    private static ReadOnlySpan<byte> Signature => [0x52, 0x61, 0x72, 0x21, 0x1a, 0x07];
    private const int ModernHeaderLimit = 2 * 1024 * 1024;

    internal static Task Rewrite(FileStream source, FileStream staged, IReadOnlyDictionary<string, bool> members,
        CancellationToken token, Action<ArchiveMemberDeletion.Progress>? report)
    {
        using var archive = RarArchive.OpenArchive(source, new ReaderOptions { LeaveStreamOpen = true });
        if (archive.IsSolid || archive.IsEncrypted || archive.IsMultipartVolume())
            throw Unsupported();
        _ = RarSevenZipContentSource.Index(archive, token);
        var entries = archive.Entries.ToArray();
        var removed = ArchiveMemberDeletion.ResolveSelection(entries,
            entry => RarSevenZipContentSource.Normalize(entry.Key ?? "", includeHidden: true),
            entry => entry.IsDirectory, members, token);
        if (entries.Any(entry => entry.IsEncrypted)
            || entries.Any(entry => !removed.Contains(entry) && (entry.LinkTarget is not null || RarSevenZipContentSource.IsSpecial(entry.Attrib ?? 0))))
            throw Unsupported();

        report?.Invoke(new(ArchiveMemberDeletion.Stage.Rewriting, 0));
        var sourceLength = source.Length;
        Action<long>? copiedThrough = report is null ? null
            : offset => report(new(ArchiveMemberDeletion.Stage.Rewriting, ArchiveMemberDeletion.Percent(offset, sourceLength)));
        source.Position = 0;
        Span<byte> signature = stackalloc byte[8];
        source.ReadExactly(signature);
        if (!signature[..6].SequenceEqual(Signature)) throw Unsupported();
        var modern = signature[6] == 1 && signature[7] == 0;
        if (!modern && signature[6] != 0) throw Unsupported();
        var signatureLength = modern ? 8 : 7;
        staged.Write(signature[..signatureLength]);
        source.Position = signatureLength;

        var buffer = new byte[64 * 1024];
        using var reader = new BinaryReader(source, Encoding.UTF8, leaveOpen: true);
        var ordinal = 0;
        var mainSeen = false;
        var keepParent = false;
        var endSeen = false;
        while (source.Position < source.Length && !endSeen)
        {
            token.ThrowIfCancellationRequested();
            var block = modern ? ReadModern(reader) : ReadLegacy(reader);
            if (!mainSeen && block.Kind != Kind.Main || mainSeen && block.Kind == Kind.Main) throw InvalidArchive();
            var keep = true;
            switch (block.Kind)
            {
                case Kind.Main:
                    mainSeen = true;
                    break;
                case Kind.File:
                    if (ordinal >= entries.Length || block.DataLength != entries[ordinal].CompressedSize)
                        throw InvalidArchive();
                    keep = keepParent = !removed.Contains(entries[ordinal++]);
                    break;
                case Kind.Child:
                    if (ordinal == 0) throw InvalidArchive();
                    keep = keepParent;
                    break;
                case Kind.Comment:
                    if (ordinal != 0) throw Unsupported();
                    break;
                case Kind.QuickOpen:
                    keep = false;
                    break;
                case Kind.End:
                    endSeen = true;
                    break;
            }
            var start = source.Position;
            if (block.DataLength < 0 || block.DataLength > source.Length - start) throw InvalidArchive();
            if (keep)
            {
                staged.Write(block.Header);
                ArchiveMemberDeletion.CopyRange(source, staged, start, block.DataLength, buffer, token, copiedThrough);
            }
            else source.Position = start + block.DataLength;
            if (copiedThrough is not null) copiedThrough(source.Position);
        }
        if (!mainSeen || !endSeen || ordinal != entries.Length || source.Position != source.Length) throw InvalidArchive();

        report?.Invoke(new(ArchiveMemberDeletion.Stage.Verifying));
        staged.Position = 0;
        using var verified = RarArchive.OpenArchive(staged, new ReaderOptions { LeaveStreamOpen = true });
        if (!entries.Where(entry => !removed.Contains(entry)).Select(Describe).SequenceEqual(verified.Entries.Select(Describe)))
            throw InvalidArchive();
        return Task.CompletedTask;
    }

    // The original checked header and packed bytes are copied intact. Some RAR records
    // carry a BLAKE2 hash or no data checksum, so a CRC value is not always available.
    private static (string?, bool, long, long, int?, DateTime?) Describe(IArchiveEntry entry) =>
        (entry.Key, entry.IsDirectory, entry.Size, entry.CompressedSize, entry.Attrib, entry.LastModifiedTime);

    private enum Kind { Main, File, Child, Comment, QuickOpen, End }
    private sealed record Block(Kind Kind, byte[] Header, long DataLength);

    private static Block ReadLegacy(BinaryReader reader)
    {
        var source = reader.BaseStream;
        var start = source.Position;
        var crc = reader.ReadUInt16();
        var type = reader.ReadByte();
        var flags = reader.ReadUInt16();
        var length = reader.ReadUInt16();
        if (length < 7 || length > source.Length - start) throw InvalidArchive();
        source.Position = start;
        var header = ReadExactly(reader, length);
        if ((ushort)Checksum(header, 2) != crc) throw InvalidArchive();
        var data = 0L;
        if ((flags & 0x8000) != 0)
        {
            if (length < 11) throw InvalidArchive();
            data = ReadUInt32LittleEndian(header.AsSpan(7));
        }
        switch (type)
        {
            case 0x73 when (flags & ~0x0002) == 0 && data == 0:
                return new(Kind.Main, header, data);
            case 0x74 when (flags & 0x0017) == 0 && length >= 32:
                if ((flags & 0x0100) != 0)
                {
                    if (length < 40) throw InvalidArchive();
                    data |= (long)ReadUInt32LittleEndian(header.AsSpan(32)) << 32;
                }
                return new(Kind.File, header, data);
            case 0x75 when data == 0:
                return new(Kind.Comment, header, data);
            case 0x7b when (flags & ~0x4000) == 0 && data == 0:
                return new(Kind.End, header, data);
            default:
                throw Unsupported();
        }
    }

    private static Block ReadModern(BinaryReader reader)
    {
        var source = reader.BaseStream;
        var start = source.Position;
        var crc = reader.ReadUInt32();
        var bodyLength = ReadVar(reader);
        var bodyOffset = checked((int)(source.Position - start));
        if (bodyLength <= 0 || bodyLength > ModernHeaderLimit || bodyLength > source.Length - source.Position)
            throw InvalidArchive();
        source.Position = start;
        var header = ReadExactly(reader, bodyOffset + (int)bodyLength);
        if (Checksum(header, 4) != crc) throw InvalidArchive();
        var position = bodyOffset;
        var type = ReadVar(header, ref position);
        var flags = ReadVar(header, ref position);
        if ((flags & ~0x67L) != 0) throw Unsupported();
        var extraLength = (flags & 1) == 0 ? 0 : ReadVar(header, ref position);
        var dataLength = (flags & 2) == 0 ? 0 : ReadVar(header, ref position);
        if (extraLength > header.Length - position) throw InvalidArchive();
        var extraOffset = header.Length - (int)extraLength;
        var fields = header.AsSpan(0, extraOffset);

        if (type == 1)
        {
            var archiveFlags = ReadVar(fields, ref position);
            if (archiveFlags != 0 || dataLength != 0 || position != extraOffset) throw Unsupported();
            ClearQuickOpenLocator(header, extraOffset);
            return new(Kind.Main, header, 0);
        }
        if (type is 2 or 3)
        {
            var memberFlags = ReadVar(fields, ref position);
            _ = ReadVar(fields, ref position); // Unpacked size
            _ = ReadVar(fields, ref position); // Attributes
            if ((memberFlags & 2) != 0) position += 4;
            if ((memberFlags & 4) != 0) position += 4;
            var compression = ReadVar(fields, ref position);
            if ((compression & 0x40) != 0) throw Unsupported();
            if (type == 2) return new(Kind.File, header, dataLength);
            if ((flags & 0x20) != 0) return new(Kind.Child, header, dataLength);

            _ = ReadVar(fields, ref position); // Host OS
            var nameLength = ReadVar(fields, ref position);
            if (nameLength > fields.Length - position) throw InvalidArchive();
            var name = fields.Slice(position, (int)nameLength);
            if (name.SequenceEqual("QO"u8)) return new(Kind.QuickOpen, header, dataLength);
            if (name.SequenceEqual("CMT"u8)) return new(Kind.Comment, header, dataLength);
        }
        if (type == 5 && ReadVar(fields, ref position) == 0 && dataLength == 0 && extraLength == 0)
            return new(Kind.End, header, 0);
        throw Unsupported();
    }

    private static void ClearQuickOpenLocator(byte[] header, int position)
    {
        while (position < header.Length)
        {
            var size = ReadVar(header, ref position);
            if (size == 0 || size > header.Length - position) throw InvalidArchive();
            var end = position + (int)size;
            var field = header.AsSpan(0, end);
            var type = ReadVar(field, ref position);
            if (type == 1)
            {
                var flags = ReadVar(field, ref position);
                if ((flags & ~1L) != 0) throw Unsupported();
                if ((flags & 1) != 0)
                {
                    var offset = position;
                    _ = ReadVar(field, ref position);
                    // A zero offset disables the optional cache. Preserve the variable-width field length.
                    for (var i = offset; i < position; i++) header[i] &= 0x80;
                }
            }
            else if (type != 2) throw Unsupported();
            position = end;
        }
        WriteUInt32LittleEndian(header, Checksum(header, 4));
    }

    private static long ReadVar(BinaryReader reader)
    {
        long value = 0;
        for (var shift = 0; shift < 63; shift += 7)
        {
            var octet = reader.ReadByte();
            value |= (long)(octet & 0x7f) << shift;
            if ((octet & 0x80) == 0) return value;
        }
        throw InvalidArchive();
    }

    private static long ReadVar(ReadOnlySpan<byte> header, ref int position)
    {
        long value = 0;
        for (var shift = 0; shift < 63 && position < header.Length; shift += 7)
        {
            var octet = header[position++];
            value |= (long)(octet & 0x7f) << shift;
            if ((octet & 0x80) == 0) return value;
        }
        throw InvalidArchive();
    }

    private static byte[] ReadExactly(BinaryReader reader, int length)
    {
        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length) throw InvalidArchive();
        return bytes;
    }

    private static uint Checksum(byte[] data, int start)
    {
        var crc = new Crc32();
        crc.Update(new ArraySegment<byte>(data, start, data.Length - start));
        return (uint)crc.Value;
    }

    private static InvalidDataException InvalidArchive() => new("RAR 文件记录不一致，无法安全重写。");
    private static NotSupportedException Unsupported() => new("暂不支持删除此 RAR 的文件。请检查是否为固实、加密、锁定、分卷或含有恢复记录的压缩包。");
}
