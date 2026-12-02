using System.Text.Json;

namespace LazyCat.Core;

public sealed record PreviewCacheSettings(int ConcurrentLoads = 4, int CapacityMiB = 1024, string? CacheDirectory = null)
{
    public static readonly int[] LoadChoices = [2, 4, 6, 8];
    public static readonly int[] CapacityChoices = [256, 512, 1024, 2048];
    public PreviewCacheSettings Normalize() => new(
        LoadChoices.Contains(ConcurrentLoads) ? ConcurrentLoads : ConcurrentLoads switch { 1 => 2, 5 => 4, 10 or 15 or 16 or 20 or 30 or 50 => 8, _ => 4 },
        CapacityChoices.Contains(CapacityMiB) ? CapacityMiB : CapacityMiB == 128 ? 256 : 1024, NormalizeDirectory(CacheDirectory));
    private static string? NormalizeDirectory(string? path)
    {
        try { return string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ? null : Path.GetFullPath(path); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }
}

public sealed class PreviewCacheSettingsStore(string? path)
{
    private PreviewCacheSettings value = new();
    internal bool UsesFixedDirectory { get; private init; }
    public static PreviewCacheSettingsStore ForCurrentUser() => new(Path.Combine(
        ProjectStorage.RoamingDirectory, "preview-cache-settings.json"))
        { UsesFixedDirectory = ProjectStorage.PortableDirectory is not null };
    public PreviewCacheSettings Load()
    {
        try { return Normalize(path is null ? value : JsonSerializer.Deserialize<PreviewCacheSettings>(File.ReadAllText(path)) ?? new()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return new(); }
    }
    public void Save(PreviewCacheSettings settings)
    {
        settings = Normalize(settings);
        if (path is not null) LocalJsonFile.Write(path, settings);
        value = settings;
    }

    private PreviewCacheSettings Normalize(PreviewCacheSettings settings) =>
        (UsesFixedDirectory ? settings with { CacheDirectory = null } : settings).Normalize();
}
