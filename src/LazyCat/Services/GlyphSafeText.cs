using System.Globalization;
using System.Text;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;

namespace LazyCat.Services;

// Avalonia 11.3 can shape the rest of a script run with the default font after
// an unmatched character. Keep that one character visibly marked, allowing the
// following text to use normal system fallback. Never change model/source text
// or UTF-16 positions used by text navigation and search.
public static class GlyphSafeText
{
    public static TextLayout CreateLayout(string text, Typeface typeface, double size, IBrush brush, double width, double lineHeight = double.NaN,
        int selectionStart = -1, int selectionLength = 0, double letterSpacing = 0, int maxLines = 0)
    {
        var safe = ForLayout(text);
        var overrides = new List<ValueSpan<TextRunProperties>>(); var position = 0;
        // Some system fallback runs containing supplementary CJK are not split
        // by the formatter. Explicit spans preserve both surrogate positions.
        foreach (var rune in safe.EnumerateRunes())
        {
            var runFace = typeface;
            var selected = position >= selectionStart && position < (long)selectionStart + selectionLength;
            var explicitFace = false;
            if (rune.Value is >= 0x20000 and <= 0x3ffff && FontManager.Current.TryMatchCharacter(rune.Value, FontStyle.Normal, FontWeight.Normal,
                FontStretch.Normal, null, CultureInfo.CurrentCulture, out var face))
            { runFace = face; explicitFace = true; }
            if (selected || explicitFace)
            {
                var ink = selected ? Brushes.Black : brush;
                if (overrides.Count > 0 && overrides[^1] is var previous && previous.Start + previous.Length == position
                    && previous.Value.Typeface == runFace && previous.Value.ForegroundBrush == ink)
                    overrides[^1] = new(previous.Start, previous.Length + rune.Utf16SequenceLength, previous.Value);
                else overrides.Add(new(position, rune.Utf16SequenceLength, new GenericTextRunProperties(runFace, size, foregroundBrush: ink)));
            }
            position += rune.Utf16SequenceLength;
        }
        return new TextLayout(safe, typeface, size, brush, textWrapping: TextWrapping.Wrap, maxWidth: width,
            lineHeight: lineHeight, letterSpacing: letterSpacing, maxLines: maxLines, textStyleOverrides: overrides);
    }
    private static readonly Dictionary<int, bool> coverage = new();
    public static IValueConverter Converter { get; } = new FuncValueConverter<string?, string?>(value => value is null ? null : ForLayout(value));
    public static string ForLayout(string text)
    {
        StringBuilder? result = null; var position = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            var check = rune.Value > 127 && category is not (UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);
            var supported = true;
            if (check)
            {
                lock (coverage)
                {
                    if (!coverage.TryGetValue(rune.Value, out supported))
                    {
                        supported = FontManager.Current.TryMatchCharacter(rune.Value, FontStyle.Normal, FontWeight.Normal,
                            FontStretch.Normal, null, CultureInfo.CurrentCulture, out var face)
                            && face.GlyphTypeface.TryGetGlyph((uint)rune.Value, out var glyph) && glyph != 0;
                        if (coverage.Count >= 4096) coverage.Clear();
                        coverage[rune.Value] = supported;
                    }
                }
            }
            if (!supported)
            {
                result ??= new StringBuilder(text[..position]);
                result.Append('\ufffd'); if (rune.Utf16SequenceLength == 2) result.Append('\ufeff');
            }
            else if (result is not null) result.Append(rune.ToString());
            position += rune.Utf16SequenceLength;
        }
        return result?.ToString() ?? text;
    }
}
