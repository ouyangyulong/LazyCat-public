using System.Text.Json;

namespace LazyCat.Core;

// Keep the legacy Medium value for JSON compatibility; the UI exposes Small/Large only.
public enum ThumbnailSize { Small = 0, Medium = 1, Large = 2, Custom = 3 }

public sealed record ThumbnailDimensions(int Width = 190, int Height = 190)
{
    public const int Minimum = 150;
    public const int Maximum = 500;
    public bool IsValid => Width is >= Minimum and <= Maximum && Height is >= Minimum and <= Maximum;
}

public static class ThumbnailSizes
{
    public static int Side(ThumbnailSize size) => size switch
    {
        ThumbnailSize.Large => 256,
        _ => 190
    };
    public static ThumbnailSize Normalize(ThumbnailSize size) => size == ThumbnailSize.Medium ? ThumbnailSize.Small : size;
}

public sealed class ThumbnailSettingsStore(string path)
{
    public static ThumbnailSettingsStore ForCurrentUser() => new(Path.Combine(
        ProjectStorage.RoamingDirectory, "thumbnail-settings.json"));

    public ThumbnailSize Load()
    {
        try
        {
            var value = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));
            return value is not null && Enum.IsDefined(value.Size) ? ThumbnailSizes.Normalize(value.Size) : ThumbnailSize.Small;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        { return ThumbnailSize.Small; }
    }

    public void Save(ThumbnailSize size)
    {
        if (!Enum.IsDefined(size) || size == ThumbnailSize.Custom) throw new ArgumentOutOfRangeException(nameof(size));
        LocalJsonFile.Write(path,new Settings(ThumbnailSizes.Normalize(size)));
    }

    public ThumbnailDimensions LoadDimensions()
    {
        try
        {
            var value = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));
            if (value?.Size == ThumbnailSize.Custom && value.Width is >= 64 and <= 512 && value.Height is >= 64 and <= 512)
                return new(Math.Clamp(value.Width.Value, ThumbnailDimensions.Minimum, ThumbnailDimensions.Maximum),
                    Math.Clamp(value.Height.Value, ThumbnailDimensions.Minimum, ThumbnailDimensions.Maximum));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        var side = ThumbnailSizes.Side(Load());
        return new(side, side);
    }
    public void SaveDimensions(ThumbnailDimensions dimensions)
    {
        if (!dimensions.IsValid) throw new ArgumentOutOfRangeException(nameof(dimensions));
        LocalJsonFile.Write(path, new Settings(ThumbnailSize.Custom, dimensions.Width, dimensions.Height));
    }
    private sealed record Settings(ThumbnailSize Size, int? Width = null, int? Height = null);
}
