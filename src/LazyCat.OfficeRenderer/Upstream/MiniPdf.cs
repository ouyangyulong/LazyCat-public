using System.IO.Compression;

namespace MiniSoftware;

/// <summary>
/// Options for Office-to-PDF conversion.
/// </summary>
public sealed record MiniPdfOutlineEntry(string Title, int Level, int PageIndex);

public sealed class MiniPdfConversionOptions
{
    public Action<IReadOnlyList<MiniPdfOutlineEntry>>? OutlineReady { get; set; }
    /// <summary>Optional collector populated with diagnostics for this conversion.</summary>
    public MiniPdfConversionDiagnostics? Diagnostics { get; set; }

    /// <summary>Compress the in-memory reading page streams.</summary>
    public bool Compress { get; set; }

}

/// <summary>
/// Collects non-fatal diagnostics produced while converting an Office document.
/// </summary>
public sealed class MiniPdfConversionDiagnostics
{
    private readonly Dictionary<string, int> _missingFonts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Requested font families that could not be resolved without fallback.</summary>
    public IReadOnlyList<MiniPdfMissingFont> MissingFonts
    {
        get
        {
            lock (_missingFonts)
                return _missingFonts
                    .OrderByDescending(item => item.Value)
                    .ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(item => new MiniPdfMissingFont(item.Key, item.Value))
                    .ToArray();
        }
    }

    internal void Reset()
    {
        lock (_missingFonts)
            _missingFonts.Clear();
    }

    internal void RecordMissingFont(string fontFamily, int occurrenceCount)
    {
        if (string.IsNullOrWhiteSpace(fontFamily) || occurrenceCount <= 0) return;
        lock (_missingFonts)
        {
            _missingFonts.TryGetValue(fontFamily, out var existingCount);
            _missingFonts[fontFamily] = existingCount + occurrenceCount;
        }
    }
}

/// <summary>Describes one unresolved requested font family.</summary>
public sealed class MiniPdfMissingFont
{
    internal MiniPdfMissingFont(string fontFamily, int occurrenceCount)
    {
        FontFamily = fontFamily;
        OccurrenceCount = occurrenceCount;
    }

    /// <summary>The font family requested by the source Office document.</summary>
    public string FontFamily { get; }

    /// <summary>Number of text blocks that requested this font family.</summary>
    public int OccurrenceCount { get; }
}

/// <summary>
/// Stream renderer for DOCX/PPTX reading pages.
/// No path-based PDF export or XLSX conversion is exposed by LazyCat.
/// </summary>
public static class MiniPdf
{
    private static readonly List<(string Name, byte[] Data)> _registeredFonts = new();

    /// <summary>
    /// Registers a TrueType (.ttf) or TrueType Collection (.ttc) font for use in PDF generation.
    /// This is required for environments where system fonts are unavailable (e.g. Blazor WASM).
    /// </summary>
    /// <param name="name">A descriptive name for the font (e.g. "NotoSansSC").</param>
    /// <param name="fontData">The raw bytes of the .ttf or .ttc font file.</param>
    public static void RegisterFont(string name, byte[] fontData)
    {
#if NET6_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(fontData);
#else
        if (name is null) throw new ArgumentNullException(nameof(name));
        if (fontData is null) throw new ArgumentNullException(nameof(fontData));
#endif
        lock (_registeredFonts)
            _registeredFonts.Add((name, fontData));
    }

    /// <summary>
    /// Returns a snapshot of all registered fonts.
    /// </summary>
    internal static List<(string Name, byte[] Data)> GetRegisteredFonts()
    {
        lock (_registeredFonts)
            return new List<(string, byte[])>(_registeredFonts);
    }

    /// <summary>
    /// Converts an Office document stream (.docx or .pptx) directly to a PDF stream.
    /// The format is auto-detected by inspecting the underlying ZIP package contents.
    /// </summary>
    /// <param name="inputStream">Stream containing .xlsx, .docx, or .pptx data.</param>
    /// <param name="outputStream">Writable stream that receives the PDF data.</param>
    /// <param name="options">Optional conversion settings.</param>
    public static void ConvertToPdf(Stream inputStream, Stream outputStream, MiniPdfConversionOptions? options = null)
    {
#if NET6_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(inputStream);
        ArgumentNullException.ThrowIfNull(outputStream);
#else
        if (inputStream is null) throw new ArgumentNullException(nameof(inputStream));
        if (outputStream is null) throw new ArgumentNullException(nameof(outputStream));
#endif
        if (!outputStream.CanWrite)
            throw new ArgumentException("Output stream must be writable.", nameof(outputStream));

        options = PrepareConversionOptions(options);
        var document = ConvertStreamToDocument(inputStream, options);
        if (options.OutlineReady is { } outlineReady)
        {
            var pageIndexes = document.Pages.Select((page, index) => (page, index)).ToDictionary(item => item.page, item => item.index);
            outlineReady(document.Outline.Where(entry => pageIndexes.ContainsKey(entry.Page))
                .Select(entry => new MiniPdfOutlineEntry(entry.Title, entry.Level, pageIndexes[entry.Page])).ToArray());
        }
        document.Save(outputStream, CreatePdfSaveOptions(options));
    }

    private static MiniPdfConversionOptions PrepareConversionOptions(MiniPdfConversionOptions? options)
    {
        options ??= new MiniPdfConversionOptions();
        options.Diagnostics?.Reset();
        return options;
    }

    private static PdfDocument ConvertStreamToDocument(Stream inputStream, MiniPdfConversionOptions options)
    {
        // Ensure we have a seekable stream so ZipArchive can read the central directory
        // and the converter can subsequently re-read the package.
        Stream seekable;
        bool ownsSeekable = false;
        if (inputStream.CanSeek)
        {
            seekable = inputStream;
        }
        else
        {
            var ms = new MemoryStream();
            inputStream.CopyTo(ms);
            ms.Position = 0;
            seekable = ms;
            ownsSeekable = true;
        }

        try
        {
            var startPosition = seekable.Position;
            var format = DetectOfficeFormat(seekable);
            seekable.Position = startPosition;

            switch (format)
            {
                case OfficeFormat.Docx:
                    return DocxToPdfConverter.Convert(seekable);
                case OfficeFormat.Pptx:
                    return PptxToPdfConverter.Convert(seekable);
                default:
                    throw new NotSupportedException(
                        "Unable to detect Office format from stream. Supported reading formats: .docx, .pptx.");
            }
        }
        finally
        {
            if (ownsSeekable)
                seekable.Dispose();
        }
    }

    private enum OfficeFormat
    {
        Unknown,
        Docx,
        Pptx,
    }

    private static OfficeFormat DetectOfficeFormat(Stream seekableStream)
    {
        try
        {
            using var archive = new ZipArchive(seekableStream, ZipArchiveMode.Read, leaveOpen: true);
            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName;
                if (name.StartsWith("word/", StringComparison.OrdinalIgnoreCase))
                    return OfficeFormat.Docx;
                if (name.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                    return OfficeFormat.Unknown;
                if (name.StartsWith("ppt/", StringComparison.OrdinalIgnoreCase))
                    return OfficeFormat.Pptx;
            }
        }
        catch (InvalidDataException)
        {
            return OfficeFormat.Unknown;
        }

        return OfficeFormat.Unknown;
    }

    private static PdfSaveOptions? CreatePdfSaveOptions(MiniPdfConversionOptions options)
        => options.Compress || options.Diagnostics != null
            ? new PdfSaveOptions
            {
                CompressContentStreams = options.Compress,
                Diagnostics = options.Diagnostics,
            }
            : null;

}
