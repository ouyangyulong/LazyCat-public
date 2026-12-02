using System.Globalization;
using System.Xml.Linq;

namespace LazyCat.Services;

// Saved styles only. No formula calculation, font installation or source writes.
internal sealed class SpreadsheetStyles(XDocument? theme, XElement[]? indexedColors)
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly string[] Slots = ["lt1", "dk1", "lt2", "dk2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink"];
    private static readonly string[] Defaults = ["FFFFFF", "000000", "EEECE1", "1F497D", "4F81BD", "C0504D", "9BBB59", "8064A2", "4BACC6", "F79646", "0000FF", "800080"];
    private static readonly string[] Indexed = ("000000 FFFFFF FF0000 00FF00 0000FF FFFF00 FF00FF 00FFFF " +
        "000000 FFFFFF FF0000 00FF00 0000FF FFFF00 FF00FF 00FFFF " +
        "800000 008000 000080 808000 800080 008080 C0C0C0 808080 " +
        "9999FF 993366 FFFFCC CCFFFF 660066 FF8080 0066CC CCCCCC " +
        "000080 FF00FF FFFF00 00FFFF 800080 800000 008080 0000FF " +
        "00CCFF CCFFFF CCFFCC FFFF99 99CCFF FF99CC CC99FF FFCC99 " +
        "3366FF 33CCCC 99CC00 FFCC00 FF9900 FF6600 666699 969696 " +
        "003366 339966 003300 333300 993300 993366 333399 333333").Split(' ');

    public string? Color(XElement? element)
    {
        if (element == null || (string?)element.Attribute("auto") is "1" or "true") return null;
        var rgb = (string?)element.Attribute("rgb");
        if (int.TryParse((string?)element.Attribute("theme"), out var slot) && slot >= 0 && slot < Slots.Length)
        {
            var item = theme?.Descendants(A + "clrScheme").FirstOrDefault()?.Element(A + Slots[slot])?.Elements().FirstOrDefault();
            rgb = (string?)item?.Attribute(item.Name == A + "sysClr" ? "lastClr" : "val") ?? Defaults[slot];
        }
        else if (int.TryParse((string?)element.Attribute("indexed"), out var index))
        {
            if (index is < 0 or >= 64) return null; // 64/65 are automatic system foreground/background.
            rgb = indexedColors != null && index < indexedColors.Length ? (string?)indexedColors[index].Attribute("rgb") : Indexed[index];
        }
        if (rgb?.Length == 8) rgb = rgb[2..];
        if (rgb?.Length != 6 || !uint.TryParse(rgb, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return null;
        if (double.TryParse((string?)element.Attribute("tint"), CultureInfo.InvariantCulture, out var tint) && double.IsFinite(tint) && tint != 0)
            value = Tint(value, Math.Clamp(tint, -1, 1));
        return "#" + value.ToString("X6", CultureInfo.InvariantCulture);
    }

    public string? Font(XElement? font, string text)
    {
        XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var name = (string?)font?.Element(s + "name")?.Attribute("val") ?? (string?)font?.Element(s + "rFont")?.Attribute("val");
        var schemeName = (string?)font?.Element(s + "scheme")?.Attribute("val");
        if (schemeName is not ("major" or "minor")) return name;
        var group = theme?.Descendants(A + "fontScheme").FirstOrDefault()?.Element(A + (schemeName + "Font"));
        if (group == null) return name;
        if (text.Any(c => c is >= '\u3000' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF'))
        {
            var east = (string?)group.Element(A + "ea")?.Attribute("typeface");
            if (!string.IsNullOrWhiteSpace(east)) return east;
            var script = text.Any(c => c is >= '\u3040' and <= '\u30FF') ? "Jpan"
                : text.Any(c => c is >= '\uAC00' and <= '\uD7AF') ? "Hang" : "Hans";
            var supplemental = (string?)group.Elements(A + "font").FirstOrDefault(e => (string?)e.Attribute("script") == script)?.Attribute("typeface");
            if (!string.IsNullOrWhiteSpace(supplemental)) return supplemental;
        }
        var latin = (string?)group.Element(A + "latin")?.Attribute("typeface");
        return string.IsNullOrWhiteSpace(latin) ? name : latin;
    }

    private static uint Tint(uint rgb, double tint)
    {
        var r = (rgb >> 16) / 255d; var g = ((rgb >> 8) & 255) / 255d; var b = (rgb & 255) / 255d;
        var max = Math.Max(r, Math.Max(g, b)); var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2; var d = max - min;
        var saturation = d == 0 ? 0 : d / (1 - Math.Abs(2 * l - 1));
        var hue = d == 0 ? 0 : max == r ? ((g - b) / d + (g < b ? 6 : 0)) / 6
            : max == g ? ((b - r) / d + 2) / 6 : ((r - g) / d + 4) / 6;
        l = tint < 0 ? l * (1 + tint) : l * (1 - tint) + tint;
        var c = (1 - Math.Abs(2 * l - 1)) * saturation; var x = c * (1 - Math.Abs(hue * 6 % 2 - 1)); var m = l - c / 2;
        var (rr, gg, bb) = (hue * 6) switch
        {
            < 1 => (c, x, 0d), < 2 => (x, c, 0d), < 3 => (0d, c, x),
            < 4 => (0d, x, c), < 5 => (x, 0d, c), _ => (c, 0d, x)
        };
        uint Byte(double component) => (uint)Math.Clamp(Math.Round((component + m) * 255), 0, 255);
        return Byte(rr) << 16 | Byte(gg) << 8 | Byte(bb);
    }
}
