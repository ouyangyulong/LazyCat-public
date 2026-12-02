using System.Formats.Tar;
using System.Text;
using LazyCat.Core;
using LazyCat.Services;
using ICSharpCode.SharpZipLib.Checksum;
using SharpCompress.Common;
using SharpCompress.Writers.SevenZip;

internal static partial class Program
{
    private static Task DeleteArchiveFixture(string path, params string[] members) =>
        ArchiveMemberDeletion.DeleteAsync(path, ArchiveMemberDeletion.Revision.Capture(path),
            members.ToDictionary(member => member.TrimEnd('/'), member => member.EndsWith('/'), StringComparer.Ordinal), default);

    private static void CheckArchiveMemberFormats(string area)
    {
        const string kept = "文件/保留.txt";
        var tar = Path.Combine(area, "pack.cbt");
        using (var output = File.Create(tar))
        using (var writer = new TarWriter(output, TarEntryFormat.Pax))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./移除.txt") { DataStream = new MemoryStream("remove"u8.ToArray()) });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, kept,
                [new("SCHILY.xattr.user.lazycat-check", "metadata")]) { DataStream = new MemoryStream("kept"u8.ToArray()) });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "link.txt") { LinkName = kept });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "./drop/"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./drop/nested/.hidden")
                { DataStream = new MemoryStream("remove"u8.ToArray()) });
        }
        var previousTar = File.ReadAllBytes(tar);
        try
        {
            Pump(DeleteArchiveFixture(tar, kept), 15000);
            throw new Exception("TAR deletion unexpectedly left a dangling hard link.");
        }
        catch (NotSupportedException)
        {
            Check(File.ReadAllBytes(tar).SequenceEqual(previousTar), "A retained TAR hard link prevents deletion of its target");
        }
        Pump(DeleteArchiveFixture(tar, "移除.txt", "drop/"), 15000);
        using (var input = File.OpenRead(tar))
        using (var reader = new TarReader(input))
        {
            var entry = reader.GetNextEntry();
            Check(entry is PaxTarEntry pax && pax.Name == kept && pax.ExtendedAttributes["SCHILY.xattr.user.lazycat-check"] == "metadata"
                && entry.DataStream?.ReadByte() == 'k' && reader.GetNextEntry()?.LinkName == kept && reader.GetNextEntry() is null,
                "TAR deletes a folder subtree while preserving retained data, PAX metadata, and hard links");
        }

        var seven = Path.Combine(area, "pack.cb7");
        var modified = new DateTime(2025, 8, 1, 12, 0, 0, DateTimeKind.Utc);
        using (var file = File.Create(seven))
        using (var writer = SevenZipWriter.OpenWriter(file, new SevenZipWriterOptions { CompressionType = CompressionType.LZMA }))
        {
            writer.Write("移除.txt", new MemoryStream("remove"u8.ToArray()), modified);
            writer.Write(kept, new MemoryStream("kept"u8.ToArray()), modified);
            writer.WriteDirectory("空目录", modified);
            writer.Write("drop/nested/remove.txt", new MemoryStream("remove"u8.ToArray()), modified);
        }
        var source = new RarSevenZipContentSource();
        Pump(DeleteArchiveFixture(seven, "移除.txt", "drop/", "空目录/"), 15000);
        var sevenItems = source.ReadingItemsAsync(ZipContentSource.Root(seven), default);
        Pump(sevenItems);
        var sevenPayload = source.OpenReadAsync(new ContentLocation(seven, kept), default);
        Pump(sevenPayload);
        using (var stream = sevenPayload.Result)
            Check(sevenItems.Result.Single().Location.MemberPath == kept && sevenItems.Result[0].ModifiedUtc == modified && stream.ReadByte() == 'k',
                "7z deletes implicit and empty folders while preserving the surviving Unicode path, time and payload");
        Pump(DeleteArchiveFixture(seven, kept), 15000);
        sevenItems = source.ReadingItemsAsync(ZipContentSource.Root(seven), default);
        Pump(sevenItems);
        Check(sevenItems.Result.Count == 0, "Deleting the last 7z file leaves the archive readable");

        var rar = Path.Combine(area, "pack.cbr");
        CreateRar5MemberFixture(rar, "drop/remove.txt");
        Pump(DeleteArchiveFixture(rar, "drop/"), 15000);
        var rarItems = source.ReadingItemsAsync(ZipContentSource.Root(rar), default);
        Pump(rarItems);
        var rarPayload = source.OpenReadAsync(new ContentLocation(rar, "keep.txt"), default);
        Pump(rarPayload);
        using (var stream = rarPayload.Result)
            Check(rarItems.Result.Single().Name == "keep.txt" && stream.ReadByte() == 'k',
                "RAR deletes an implicit folder while preserving the surviving stored record");
        Pump(DeleteArchiveFixture(rar, "keep.txt"), 15000);
        rarItems = source.ReadingItemsAsync(ZipContentSource.Root(rar), default);
        Pump(rarItems);
        Check(rarItems.Result.Count == 0, "Deleting the last RAR member leaves a readable empty archive");
    }

    private static void CreateRar5MemberFixture(string path, string removeName)
    {
        using var output = new BinaryWriter(File.Create(path));
        output.Write(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x01, 0 });
        WriteBlock([1, 0, 0]);
        WriteMember(removeName, "remove"u8.ToArray());
        WriteMember("keep.txt", "kept"u8.ToArray());
        WriteBlock([2, 0, 1, 0, 0x10, 0, 0, 3, (byte)'d', (byte)'i', (byte)'r']);
        WriteBlock([5, 0, 0]);

        void WriteMember(string name, byte[] data)
        {
            using var fields = new MemoryStream();
            using var writer = new BinaryWriter(fields);
            writer.Write(new byte[] { 2, 2, (byte)data.Length, 4, (byte)data.Length, 0x20 });
            var crc = new Crc32();
            crc.Update(data);
            writer.Write((uint)crc.Value);
            writer.Write(new byte[] { 0, 0, (byte)name.Length });
            writer.Write(Encoding.ASCII.GetBytes(name));
            WriteBlock(fields.ToArray());
            output.Write(data);
        }

        void WriteBlock(byte[] fields)
        {
            byte[] covered = [(byte)fields.Length, ..fields];
            var crc = new Crc32();
            crc.Update(covered);
            output.Write((uint)crc.Value);
            output.Write(covered);
        }
    }
}
