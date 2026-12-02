namespace LazyCat.Core;

// Display preferences only; independent from source encoding, byte index and source files.
public sealed record TextAppearanceSettings(string Font = "系统默认", decimal Size = 18,
    decimal LetterSpacing = 0, decimal LineSpacing = 1.6m, string? Background = null, decimal PageMargin = 24,
    string? DarkBackground = null, bool Vertical = false, bool UseSourcePageLabels = false)
{
    public TextAppearanceSettings WithPageLayout(TextAppearanceSettings layout) => this with
    {
        PageMargin = layout.PageMargin,
        Vertical = layout.Vertical,
        UseSourcePageLabels = layout.UseSourcePageLabels
    };

    // Windows typography update; Mac keeps its existing defaults and range.
    public static decimal MinimumFontSize => OperatingSystem.IsWindows() ? 20 : 8;
    public const decimal MaximumFontSize = 72;
    public decimal Size { get; init; } = OperatingSystem.IsWindows()
        ? Math.Clamp(Size, MinimumFontSize, MaximumFontSize) : Size;
    // TXT reserves this existing default margin for a small footer line and clearance.
    public const decimal MinimumTextPageMargin = ReadingPageChrome.MinimumMargin;
}
