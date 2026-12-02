using System.Text.Json;

namespace LazyCat.Core;

public enum ReadingMode { Paginated, Unpaginated }
public enum PageTurnStyle { Paper, Direct, ContinuousScroll, HorizontalScroll }

public readonly record struct ReadingPreferences(ReadingMode Mode = ReadingMode.Paginated, PageTurnStyle Style = PageTurnStyle.Paper, bool? HorizontalLeft = null)
{
    // A saved null from the former automatic option uses the rightward default.
    internal bool TurnsLeft => HorizontalLeft == true;
    internal bool FixedPagesScroll => Style is PageTurnStyle.ContinuousScroll or PageTurnStyle.HorizontalScroll;
    internal bool ScrollHorizontally => Style == PageTurnStyle.HorizontalScroll;
    internal bool TextIsUnpaginated => Mode == ReadingMode.Unpaginated;
    internal bool TextPagesScroll => Mode == ReadingMode.Paginated && FixedPagesScroll;
}

public sealed class PageTurnStyleStore(string? path)
{
    private ReadingPreferences value;

    public static PageTurnStyleStore ForCurrentUser() => new(Path.Combine(
        ProjectStorage.RoamingDirectory, "page-turn.json"));

    public ReadingPreferences Load()
    {
        if (path is null) return value;

        var legacyStyle = PageTurnStyle.Paper;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                var saved = root.Deserialize<ReadingPreferences>();
                return new(Enum.IsDefined(saved.Mode) ? saved.Mode : ReadingMode.Paginated,
                    Enum.IsDefined(saved.Style) ? saved.Style : PageTurnStyle.Paper, saved.HorizontalLeft);
            }
            if (root.ValueKind == JsonValueKind.Number && root.TryGetInt32(out var code) && Enum.IsDefined((PageTurnStyle)code))
                legacyStyle = (PageTurnStyle)code;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }

        // The old switch activated both unpaginated text and scrolling fixed pages.
        try
        {
            if (JsonSerializer.Deserialize<bool>(File.ReadAllText(Path.ChangeExtension(path, "mode.json"))))
                return new(ReadingMode.Unpaginated, PageTurnStyle.ContinuousScroll);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        return new(ReadingMode.Paginated, legacyStyle);
    }

    public void Save(ReadingPreferences preferences, CancellationToken token)
    {
        if (!Enum.IsDefined(preferences.Mode) || !Enum.IsDefined(preferences.Style))
            throw new ArgumentOutOfRangeException(nameof(preferences));
        token.ThrowIfCancellationRequested();
        if (path is not null) LocalJsonFile.Write(path, preferences, token);
        value = preferences;
    }
}
