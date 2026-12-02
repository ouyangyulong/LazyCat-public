namespace LazyCat.Core;

public enum FileFamily { Other, Image, SystemPreview, Archive, Pdf, Ebook, Office, Text, Markdown }

public static class FileFormats
{
    // Additional formats use bundled image codecs and the Windows codec fallback.
    public static IReadOnlyList<string> ImageExtensions { get; } =
        Array.AsReadOnly(new[] { ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".gif",
            ".avif", ".tif", ".tiff", ".heic", ".heif", ".jxr", ".wdp", ".hdp", ".ico", ".apng", ".avifs" });

    public static FileFamily Classify(string name)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (ImageExtensions.Contains(extension)) return FileFamily.Image;
        return extension switch
        {
            ".psd" or ".psb" or ".dwg" or ".dxf" or ".ai" or ".eps" or ".epsf" or ".epsi"
                or ".svg" or ".svgz" or ".cdr" => FileFamily.SystemPreview,
            ".zip" or ".cbz" or ".rar" or ".cbr" or ".7z" or ".cb7" or ".tar" or ".cbt" or ".gz" => FileFamily.Archive,
            ".pdf" => FileFamily.Pdf,
            ".txt" => FileFamily.Text,
            ".md" => FileFamily.Markdown,
            ".epub" or ".azw3" or ".mobi" => FileFamily.Ebook,
            ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".csv" => FileFamily.Office,
            _ => FileFamily.Other
        };
    }

    public static bool CanReadInternally(string name) => Classify(name) == FileFamily.Image;
    public static bool IsVideo(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".mov" or ".mp4" or ".m4v" or ".avi" or ".mkv" or ".webm" or ".mpg" or ".mpeg" or ".ts" or ".mts" or ".m2ts" or ".wmv" or ".flv" or ".3gp" or ".mxf" or ".vob" or ".ogv";
    public static bool IsAudio(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".mp3" or ".wav" or ".flac" or ".aac" or ".m4a" or ".m4b" or ".ogg" or ".oga" or ".opus" or ".wma"
        or ".aiff" or ".aif" or ".aifc" or ".caf" or ".ape" or ".wv" or ".ac3" or ".mka";
    public static bool IsMedia(string name) => IsVideo(name) || IsAudio(name);
    public static bool CanBrowseMedia(string name) => (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) && IsMedia(name);
    public static bool IsOfficeReadable(string name) => Path.GetExtension(name).ToLowerInvariant() is ".docx" or ".pptx" or ".xlsx" or ".csv";
    public static bool IsPdf(string name) => Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
    public static bool IsText(string name) => Path.GetExtension(name).Equals(".txt", StringComparison.OrdinalIgnoreCase);
    public static bool IsMarkdown(string name) => Path.GetExtension(name).Equals(".md", StringComparison.OrdinalIgnoreCase);
    public static bool IsEpub(string name) => Path.GetExtension(name).Equals(".epub", StringComparison.OrdinalIgnoreCase);
    public static bool IsKindleBook(string name) => Path.GetExtension(name).ToLowerInvariant() is ".mobi" or ".azw3";
    public static bool IsWebBook(string name) => IsEpub(name) || IsKindleBook(name);
    public static bool IsDocumentReadable(string name) => IsWebBook(name) || IsOfficeReadable(name) || IsPdf(name) || IsText(name) || IsMarkdown(name);
    public static bool IsZip(string name) => Path.GetExtension(name).ToLowerInvariant() is ".zip" or ".cbz";
    public static bool IsSevenZip(string name) => Path.GetExtension(name).ToLowerInvariant() is ".7z" or ".cb7";
    public static bool IsRarOrSevenZip(string name) => Path.GetExtension(name).ToLowerInvariant() is ".rar" or ".cbr" or ".7z" or ".cb7";
    public static bool IsTar(string name) => Path.GetExtension(name).ToLowerInvariant() is ".tar" or ".cbt";
    public static bool IsReadableArchive(string name) => IsZip(name) || IsRarOrSevenZip(name) || IsTar(name);
}
