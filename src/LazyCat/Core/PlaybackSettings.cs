using System.Text.Json;

namespace LazyCat.Core;

public sealed class PlaybackSettingsStore(string path)
{
    public static PlaybackSettingsStore ForCurrentUser() => new(Path.Combine(
        ProjectStorage.RoamingDirectory, "playback.json"));

    public int Load()
    {
        try
        {
            var seconds = JsonSerializer.Deserialize<int>(File.ReadAllText(path));
            return seconds is 1 or 3 or 5 ? seconds : 3;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        { return 3; }
    }

    public void Save(int seconds)
    {
        if (seconds is not (1 or 3 or 5)) throw new ArgumentOutOfRangeException(nameof(seconds));
        LocalJsonFile.Write(path,seconds);
    }
}
