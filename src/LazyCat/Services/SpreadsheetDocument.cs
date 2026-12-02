using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using ExcelDataReader;
using LazyCat.Core;

namespace LazyCat.Services;

public sealed record SpreadsheetCell(string Text, string? Formula = null, bool Unavailable = false,
    string? Foreground = null, string? Background = null, double FontSize = 14, bool Bold = false,
    bool Wrap = false, string Alignment = "left", string? FontName = null, bool Italic = false,
    string Underline = "none", bool Strike = false, string VerticalAlignment = "bottom", IReadOnlyList<SpreadsheetTextRun>? Runs = null);
public sealed record SpreadsheetTextRun(string Text, string? FontName, double? FontSize, bool? Bold,
    bool? Italic, string? Foreground, string? Underline, bool? Strike);
public sealed record SpreadsheetMerge(int FirstRow, int LastRow, int FirstColumn, int LastColumn);
public sealed class SpreadsheetSheet(string name)
{
    public string Name { get; } = name;
    public Dictionary<(int Row, int Column), SpreadsheetCell> Cells { get; } = new();
    public List<SpreadsheetMerge> Merges { get; } = new();
    public List<SpreadsheetMerge> UnsupportedObjects { get; } = new();
    public double[] ColumnWidths { get; set; } = [100];
    public double[] RowHeights { get; set; } = [26];
}

public sealed class SpreadsheetDocument
{
    public const string UnavailableText = "XXXX";
    public IReadOnlyList<SpreadsheetSheet> Sheets { get; }
    private SpreadsheetDocument(IReadOnlyList<SpreadsheetSheet> sheets) => Sheets = sheets;
    private ContentLocation? source;
    private SourceVersion sourceVersion;
    private bool sourceChanged;
    public void ValidateSource()
    {
        if (source is null) return;
        sourceChanged |= ContentDisplayIssues.Capture(source) != sourceVersion;
        if (sourceChanged) throw new ContentSourceChangedException();
    }
    private static readonly XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const int MaximumCells = 200000, MaximumRows = 100000, MaximumColumns = 16384;
    private sealed class Budget
    {
        private long characters, dimensions, xmlBytes, nodes;
        private int merges;
        public void Text(string? value)
        {
            if (value is null) return;
            if (value.Length > 65536 || (characters += value.Length) > 4L * 1024 * 1024)
                throw new NotSupportedException("表格单项文字超过 65536 字符或累计文字数据超过 4 Mi 字符，无法在当前阅读预算内呈现。");
        }
        public void Dimensions(int rows, int columns)
        {
            if ((dimensions += ((long)rows + columns) * sizeof(double)) > 16L * 1024 * 1024)
                throw new NotSupportedException("工作簿行列尺寸数据超过当前 16 MiB 阅读预算。");
        }
        public void Xml(long length)
        {
            if (length > 16L * 1024 * 1024 || (xmlBytes += length) > 32L * 1024 * 1024)
                throw new NotSupportedException("表格 XML 超过单项 16 MiB 或累计 32 MiB 阅读预算。");
        }
        public void Node() { if (++nodes > 500000) throw new NotSupportedException("工作簿 XML 节点超过当前阅读复杂度预算。"); }
        public void Merge() { if (++merges > 10000) throw new NotSupportedException("工作簿合并单元格超过当前阅读复杂度预算。"); }
    }
    private sealed class BudgetXmlReader : XmlTextReader
    {
        private readonly Budget budget;
        private readonly CancellationToken token;
        public BudgetXmlReader(Stream input, Budget budget, CancellationToken token) : base(input)
        { this.budget = budget; this.token = token; DtdProcessing = DtdProcessing.Prohibit; XmlResolver = null; }
        public override bool Read()
        {
            token.ThrowIfCancellationRequested();
            var result = base.Read();
            if (result) budget.Node();
            return result;
        }
    }
    public static SpreadsheetDocument Read(string path, CancellationToken token)
    {
        // This synchronous parser is called on a worker by the reader.
        using var admission=ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Document,token).AsTask().GetAwaiter().GetResult();
        var extension = Path.GetExtension(path);
        if (extension.ToLowerInvariant() is not (".xlsx" or ".csv"))
            throw new NotSupportedException("当前仅支持 XLSX／CSV 表格阅读，请使用系统默认应用打开。");
        var location = ContentLocation.Local(path);
        var version = ContentDisplayIssues.Capture(location);
        using var input = OfficeInput.Read(path, token);
        var result = extension.Equals(".csv", StringComparison.OrdinalIgnoreCase) ? ReadCsv(input, token) : ReadXlsx(input, token);
        token.ThrowIfCancellationRequested();
        result.source = location; result.sourceVersion = version;
        result.ValidateSource();
        return result;
    }
    private static XDocument Xml(ZipArchive zip, string name, Budget budget, CancellationToken token)
    {
        var entry = zip.GetEntry(name) ?? throw new InvalidDataException($"文档缺少 {name}。");
        budget.Xml(entry.Length); token.ThrowIfCancellationRequested();
        using var stream = entry.Open();
        using var reader = new BudgetXmlReader(stream, budget, token);
        return XDocument.Load(reader);
    }
    private static SpreadsheetDocument ReadXlsx(Stream input, CancellationToken token)
    {
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, true);
        var budget = new Budget();
        XDocument ReadXml(string name) => Xml(zip, name, budget, token);
        var book = ReadXml("xl/workbook.xml");
        var relationshipXml = ReadXml("xl/_rels/workbook.xml.rels");
        var relationships = relationshipXml.Root!.Elements()
            .Where(e => (string?)e.Attribute("TargetMode") != "External")
            .ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Target")!);
        var sharedItems = zip.GetEntry("xl/sharedStrings.xml") is null ? [] : ReadXml("xl/sharedStrings.xml").Root!.Elements(s + "si").ToArray();
        var strings = sharedItems.Select(e => { var value = StringText(e); budget.Text(value); return value; }).ToArray();
        var styleDocument = zip.GetEntry("xl/styles.xml") is null ? null : ReadXml("xl/styles.xml");
        var styles = styleDocument?.Root?.Element(s + "cellXfs")?.Elements().ToArray() ?? [];
        var baseStyles = styleDocument?.Root?.Element(s + "cellStyleXfs")?.Elements().ToArray() ?? [];
        var themeTarget = relationshipXml.Root?.Elements()
            .FirstOrDefault(e => ((string?)e.Attribute("Type"))?.EndsWith("/theme", StringComparison.Ordinal) == true
                && (string?)e.Attribute("TargetMode") != "External")?.Attribute("Target")?.Value;
        var themeUri = new Uri(new Uri("https://book.invalid/xl/"), themeTarget ?? "theme/theme1.xml");
        if (themeUri.Host != "book.invalid") throw new InvalidDataException("工作簿主题引用无效。");
        var themePath = Uri.UnescapeDataString(themeUri.AbsolutePath.TrimStart('/'));
        var theme = zip.GetEntry(themePath) == null ? null : ReadXml(themePath);
        var savedStyles = new SpreadsheetStyles(theme, styleDocument?.Root?.Element(s + "colors")?.Element(s + "indexedColors")?.Elements().ToArray());
        var fonts = styleDocument?.Root?.Element(s + "fonts")?.Elements().ToArray() ?? [];
        var fills = styleDocument?.Root?.Element(s + "fills")?.Elements().ToArray() ?? [];
        var formats = styleDocument?.Root?.Element(s + "numFmts")?.Elements().ToDictionary(e => Int(e, "numFmtId"), e => (string?)e.Attribute("formatCode") ?? "") ?? new();
        var calc = book.Root?.Element(s + "calcPr");
        var recalculate = True(calc, "forceFullCalc") || True(calc, "fullCalcOnLoad");
        var date1904 = True(book.Root?.Element(s + "workbookPr"), "date1904");
        var numberFormats = new SpreadsheetNumberFormats(date1904, CultureInfo.CurrentCulture);
        var sheets = new List<SpreadsheetSheet>(); int total = 0;
        foreach (var definition in book.Descendants(s + "sheet"))
        {
            token.ThrowIfCancellationRequested();
            if ((string?)definition.Attribute("state") is "hidden" or "veryHidden") continue;
            if (sheets.Count >= 256) throw new NotSupportedException("工作表数量超过当前阅读限制。");
            XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            if (!relationships.TryGetValue((string?)definition.Attribute(rel + "id") ?? "", out var target)) throw new InvalidDataException("工作表引用无效。");
            var uri = new Uri(new Uri("https://book.invalid/xl/"), target);
            if (uri.Host != "book.invalid") throw new InvalidDataException("工作表引用无效。");
            var sheetPath = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
            var xml = ReadXml(sheetPath);
            var sheet = new SpreadsheetSheet((string?)definition.Attribute("name") ?? "Sheet");
            var maxRow = 0; var maxColumn = 0;
            foreach (var row in xml.Descendants(s + "sheetData").Elements(s + "row"))
            {
                token.ThrowIfCancellationRequested();
                foreach (var cell in row.Elements(s + "c"))
                {
                    token.ThrowIfCancellationRequested();
                    if (++total > MaximumCells) throw new NotSupportedException("文档超过当前 20 万单元格阅读限制。");
                    var (r, c) = Address((string?)cell.Attribute("r") ?? throw new InvalidDataException("单元格地址缺失。"));
                    maxRow = Math.Max(maxRow, r); maxColumn = Math.Max(maxColumn, c);
                    var type = (string?)cell.Attribute("t"); var value = cell.Element(s + "v")?.Value;
                    var formulaNode = cell.Element(s + "f");
                    var unavailable = type == "e" || (formulaNode is not null && (string.IsNullOrEmpty(value) || recalculate || True(formulaNode, "ca")));
                    if (value == "" && formulaNode is null) value = null;
                    var style = styles.ElementAtOrDefault(Int(cell, "s"));
                    var formatId = Int(style, "numFmtId");
                    var text = unavailable ? UnavailableText : type switch
                    {
                        "s" => int.TryParse(value, out var id) && id >= 0 && id < strings.Length ? strings[id] : UnavailableText,
                        "inlineStr" => StringText(cell.Element(s + "is")),
                        "b" => value == "1" ? "TRUE" : "FALSE",
                        "str" or "d" => value ?? "",
                        _ => numberFormats.Format(value, formatId, formats.GetValueOrDefault(formatId))
                    };
                    var baseStyle = baseStyles.ElementAtOrDefault(Int(style, "xfId"));
                    var fontStyle = style?.Attribute("fontId") != null && (string?)style.Attribute("applyFont") is not ("0" or "false") ? style : baseStyle;
                    var font = fonts.ElementAtOrDefault(Int(fontStyle, "fontId"));
                    budget.Text(text); budget.Text(formulaNode?.Value);
                    var fill = fills.ElementAtOrDefault(Int(style, "fillId"))?.Element(s + "patternFill");
                    var alignment = style?.Element(s + "alignment");
                    sheet.Cells[(r, c)] = new(text, formulaNode?.Value, unavailable,
                        savedStyles.Color(font?.Element(s + "color")), (string?)fill?.Attribute("patternType") == "solid" ? savedStyles.Color(fill.Element(s + "fgColor")) : null,
                        Math.Clamp(Number(font?.Element(s + "sz"), "val", 10.5) * 4 / 3, 6, 96), font?.Element(s + "b") is { } bold && (string?)bold.Attribute("val") is not ("0" or "false"),
                        True(alignment, "wrapText"), (string?)alignment?.Attribute("horizontal") ?? (double.TryParse(value, CultureInfo.InvariantCulture, out _) && type is null ? "right" : "left"),
                        savedStyles.Font(font, text),
                        Enabled(font?.Element(s + "i")),
                        font?.Element(s + "u") is { } underline ? (string?)underline.Attribute("val") ?? "single" : "none",
                        Enabled(font?.Element(s + "strike")), (string?)alignment?.Attribute("vertical") ?? "bottom",
                        unavailable ? null : RichRuns(type == "s" && int.TryParse(value, out var stringId) && stringId >= 0 && stringId < sharedItems.Length
                            ? sharedItems[stringId] : type == "inlineStr" ? cell.Element(s + "is") : null, savedStyles));
                }
            }
            foreach (var merge in xml.Descendants(s + "mergeCell"))
            {
                token.ThrowIfCancellationRequested(); budget.Merge();
                if (sheet.Merges.Count >= 10000) throw new NotSupportedException("合并单元格数量超过当前阅读限制。");
                var parts = ((string?)merge.Attribute("ref") ?? "").Split(':');
                var first = Address(parts[0]); var last = Address(parts.Length == 2 ? parts[1] : parts[0]);
                if (last.Row < first.Row || last.Column < first.Column) throw new InvalidDataException("合并单元格范围无效。");
                sheet.Merges.Add(new(first.Row, last.Row, first.Column, last.Column));
                maxRow = Math.Max(maxRow, last.Row); maxColumn = Math.Max(maxColumn, last.Column);
            }
            // Charts, drawing images and embedded objects are explicit placeholders in this first grid reader.
            var drawingReferences = xml.Descendants(s + "drawing").Concat(xml.Descendants(s + "legacyDrawing")).ToArray();
            var sheetRelsPath = sheetPath[..(sheetPath.LastIndexOf('/') + 1)] + "_rels/" + Path.GetFileName(sheetPath) + ".rels";
            var sheetRels = zip.GetEntry(sheetRelsPath) is null ? null : ReadXml(sheetRelsPath);
            foreach (var reference in drawingReferences)
            {
                var relationship = sheetRels?.Root?.Elements().FirstOrDefault(e => (string?)e.Attribute("Id") == (string?)reference.Attribute(rel + "id"));
                var drawingTarget = (string?)relationship?.Attribute("Target");
                if (drawingTarget is null || (string?)relationship?.Attribute("TargetMode") == "External") { sheet.Cells[(0, 0)] = new(UnavailableText, Unavailable: true); continue; }
                var drawingUri = new Uri(new Uri("https://book.invalid/" + sheetPath), drawingTarget);
                if (drawingUri.Host != "book.invalid") throw new InvalidDataException("绘图引用无效。");
                var drawing = ReadXml(Uri.UnescapeDataString(drawingUri.AbsolutePath.TrimStart('/')));
                XNamespace xdr = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
                var anchors = drawing.Root?.Elements().Where(e => e.Name.LocalName is "oneCellAnchor" or "twoCellAnchor" or "absoluteAnchor").ToArray() ?? [];
                if (anchors.Length == 0) sheet.Cells[(0, 0)] = new(UnavailableText, Unavailable: true);
                foreach (var anchor in anchors)
                {
                    token.ThrowIfCancellationRequested();
                    if (sheet.UnsupportedObjects.Count >= 1000) throw new NotSupportedException("表格绘图数量超过当前阅读限制。");
                    int Marker(string marker, string field, int fallback) => int.TryParse(anchor.Element(xdr + marker)?.Element(xdr + field)?.Value, out var number) ? number : fallback;
                    var r = Marker("from", "row", 0); var c = Marker("from", "col", 0);
                    var endRow = Marker("to", "row", r + 5); var endColumn = Marker("to", "col", c + 3);
                    if (r < 0 || c < 0 || endRow < r || endColumn < c || endRow >= MaximumRows || endColumn >= MaximumColumns) throw new InvalidDataException("绘图范围无效。");
                    sheet.UnsupportedObjects.Add(new(r, endRow, c, endColumn));
                    maxRow = Math.Max(maxRow, endRow); maxColumn = Math.Max(maxColumn, endColumn);
                }
            }
            if (xml.Root?.Name != s + "worksheet") sheet.Cells[(0, 0)] = new(UnavailableText, Unavailable: true);
            var defaultRow = Number(xml.Root?.Element(s + "sheetFormatPr"), "defaultRowHeight", 19.5) * 4 / 3;
            budget.Dimensions(maxRow + 1, maxColumn + 1);
            sheet.RowHeights = Enumerable.Repeat(Math.Clamp(defaultRow, 8, 2000), maxRow + 1).ToArray();
            sheet.ColumnWidths = Enumerable.Repeat(100d, maxColumn + 1).ToArray();
            foreach (var column in xml.Descendants(s + "cols").Elements(s + "col"))
            {
                token.ThrowIfCancellationRequested();
                var min = Int(column, "min") - 1; var max = Math.Min(Int(column, "max"), maxColumn + 1);
                if (min < 0) throw new InvalidDataException("列范围无效。");
                for (var c = min; c < max; c++) sheet.ColumnWidths[c] = True(column, "hidden") ? 0 : Math.Clamp(Number(column, "width", 13.5) * 7 + 5, 8, 4000);
            }
            foreach (var row in xml.Descendants(s + "sheetData").Elements(s + "row"))
            {
                var index = Int(row, "r") - 1;
                if (index >= 0 && index < sheet.RowHeights.Length) sheet.RowHeights[index] = True(row, "hidden") ? 0 : Math.Clamp(Number(row, "ht", defaultRow * 3 / 4) * 4 / 3, 8, 2000);
            }
            sheets.Add(sheet);
        }
        if (sheets.Count == 0) throw new NotSupportedException("文档没有可阅读的工作表。");
        return new(sheets);
    }
    private static SpreadsheetDocument ReadCsv(Stream input, CancellationToken token)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        using var reader = ExcelReaderFactory.CreateCsvReader(input, new ExcelReaderConfiguration { LeaveOpen = true, FallbackEncoding = System.Text.Encoding.GetEncoding(936) });
        var sheet = new SpreadsheetSheet("CSV"); var row = 0; int count = 0;
        var budget = new Budget();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (row >= MaximumRows || reader.FieldCount > MaximumColumns) throw new NotSupportedException("表格行列数超过当前阅读限制。");
            for (var column = 0; column < reader.FieldCount; column++)
            {
                if (++count > MaximumCells) throw new NotSupportedException("文档超过当前 20 万单元格阅读限制。");
                var text = reader.GetValue(column)?.ToString() ?? "";
                budget.Text(text);
                if (text.Length > 0) sheet.Cells[(row, column)] = new(text);
            }
            row++;
        }
        budget.Dimensions(Math.Max(1, row), Math.Max(1, reader.FieldCount));
        sheet.RowHeights = Enumerable.Repeat(26d, Math.Max(1, row)).ToArray();
        sheet.ColumnWidths = Enumerable.Repeat(100d, Math.Max(1, reader.FieldCount)).ToArray();
        return new([sheet]);
    }
    public static (int Row, int Column) Address(string address)
    {
        int i = 0, column = 0;
        while (i < address.Length && address[i] is >= 'A' and <= 'Z') { column = checked(column * 26 + address[i++] - 'A' + 1); if (column > MaximumColumns) throw new NotSupportedException("表格列数超过当前阅读限制。"); }
        if (column < 1 || !int.TryParse(address.AsSpan(i), out var row) || row is < 1 or > MaximumRows) throw new InvalidDataException("单元格地址无效或超出当前行数限制。");
        return (row - 1, column - 1);
    }
    private static string StringText(XElement? item) => item == null ? "" : string.Concat(item.Elements()
        .Where(e => e.Name == s + "t" || e.Name == s + "r")
        .Select(e => e.Name == s + "t" ? e.Value : e.Element(s + "t")?.Value));

    private static IReadOnlyList<SpreadsheetTextRun>? RichRuns(XElement? item, SpreadsheetStyles styles)
    {
        if (item == null || !item.Elements(s + "r").Any()) return null;
        return item.Elements().Where(e => e.Name == s + "t" || e.Name == s + "r").Select(run =>
        {
            var text = run.Name == s + "t" ? run.Value : run.Element(s + "t")?.Value ?? "";
            var props = run.Element(s + "rPr");
            bool? Flag(string name) => props?.Element(s + name) is { } property ? Enabled(property) : null;
            var size = props?.Element(s + "sz");
            var underline = props?.Element(s + "u");
            return new SpreadsheetTextRun(text, styles.Font(props, text), size == null ? null : Math.Clamp(Number(size, "val", 10.5) * 4 / 3, 6, 96),
                Flag("b"), Flag("i"), styles.Color(props?.Element(s + "color")), underline == null ? null : (string?)underline.Attribute("val") ?? "single", Flag("strike"));
        }).ToArray();
    }
    private static int Int(XElement? e, string name) => int.TryParse((string?)e?.Attribute(name), out var result) && result >= 0 ? result : 0;
    private static double Number(XElement? e, string name, double fallback) => double.TryParse((string?)e?.Attribute(name), CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : fallback;
    private static bool True(XElement? e, string name) => (string?)e?.Attribute(name) is "1" or "true";
    private static bool Enabled(XElement? e) => e is not null && (string?)e.Attribute("val") is not ("0" or "false");
}
