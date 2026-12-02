using System.Text.Json;

namespace LazyCat.Core;

public sealed record TextEncodingChoice(string Id, string Label);

public static class TextEncodingSettings
{
    public static IReadOnlyList<TextEncodingChoice> Choices { get; } = new TextEncodingChoice[]
    {
        new("auto", "自动"), new("utf-8", "UTF-8"), new("gb18030", "GB18030"), new("gbk", "GBK"),
        new("utf-16", "UTF-16 LE"), new("unicodeFFFE", "UTF-16 BE"), new("utf-32", "UTF-32 LE"), new("utf-32BE", "UTF-32 BE"),
        new("big5", "Big5"), new("shift_jis", "Shift-JIS"), new("windows-1252", "Windows-1252")
    };
    public static string Normalize(string? choice) => Choices.FirstOrDefault(item => item.Id == choice)?.Id ?? "auto";
}

// Decoding is independent from typography and is never written to the source book.
public sealed class TextEncodingSettingsStore(string? path)
{
    private string value = "auto";
    public static TextEncodingSettingsStore ForCurrentUser() => new(Path.Combine(
        ProjectStorage.RoamingDirectory, "txt-encoding.json"));
    public string Load()
    {
        try { return TextEncodingSettings.Normalize(path is null ? value : JsonSerializer.Deserialize<string>(File.ReadAllText(path))); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return "auto"; }
    }
    public void Save(string choice)
    {
        choice = TextEncodingSettings.Normalize(choice);
        if (path is not null) LocalJsonFile.Write(path, choice);
        value = choice;
    }
}
