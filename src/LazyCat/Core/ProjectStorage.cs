namespace LazyCat.Core;

internal static class ProjectStorage
{
    internal static string? PortableDirectory { get; } = OperatingSystem.IsWindows()
        ? FindPortableRoot(AppContext.BaseDirectory) : null;
    // macOS uses the same user profile from the source launcher and the app bundle.
    internal static string? DirectoryPath { get; } = OperatingSystem.IsWindows() && PortableDirectory is null
        ? FindRoot(AppContext.BaseDirectory) : null;
    internal static string RoamingDirectory { get; } = PortableDirectory is { } root
        ? Path.Combine(root, "settings")
        : ResolveUserDirectory(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
    internal static string LocalDirectory { get; } = ResolveUserDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    internal static string? PortableCacheDirectory { get; } = PortableDirectory is { } portable
        ? Path.Combine(portable, "cache") : null;

    internal static string TemporaryDirectory => PortableCacheDirectory is { } cache
        ? Directory.CreateDirectory(Path.Combine(cache, "temp")).FullName : Path.GetTempPath();

    internal static DirectoryInfo CreateTemporaryDirectory(string prefix) => PortableDirectory is null
        ? Directory.CreateTempSubdirectory(prefix)
        : Directory.CreateDirectory(Path.Combine(TemporaryDirectory, prefix + Guid.NewGuid().ToString("N")));

    internal static string? FindPortableRoot(string applicationDirectory)
    {
        var app = new DirectoryInfo(applicationDirectory);
        return app.Name.Equals("App", StringComparison.OrdinalIgnoreCase)
            && app.Parent is { } root && File.Exists(Path.Combine(root.FullName, "LazyCat.portable"))
            ? root.FullName : null;
    }

    internal static string ResolveUserDirectory(string parent)
    {
        var current = Path.Combine(parent, "LazyCat");
        var legacy = Path.Combine(parent, "Book");
        return Directory.Exists(legacy) && !Directory.Exists(current) ? legacy : current;
    }

    internal static string? FindRoot(string applicationDirectory)
    {
        // Use the running build's project, regardless of the launch directory.
        for (DirectoryInfo? directory = new(applicationDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "LazyCat.sln"))
                && File.Exists(Path.Combine(directory.FullName, "src", "LazyCat", "LazyCat.csproj")))
                return directory.FullName;
        return null;
    }
}
