using System.Text.Json;

namespace LazyCat.Core;

public sealed record WindowSettings(double Width = 1100, double Height = 800, int? X = null, int? Y = null,
    bool TreeVisible = true, bool PropertiesVisible = true,
    double TreeWidth = 300, double PropertiesWidth = 260, bool Maximized = false, double PropertiesHeight = 320, int SidebarLayoutVersion = 0,
    bool SidebarFloating = false, bool PropertiesFloating = false, bool SidebarIconsOnly = false);

public sealed class WindowSettingsStore(string path)
{
    public static WindowSettingsStore ForCurrentUser() => new(Path.Combine(
        ProjectStorage.RoamingDirectory, "window.json"));

    public WindowSettings Load(WindowSettings? defaults = null)
    {
        try
        {
            var value = JsonSerializer.Deserialize<WindowSettings>(File.ReadAllText(path));
            return value is not null && Valid(value.Width) && Valid(value.Height)
                && Valid(value.TreeWidth) && Valid(value.PropertiesWidth) && Valid(value.PropertiesHeight) ? value : defaults ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        { return defaults ?? new(); }
    }

    private static bool Valid(double value) => double.IsFinite(value) && value > 0 && value <= 100_000;

    public void Save(WindowSettings value)
    {
        LocalJsonFile.Write(path,value);
    }
}
