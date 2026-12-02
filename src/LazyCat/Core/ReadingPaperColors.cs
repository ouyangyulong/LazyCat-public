namespace LazyCat.Core;

// Shared choices and preference rules; rendering remains format-specific.
public static class ReadingPaperColors
{
    public const string DarkDefault = "#202124";
    public const string DarkInk = "#E8E6E3";
    internal const string FindMatchBackground = "#FFD400";
    public static IReadOnlyList<(string Name,string? Value,string Preview)> Light { get; } =
        Array.AsReadOnly(new (string,string?,string)[]{("原色",null,"#FFFFFF"),("淡黄","#F5EBD8","#F5EBD8"),
            ("淡绿","#E4EDDF","#E4EDDF"),("淡灰","#E8E9ED","#E8E9ED")});
    public static IReadOnlyList<(string Name,string? Value,string Preview)> Dark { get; } =
        Array.AsReadOnly(new (string,string?,string)[]{("原色",null,DarkDefault),("深褐","#302820","#302820"),
            ("墨绿","#202D27","#202D27"),("蓝灰","#242D38","#242D38")});
    public static string? Normalize(string? value,bool dark) => (dark?Dark:Light)
        .FirstOrDefault(choice=>choice.Value is not null&&string.Equals(choice.Value,value,StringComparison.OrdinalIgnoreCase)).Value;
    public static string? Background(TextAppearanceSettings settings,bool dark) =>
        dark?Normalize(settings.DarkBackground,true)??DarkDefault:Normalize(settings.Background,false);
}
