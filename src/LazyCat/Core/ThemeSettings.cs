using System.Text.Json;

namespace LazyCat.Core;

public enum AppearanceMode { System, Light, Dark }

public sealed class ThemeSettingsStore(string path)
{
    public static ThemeSettingsStore ForCurrentUser() => new(Path.Combine(
        ProjectStorage.RoamingDirectory, "appearance.json"));

    public AppearanceMode Load()
    {
        try
        {
            var mode = JsonSerializer.Deserialize<AppearanceMode>(File.ReadAllText(path));
            // The legacy System value remains readable, but no longer enables OS following.
            return mode == AppearanceMode.Dark ? AppearanceMode.Dark : AppearanceMode.Light;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        { return AppearanceMode.Light; }
    }

    public void Save(AppearanceMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        LocalJsonFile.Write(path,mode);
    }
}
