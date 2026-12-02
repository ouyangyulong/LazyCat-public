using System.Text.Json;

namespace LazyCat.Core;

public sealed class SortSettingsStore(string path)
{
    public static SortSettingsStore ForCurrentUser() => new(Path.Combine(
        ProjectStorage.RoamingDirectory, "sort-settings.json"));
    public bool LoadMixDirectories()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))?.MixDirectories ?? false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return false; }
    }
    public void SaveMixDirectories(bool value)
    {
        LocalJsonFile.Write(path,new Settings(value));
    }
    private sealed record Settings(bool MixDirectories);
}
