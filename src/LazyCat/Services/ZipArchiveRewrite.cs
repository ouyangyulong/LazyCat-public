using static System.Buffers.Binary.BinaryPrimitives;
using ICSharpCode.SharpZipLib.Zip;

namespace LazyCat.Services;

// Copy the original compressed records and change only central directory offsets.
internal static class ZipArchiveRewrite
{
    private const int Zip64EndSize = 56;
    private readonly record struct Directory(long Offset, long Length, bool Zip64, byte[] Comment);

    public static void Write(Stream source, Stream output, ZipEntry[] entries, bool[] remove, CancellationToken token,
        Action<long>? copiedThrough)
    {
        var directory = ReadDirectory(source, entries.Length);
        var order = Enumerable.Range(0, entries.Length).OrderBy(i => entries[i].Offset).ToArray();
        var offsets = new long[entries.Length];
        var buffer = new byte[64 * 1024];
        for (var position = 0; position < order.Length; position++)
        {
            token.ThrowIfCancellationRequested();
            var index = order[position];
            var entry = entries[index];
            var limit = position + 1 < order.Length ? entries[order[position + 1]].Offset : directory.Offset;
            if (entry.Offset < 0 || limit <= entry.Offset || limit > directory.Offset)
                throw InvalidZip();
            if (remove[index])
            {
                copiedThrough?.Invoke(limit);
                continue;
            }
            offsets[index] = output.Position;
            CopyEntry(source, output, entry, limit, buffer, token, copiedThrough);
        }

        var outputDirectory = output.Position;
        source.Position = directory.Offset;
        Span<byte> header = stackalloc byte[ZipConstants.CentralHeaderBaseSize];
        var count = 0;
        for (var i = 0; i < entries.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            source.ReadExactly(header);
            if (ReadUInt32LittleEndian(header) != ZipConstants.CentralHeaderSignature) throw InvalidZip();
            if (ReadUInt16LittleEndian(header[34..]) is not (0 or ushort.MaxValue)) throw InvalidZip();
            var nameLength = ReadUInt16LittleEndian(header[28..]);
            var extraLength = ReadUInt16LittleEndian(header[30..]);
            var commentLength = ReadUInt16LittleEndian(header[32..]);
            var length = nameLength + extraLength + commentLength;
            if (source.Position > directory.Offset + directory.Length - length) throw InvalidZip();
            if (remove[i])
            {
                source.Position += length;
                copiedThrough?.Invoke(source.Position);
                continue;
            }

            if (buffer.Length < length) buffer = new byte[length];
            var fields = buffer.AsSpan(0, length);
            source.ReadExactly(fields);
            RewriteOffset(header, fields.Slice(nameLength, extraLength), entries[i].Offset, offsets[i]);
            output.Write(header);
            output.Write(fields);
            copiedThrough?.Invoke(source.Position);
            count++;
        }
        if (source.Position != directory.Offset + directory.Length) throw InvalidZip();
        WriteDirectoryEnd(output, count, outputDirectory, output.Position - outputDirectory, directory);
    }

    private static void CopyEntry(Stream source, Stream output, ZipEntry entry, long limit, byte[] buffer, CancellationToken token,
        Action<long>? copiedThrough)
    {
        source.Position = entry.Offset;
        Span<byte> header = stackalloc byte[ZipConstants.LocalHeaderBaseSize];
        if (limit - entry.Offset < header.Length) throw InvalidZip();
        source.ReadExactly(header);
        if (ReadUInt32LittleEndian(header) != ZipConstants.LocalHeaderSignature) throw InvalidZip();
        var flags = ReadUInt16LittleEndian(header[6..]);
        var nameLength = ReadUInt16LittleEndian(header[26..]);
        var extraLength = ReadUInt16LittleEndian(header[28..]);
        var length = (long)header.Length + nameLength + extraLength;
        if (length > limit - entry.Offset || entry.CompressedSize < 0 || entry.CompressedSize > limit - entry.Offset - length)
            throw InvalidZip();
        length += entry.CompressedSize;
        if ((flags & (int)GeneralBitFlags.Descriptor) != 0)
        {
            var zip64 = ReadUInt32LittleEndian(header[18..]) == uint.MaxValue
                || ReadUInt32LittleEndian(header[22..]) == uint.MaxValue
                || entry.CompressedSize >= uint.MaxValue || entry.Size >= uint.MaxValue;
            if (!zip64 && extraLength >= 4)
            {
                source.Position = entry.Offset + header.Length + nameLength;
                var extra = buffer.AsSpan(0, extraLength);
                source.ReadExactly(extra);
                zip64 = Zip64Extra(extra).Length >= 16;
            }
            source.Position = entry.Offset + length;
            length += ReadDescriptorLength(source, entry, limit, zip64);
        }

        ArchiveMemberDeletion.CopyRange(source, output, entry.Offset, length, buffer, token, copiedThrough);
    }

    private static int ReadDescriptorLength(Stream source, ZipEntry entry, long limit, bool zip64)
    {
        Span<byte> descriptor = stackalloc byte[ZipConstants.Zip64DataDescriptorSize];
        descriptor = descriptor[..(int)Math.Min(limit - source.Position, descriptor.Length)];
        source.ReadExactly(descriptor);
        var length = zip64 ? 20 : 12;
        if (descriptor.Length >= length + 4 && ReadUInt32LittleEndian(descriptor) == ZipConstants.DataDescriptorSignature
            && DescriptorMatches(descriptor[4..], entry, zip64)) return length + 4;
        if (descriptor.Length >= length && DescriptorMatches(descriptor, entry, zip64)) return length;
        throw InvalidZip();
    }

    private static bool DescriptorMatches(ReadOnlySpan<byte> descriptor, ZipEntry entry, bool zip64) =>
        ReadUInt32LittleEndian(descriptor) == entry.Crc && (zip64
            ? ReadInt64LittleEndian(descriptor[4..]) == entry.CompressedSize && ReadInt64LittleEndian(descriptor[12..]) == entry.Size
            : ReadUInt32LittleEndian(descriptor[4..]) == entry.CompressedSize && ReadUInt32LittleEndian(descriptor[8..]) == entry.Size);

    private static void RewriteOffset(Span<byte> header, Span<byte> extra, long oldOffset, long newOffset)
    {
        var field = header[42..];
        var stored = ReadUInt32LittleEndian(field);
        var diskOverflow = ReadUInt16LittleEndian(header[34..]) == ushort.MaxValue;
        if (stored != uint.MaxValue)
        {
            if (stored != oldOffset || newOffset >= uint.MaxValue) throw InvalidZip();
            WriteUInt32LittleEndian(field, (uint)newOffset);
            if (!diskOverflow) return;
        }

        // The preceding ZIP64 size fields exist only when their 32-bit slots are saturated.
        var zip64 = Zip64Extra(extra);
        var offset = (ReadUInt32LittleEndian(header[24..]) == uint.MaxValue ? 8 : 0)
            + (ReadUInt32LittleEndian(header[20..]) == uint.MaxValue ? 8 : 0);
        if (stored == uint.MaxValue)
        {
            if (offset + 8 > zip64.Length || ReadInt64LittleEndian(zip64[offset..]) != oldOffset) throw InvalidZip();
            WriteInt64LittleEndian(zip64[offset..], newOffset);
            offset += 8;
        }
        if (diskOverflow && (offset + 4 > zip64.Length || ReadUInt32LittleEndian(zip64[offset..]) != 0)) throw InvalidZip();
    }

    private static Span<byte> Zip64Extra(Span<byte> extra)
    {
        while (extra.Length >= 4)
        {
            var size = ReadUInt16LittleEndian(extra[2..]);
            if (size > extra.Length - 4) break;
            if (ReadUInt16LittleEndian(extra) == 1) return extra.Slice(4, size);
            extra = extra[(4 + size)..];
        }
        return [];
    }

    private static Directory ReadDirectory(Stream source, int count)
    {
        var minimum = ZipConstants.EndOfCentralRecordBaseSize;
        var tail = new byte[(int)Math.Min(source.Length, minimum + ushort.MaxValue)];
        source.Position = source.Length - tail.Length;
        source.ReadExactly(tail);
        Span<byte> locator = stackalloc byte[ZipConstants.Zip64EndOfCentralDirectoryLocatorSize];
        Span<byte> zip64End = stackalloc byte[Zip64EndSize];
        for (var i = tail.Length - minimum; i >= 0; i--)
        {
            var end = tail.AsSpan(i);
            if (ReadUInt32LittleEndian(end) != ZipConstants.EndOfCentralDirectorySignature
                || ReadUInt16LittleEndian(end[20..]) != end.Length - minimum) continue;
            var endOffset = source.Length - end.Length;
            var offset = (long)ReadUInt32LittleEndian(end[16..]);
            var length = (long)ReadUInt32LittleEndian(end[12..]);
            var actualCount = (long)ReadUInt16LittleEndian(end[10..]);
            var comment = end[minimum..].ToArray();
            var disk = ReadUInt16LittleEndian(end[4..]);
            var directoryDisk = ReadUInt16LittleEndian(end[6..]);
            if (disk is not (0 or ushort.MaxValue) || directoryDisk is not (0 or ushort.MaxValue)
                || ReadUInt16LittleEndian(end[8..]) != actualCount) throw InvalidZip();

            if (endOffset >= locator.Length)
            {
                source.Position = endOffset - locator.Length;
                source.ReadExactly(locator);
                if (ReadUInt32LittleEndian(locator) == ZipConstants.Zip64CentralDirLocatorSignature)
                {
                    var zip64Offset = ReadInt64LittleEndian(locator[8..]);
                    if (ReadUInt32LittleEndian(locator[4..]) != 0 || ReadUInt32LittleEndian(locator[16..]) != 1
                        || zip64Offset < 0 || zip64Offset > endOffset - locator.Length - Zip64EndSize)
                        throw InvalidZip();
                    source.Position = zip64Offset;
                    source.ReadExactly(zip64End);
                    if (ReadUInt32LittleEndian(zip64End) != ZipConstants.Zip64CentralFileHeaderSignature
                        || ReadInt64LittleEndian(zip64End[4..]) != Zip64EndSize - 12
                        || source.Position != endOffset - locator.Length
                        || ReadUInt32LittleEndian(zip64End[16..]) != 0 || ReadUInt32LittleEndian(zip64End[20..]) != 0
                        || ReadInt64LittleEndian(zip64End[24..]) != count || ReadInt64LittleEndian(zip64End[32..]) != count)
                        throw InvalidZip();
                    length = ReadInt64LittleEndian(zip64End[40..]);
                    offset = ReadInt64LittleEndian(zip64End[48..]);
                    if (length < 0 || offset < 0 || offset != zip64Offset - length) throw InvalidZip();
                    return new(offset, length, true, comment);
                }
            }

            if (disk != 0 || directoryDisk != 0 || actualCount != count || offset != endOffset - length) throw InvalidZip();
            return new(offset, length, false, comment);
        }
        throw InvalidZip();
    }

    private static void WriteDirectoryEnd(Stream output, int count, long offset, long length, Directory directory)
    {
        using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
        if (directory.Zip64 || count >= ushort.MaxValue || length >= uint.MaxValue || offset >= uint.MaxValue)
        {
            var endOffset = output.Position;
            writer.Write(ZipConstants.Zip64CentralFileHeaderSignature);
            writer.Write((long)Zip64EndSize - 12);
            writer.Write((ushort)45);
            writer.Write((ushort)45);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write((long)count);
            writer.Write((long)count);
            writer.Write(length);
            writer.Write(offset);
            writer.Write(ZipConstants.Zip64CentralDirLocatorSignature);
            writer.Write(0u);
            writer.Write(endOffset);
            writer.Write(1u);
        }
        writer.Write(ZipConstants.EndOfCentralDirectorySignature);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)Math.Min(count, ushort.MaxValue));
        writer.Write((ushort)Math.Min(count, ushort.MaxValue));
        writer.Write((uint)Math.Min(length, uint.MaxValue));
        writer.Write((uint)Math.Min(offset, uint.MaxValue));
        writer.Write((ushort)directory.Comment.Length);
        writer.Write(directory.Comment);
    }

    private static InvalidDataException InvalidZip() => new("ZIP 目录或文件记录无法安全重写。");
}
