using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using Avalonia.Media;

namespace LazyCat.Services;

public sealed record InstalledFontChoice(string FamilyName, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public static class InstalledFontNames
{
    private static readonly Lazy<Dictionary<string, FontFamily>> families = new(() =>
    {
        var result = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);
        var installed = FontManager.Current.SystemFonts.ToArray();
        foreach (var font in installed) result.TryAdd(font.Name, font);
        foreach (var font in installed) result.TryAdd(Localize(font.Name).DisplayName, font);
        return result;
    });

    public static FontFamily ResolveFamily(string? name) => name != null && families.Value.TryGetValue(name, out var font)
        ? font : FontFamily.Default;

    private static readonly ConcurrentDictionary<string, string> names = new(StringComparer.Ordinal);

    public static InstalledFontChoice Localize(string family)
    {
        var display = names.GetOrAdd(family, name =>
        {
            try
            {
                // FontManager owns the cached typeface. Read only its naming table.
                if (FontManager.Current.TryGetGlyphTypeface(new Typeface(name), out var face)
                    && face.TryGetTable(0x6e616d65, out var table)) return ChineseFamilyName(table) ?? name;
            }
            catch (Exception) { /* A missing/invalid optional name must not hide an installed font. */ }
            return name;
        });
        return new(family, display);
    }

    // OpenType 'name', versions 0 and 1. Keep renderer identifiers separate from translated labels.
    public static string? ChineseFamilyName(byte[] table)
    {
        if (table.Length < 6 || table.Length > 4 * 1024 * 1024) return null;
        int U16(int offset) => BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(offset, 2));
        var version = U16(0); var count = U16(2); var storage = U16(4);
        if (version > 1 || 6 + count * 12 > table.Length || storage > table.Length) return null;
        string? Read(int offset, int length) => length % 2 == 0 && offset >= 0 && offset <= table.Length - length
            ? Encoding.BigEndianUnicode.GetString(table, offset, length).Trim('\0', ' ') : null;
        var bestScore = int.MaxValue; string? best = null;
        for (var i = 0; i < count; i++)
        {
            var record = 6 + i * 12;
            var platform = U16(record); var encoding = U16(record + 2); var language = U16(record + 4); var id = U16(record + 6);
            if (id is not (1 or 16) || !(platform == 0 || platform == 3 && encoding is 0 or 1 or 10)) continue;
            var chinese = platform == 3 && language < 0x8000 && (language & 0x3ff) == 4;
            if (version == 1 && language >= 0x8000)
            {
                var tags = 6 + count * 12; var index = language - 0x8000;
                if (tags + 2 <= table.Length && index < U16(tags) && tags + 2 + (index + 1) * 4 <= table.Length)
                {
                    var tag = tags + 2 + index * 4;
                    var text = Read(storage + U16(tag + 2), U16(tag));
                    chinese = text == "zh" || text?.StartsWith("zh-", StringComparison.OrdinalIgnoreCase) == true;
                }
            }
            if (!chinese) continue;
            var score = (language == 0x804 ? 0 : language == 0x404 ? 2 : 4) + (id == 16 ? 0 : 1);
            var value = Read(storage + U16(record + 10), U16(record + 8));
            if (!string.IsNullOrWhiteSpace(value) && score < bestScore) { best = value; bestScore = score; }
        }
        return best;
    }
}
