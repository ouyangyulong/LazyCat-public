using System.Globalization;
using ExcelNumberFormat;

namespace LazyCat.Services;

// A workbook-scoped, bounded format cache. This formats saved values; it never evaluates formulas.
public sealed class SpreadsheetNumberFormats(bool date1904, CultureInfo culture)
{
    private readonly Dictionary<string, NumberFormat> parsed = new(StringComparer.Ordinal);
    public string Format(string? saved, int id, string? custom)
    {
        if (saved is null) return "";
        if (!double.TryParse(saved, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) return SpreadsheetDocument.UnavailableText;
        var code = custom ?? BuiltIn(id);
        if (code is null || code.Length > 1024) return SpreadsheetDocument.UnavailableText;
        if (!parsed.TryGetValue(code, out var format))
        {
            if (parsed.Count >= 256) parsed.Clear();
            format = new NumberFormat(code); parsed[code] = format;
        }
        if (!format.IsValid) return SpreadsheetDocument.UnavailableText;
        // Invalid Excel dates must not be returned as raw serial numbers by a formatter fallback.
        if (format.IsDateTimeFormat && (number < 0 || number >= (date1904 ? 2957004 : 2958466))) return SpreadsheetDocument.UnavailableText;
        try { return format.Format(number, culture, date1904); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException) { return SpreadsheetDocument.UnavailableText; }
    }
    private static string? BuiltIn(int id) => id switch
    {
        0 => "General", 1 => "0", 2 => "0.00", 3 => "#,##0", 4 => "#,##0.00",
        5 => "\"$\"#,##0;(\"$\"#,##0)", 6 => "\"$\"#,##0;[Red](\"$\"#,##0)",
        7 => "\"$\"#,##0.00;(\"$\"#,##0.00)", 8 => "\"$\"#,##0.00;[Red](\"$\"#,##0.00)",
        9 => "0%", 10 => "0.00%", 11 => "0.00E+00", 12 => "# ?/?", 13 => "# ??/??",
        14 => "m/d/yy", 15 => "d-mmm-yy", 16 => "d-mmm", 17 => "mmm-yy",
        18 => "h:mm AM/PM", 19 => "h:mm:ss AM/PM", 20 => "h:mm", 21 => "h:mm:ss", 22 => "m/d/yy h:mm",
        // Localized built-ins used by Chinese workbooks (ECMA / Microsoft's numbering-format table).
        27 or 36 or 50 or 52 or 57 => "yyyy\"年\"m\"月\"",
        28 or 29 or 51 or 53 or 54 or 58 => "m\"月\"d\"日\"",
        30 => "m-d-yy", 31 => "yyyy\"年\"m\"月\"d\"日\"",
        32 => "h\"时\"mm\"分\"", 33 => "h\"时\"mm\"分\"ss\"秒\"",
        34 or 55 => "AM/PMh\"时\"mm\"分\"", 35 or 56 => "AM/PMh\"时\"mm\"分\"ss\"秒\"",
        37 => "#,##0;(#,##0)", 38 => "#,##0;[Red](#,##0)", 39 => "#,##0.00;(#,##0.00)", 40 => "#,##0.00;[Red](#,##0.00)",
        41 => "_(* #,##0_);_(* (#,##0);_(* \"-\"_);_(@_)",
        42 => "_(\"$\"* #,##0_);_(\"$\"* (#,##0);_(\"$\"* \"-\"_);_(@_)",
        43 => "_(* #,##0.00_);_(* (#,##0.00);_(* \"-\"??_);_(@_)",
        44 => "_(\"$\"* #,##0.00_);_(\"$\"* (#,##0.00);_(\"$\"* \"-\"??_);_(@_)",
        45 => "mm:ss", 46 => "[h]:mm:ss", 47 => "mmss.0", 48 => "##0.0E+0", 49 => "@", _ => null
    };
}
