using System.Buffers.Binary;

namespace MiniSoftware;

// Discover installed font names without reading every font's glyph programs into memory.
internal static class SystemFontNameTables
{
    public static IReadOnlyList<string> InstalledFiles()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = OperatingSystem.IsWindows()
            ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts") }
            : OperatingSystem.IsMacOS()
                ? new[] { "/System/Library/Fonts", "/Library/Fonts", Path.Combine(home, "Library", "Fonts") }
                : new[] { "/usr/share/fonts", "/usr/local/share/fonts", Path.Combine(home, ".local", "share", "fonts"), Path.Combine(home, ".fonts") };
        var result = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var root in roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var file in Directory.EnumerateFiles(root, "*", new EnumerationOptions
                { RecurseSubdirectories = !OperatingSystem.IsWindows(), IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                    if (Path.GetExtension(file).ToLowerInvariant() is ".ttf" or ".otf" or ".ttc") result.Add(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return result.ToArray();
    }
    public static IReadOnlyList<byte[]> Read(string path) => ReadFaces(path).Select(face => face.Names).ToArray();
    public static IReadOnlyList<(long Offset, byte[] Names)> ReadFaces(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var header = ReadAt(file, 0, 12);
        var faces = new List<long>();
        if (header.AsSpan(0, 4).SequenceEqual("ttcf"u8))
        {
            var count = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8));
            if (count is 0 or > 128) throw new InvalidDataException("Invalid system font collection.");
            var offsets = ReadAt(file, 12, checked((int)count * 4));
            for (var i = 0; i < count; i++) faces.Add(BinaryPrimitives.ReadUInt32BigEndian(offsets.AsSpan(i * 4)));
        }
        else faces.Add(0);
        var result = new List<(long Offset, byte[] Names)>();
        foreach (var face in faces)
        {
            var faceHeader = ReadAt(file, face, 12);
            var count = BinaryPrimitives.ReadUInt16BigEndian(faceHeader.AsSpan(4));
            if (count is 0 or > 4096) continue;
            var directory = ReadAt(file, face + 12, count * 16);
            for (var i = 0; i < count; i++)
            {
                var entry = directory.AsSpan(i * 16, 16);
                if (!entry[..4].SequenceEqual("name"u8)) continue;
                var offset = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
                var length = BinaryPrimitives.ReadUInt32BigEndian(entry[12..]);
                if (length is 0 or > 1024 * 1024) break;
                var names = ReadAt(file, offset, (int)length);
                // Reuse upstream's name-table parser with a minimal one-table SFNT view.
                var view = new byte[28 + names.Length];
                faceHeader.AsSpan(0, 4).CopyTo(view); view[5] = 1;
                "name"u8.CopyTo(view.AsSpan(12));
                BinaryPrimitives.WriteUInt32BigEndian(view.AsSpan(20), 28);
                BinaryPrimitives.WriteUInt32BigEndian(view.AsSpan(24), length);
                names.CopyTo(view, 28); result.Add((face, view));
                break;
            }
        }
        return result;
    }
    // All localized family/full/PostScript names, from the bounded one-table SFNT view.
    public static IReadOnlyList<string> Aliases(byte[] view, bool includeFamilies = true) =>
        NameValues(view, includeFamilies ? [1, 4, 6, 16] : [4, 6]);

    public static bool IsRegular(byte[] view) => NameValues(view, [2, 17]).Any(name =>
        name.Equals("Regular", StringComparison.OrdinalIgnoreCase) || name.Equals("Normal", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Roman", StringComparison.OrdinalIgnoreCase) || name.Equals("Book", StringComparison.OrdinalIgnoreCase)
        || name is "常规" or "標準" or "标准");

    private static IReadOnlyList<string> NameValues(byte[] view, int[] ids)
    {
        if (view.Length < 34) return [];
        const int start = 28;
        int U16(int offset) => BinaryPrimitives.ReadUInt16BigEndian(view.AsSpan(offset, 2));
        var count = U16(start + 2); var storage = start + U16(start + 4);
        if (start + 6 + count * 12 > view.Length || storage > view.Length) return [];
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < count; i++)
        {
            var record = start + 6 + i * 12;
            var platform = U16(record); var encoding = U16(record + 2); var id = U16(record + 6);
            if (!ids.Contains(id) || !(platform == 0 || platform == 3 && encoding is 0 or 1 or 10)) continue;
            var length = U16(record + 8); var offset = storage + U16(record + 10);
            if (length % 2 != 0 || offset > view.Length - length) continue;
            var name = System.Text.Encoding.BigEndianUnicode.GetString(view, offset, length).Trim('\0', ' ');
            if (!string.IsNullOrWhiteSpace(name)) aliases.Add(name);
        }
        return aliases.ToArray();
    }
    // Inspect a small cmap view before loading a large glyph/bitmap program.
    public static byte[] ReadCmap(string path, long face)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var header = ReadAt(file, face, 12);
        var count = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
        if (count is 0 or > 4096) throw new InvalidDataException("Invalid system font directory.");
        var directory = ReadAt(file, face + 12, count * 16);
        for (var i = 0; i < count; i++)
        {
            var entry = directory.AsSpan(i * 16, 16);
            if (!entry[..4].SequenceEqual("cmap"u8)) continue;
            var offset = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(entry[12..]);
            if (length is 0 or > 16 * 1024 * 1024) throw new InvalidDataException("System font cmap exceeds the metadata limit.");
            var table = ReadAt(file, offset, checked((int)length));
            var view = new byte[28 + table.Length];
            header.AsSpan(0, 4).CopyTo(view); view[5] = 1;
            "cmap"u8.CopyTo(view.AsSpan(12));
            BinaryPrimitives.WriteUInt32BigEndian(view.AsSpan(20), 28);
            BinaryPrimitives.WriteUInt32BigEndian(view.AsSpan(24), length);
            table.CopyTo(view, 28); return view;
        }
        return new byte[12];
    }
    private static byte[] ReadAt(FileStream file, long offset, int count)
    {
        if (offset < 0 || count < 0 || offset > file.Length - count) throw new InvalidDataException("Invalid system font table.");
        var bytes = new byte[count]; file.Position = offset; file.ReadExactly(bytes); return bytes;
    }
}
