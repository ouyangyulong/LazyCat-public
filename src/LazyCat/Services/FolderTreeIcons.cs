using Avalonia.Media;
using LazyCat.Core;

namespace LazyCat.Services;

// System symbol names and semantic hints; vector geometry is only a compatibility fallback.
public sealed record FolderTreeIcon(Geometry Data, string Description, string SystemSymbol);

public static class FolderTreeIcons
{
    public static readonly FolderTreeIcon Folder = Icon("文件夹", "folder",
        "M1,4 L6,4 L8,6 L15,6 L15,14 L1,14 Z");
    private static readonly FolderTreeIcon Home = Icon("个人主目录", "house",
        "M1,7 L8,1 L15,7 M3,6 L3,15 L6,15 L6,10 L10,10 L10,15 L13,15 L13,6");
    private static readonly FolderTreeIcon Applications = Icon("应用程序文件夹", "square.grid.2x2",
        "M4,14 L10,2 M6,2 L12,14 M2,10 L14,10");
    private static readonly FolderTreeIcon Cloud = Icon("云存储文件夹", "cloud",
        "M4,13 C0,13 0,7 4,7 C4,1 12,1 12,7 C16,6 17,13 12,13 Z");
    public static readonly FolderTreeIcon Disk = Icon("磁盘", "externaldrive",
        "M4,2 L12,2 L15,11 L15,14 L1,14 L1,11 Z M1,11 L15,11 M11,12.5 L12.5,12.5");
    private static readonly FolderTreeIcon Desktop = Icon("桌面文件夹", "desktopcomputer",
        "M1,2 L15,2 L15,11 L1,11 Z M8,11 L8,14 M5,14 L11,14");
    private static readonly FolderTreeIcon Documents = Icon("文稿文件夹", "doc",
        "M3,1 L10,1 L14,5 L14,15 L3,15 Z M10,1 L10,5 L14,5 M6,8 L11,8 M6,11 L11,11");
    private static readonly FolderTreeIcon Downloads = Icon("下载文件夹", "arrow.down.circle",
        "M8,1 L8,11 M4,7 L8,11 L12,7 M2,11 L2,15 L14,15 L14,11");
    private static readonly FolderTreeIcon Pictures = Icon("图片文件夹", "photo",
        "M1,2 L15,2 L15,14 L1,14 Z M1,12 L6,7 L10,11 L12,9 L15,12 M11,5 L11.1,5");
    private static readonly FolderTreeIcon Movies = Icon("影片文件夹", "film",
        "M1,4 L10,4 L10,13 L1,13 Z M10,7 L15,4 L15,13 L10,10");
    private static readonly FolderTreeIcon Music = Icon("音乐文件夹", "music.note",
        "M6,12 L6,3 L14,1 L14,10 M6,5 L14,3 M6,12 A2.5,2 0 1 1 3.5,10 A2.5,2 0 0 1 6,12 M14,10 A2.5,2 0 1 1 11.5,8 A2.5,2 0 0 1 14,10");
    public static readonly FolderTreeIcon Archive = Icon("压缩包", "archivebox",
        "M2,1 L14,1 L14,15 L2,15 Z M7,1 L7,3 L9,3 L9,5 L7,5 L7,7 L9,7 L9,9 L7,9 L7,12 L10,12 L10,9");

    private static FolderTreeIcon Icon(string description, string symbol, string data) => new(Geometry.Parse(data), description, symbol);

    public static FolderTreeIcon ForMacPath(string path, string home)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
        bool Is(string target) => FileOrdering.PathComparer.Equals(path, target);
        // Match actual locations, never names: a book folder called "Downloads" stays an ordinary folder.
        if (Is(home)) return Home;
        if (Is("/Applications") || Is("/System/Applications") || Is(Path.Combine(home, "Applications"))) return Applications;
        if (Is(Path.Combine(home, "Library", "Mobile Documents", "com~apple~CloudDocs"))
            || FileOrdering.PathComparer.Equals(Path.GetDirectoryName(path), Path.Combine(home, "Library", "CloudStorage"))) return Cloud;
        if (Is("/") || Path.GetDirectoryName(path) == "/Volumes") return Disk;
        if (Is(Path.Combine(home, "Desktop"))) return Desktop;
        if (Is(Path.Combine(home, "Documents"))) return Documents;
        if (Is(Path.Combine(home, "Downloads"))) return Downloads;
        if (Is(Path.Combine(home, "Pictures"))) return Pictures;
        if (Is(Path.Combine(home, "Movies"))) return Movies;
        if (Is(Path.Combine(home, "Music"))) return Music;
        return Folder;
    }
}
