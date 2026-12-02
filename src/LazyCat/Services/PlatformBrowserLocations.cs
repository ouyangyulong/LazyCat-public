using System.Runtime.Versioning;
using System.Security.Principal;
using LazyCat.Core;
using Microsoft.Win32;

namespace LazyCat.Services;

public sealed record BrowserLocation(string Name, string Path, string Section = "");

public static class PlatformBrowserLocations
{
    internal const string ExternalSection = "外接磁盘";
    internal const string MountedSection = "网盘与虚拟盘";

    public static IReadOnlyList<BrowserLocation> GetLocations()
    {
        if (OperatingSystem.IsWindows()) return WindowsLocations();
        if (!OperatingSystem.IsMacOS())
            return DriveInfo.GetDrives().Where(d => d.IsReady)
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Select(d => new BrowserLocation(d.Name, d.RootDirectory.FullName)).ToArray();

        // Resolve the current process account every time; never persist another machine/account's sidebar.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return BuildMacLocations(MacFinderSidebar.Read(), home, MacFileSystem.GetBrowsableVolumes());
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<BrowserLocation> WindowsLocations()
    {
        var physical = new List<BrowserLocation>();
        var external = new List<BrowserLocation>();
        var mounted = new List<BrowserLocation>();
        foreach (var drive in DriveInfo.GetDrives().OrderBy(drive => drive.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (WindowsVolumes.IsMounted(drive))
            {
                // Listing a mapped letter must not reconnect it or wait for a remote volume.
                mounted.Add(new(drive.Name, drive.Name, MountedSection));
            }
            else if (drive.DriveType is DriveType.Fixed or DriveType.Removable && drive.IsReady)
            {
                if (WindowsVolumes.IsExternal(drive)) external.Add(new(drive.Name, drive.Name, ExternalSection));
                else physical.Add(new(drive.Name, drive.Name));
            }
        }
        var seen = physical.Concat(external).Concat(mounted).Select(item => item.Path).ToHashSet(FileOrdering.PathComparer);
        mounted.AddRange(WindowsSyncRoots().Where(seen.Add).OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => new BrowserLocation(Path.GetFileName(path), path, MountedSection)));
        return [.. physical, .. external, .. mounted];
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> WindowsSyncRoots()
    {
        const string registration = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager";
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is not { } user) return [];
        var roots = new List<string>();
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            try
            {
                using var directory = hive.OpenSubKey(registration);
                if (directory is null) continue;
                foreach (var provider in directory.GetSubKeyNames())
                {
                    using var accounts = directory.OpenSubKey(provider + @"\UserSyncRoots");
                    if (accounts?.GetValue(user.Value) is not string folder || !Path.IsPathFullyQualified(folder)) continue;
                    var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                    // Cloud Files confirms the directory is still registered and accessible.
                    if (Directory.Exists(path) && FileAvailability.IsInWindowsSyncRoot(path)) roots.Add(path);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
            { System.Diagnostics.Trace.WriteLine("Sync-root enumeration: " + error.Message); }
        }
        return roots;
    }

    // Kept separate from native enumeration so filtering, ordering and fallback are verifiable.
    public static IReadOnlyList<BrowserLocation> BuildMacLocations(FinderSidebarSnapshot? sidebar, string home,
        IReadOnlyList<(string Path, string Name)> volumes)
    {
        var result = new List<BrowserLocation>();
        var seen = new HashSet<string>(FileOrdering.PathComparer);
        void Add(string name, string? path, string section)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return;
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!Directory.Exists(path) || IsExcluded(path) || MacFileSystem.FindPackageAncestor(path) is not null
                || !seen.Add(path)) return;
            result.Add(new(name, path, section));
        }
        if (sidebar is not null)
        {
            foreach (var item in sidebar.Favorites) Add(item.Name, item.Path, "个人收藏");
            foreach (var item in sidebar.Locations.OrderBy(item => IsICloud(item) ? 0 : 1))
            {
                // Finder's virtual iCloud item has no file URL; map only this known item.
                var iCloud = IsICloud(item);
                Add(iCloud ? "iCloud 云盘" : item.Name,
                    iCloud ? Path.Combine(home, "Library", "Mobile Documents", "com~apple~CloudDocs") : item.Path,
                    item.Path?.StartsWith("/Volumes/", StringComparison.Ordinal) == true ? "已连接磁盘" : "位置");
            }
        }
        else
        {
            // A compatibility failure must still leave an understandable, usable sidebar.
            Add("桌面", Path.Combine(home, "Desktop"), "个人收藏");
            Add("文稿", Path.Combine(home, "Documents"), "个人收藏");
            Add("下载", Path.Combine(home, "Downloads"), "个人收藏");
            Add("iCloud 云盘", Path.Combine(home, "Library", "Mobile Documents", "com~apple~CloudDocs"), "位置");
            var cloud = Path.Combine(home, "Library", "CloudStorage");
            try
            {
                if (Directory.Exists(cloud))
                    foreach (var folder in Directory.EnumerateDirectories(cloud).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                        if (FileOrdering.IsVisible(new DirectoryInfo(folder))) Add(Path.GetFileName(folder), folder, "位置");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Add(Path.GetFileName(home), home, "位置");
        }
        foreach (var volume in volumes)
            // Startup disk follows the user's Finder list; connected disks remain discoverable.
            if (volume.Path != "/") Add(volume.Name, volume.Path, "已连接磁盘");
        return result.OrderBy(item => item.Section switch { "个人收藏" => 0, "位置" => 1, _ => 2 }).ToArray();
    }

    private static bool IsICloud(FinderSidebarItem item) => item.Path is null
        && item.Name is "iCloud" or "iCloud Drive" or "iCloud云盘" or "iCloud 云盘";

    private static bool IsExcluded(string path) => path == "/Network" || path == "/.Trashes"
        || path.Split(Path.DirectorySeparatorChar).Any(part => part is ".Trash" or ".Trashes")
        || path.EndsWith("/AirDrop.app", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/System/Library/CoreServices/Finder.app/Contents/", StringComparison.Ordinal);

    public static bool ContainsPath(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative == "." || (!Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }
}
