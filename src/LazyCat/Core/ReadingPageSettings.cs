namespace LazyCat.Core;

public enum ReadingSettingsKind { Defaults, FlowingText, FixedBook, FixedPages, Unavailable }

public readonly record struct ReadingPageSettings(ReadingSettingsKind Kind, bool SourcePageLabels = false)
{
    public bool CanTurnPages => Kind != ReadingSettingsKind.Unavailable;
    public bool CanReflow => Kind is ReadingSettingsKind.Defaults or ReadingSettingsKind.FlowingText;

    public ReadingPreferences Resolve(ReadingPreferences preferences, bool vertical)
    {
        if (!CanReflow) preferences = preferences with { Mode = ReadingMode.Paginated };
        if (preferences.TextIsUnpaginated)
            return new(ReadingMode.Unpaginated, PageTurnStyle.ContinuousScroll, preferences.TurnsLeft);

        if (CanReflow && vertical && preferences.Style == PageTurnStyle.ContinuousScroll)
            preferences = preferences with { Style = PageTurnStyle.HorizontalScroll };

        return preferences with { HorizontalLeft = preferences.TurnsLeft };
    }

    public bool LocksDirection(bool vertical) => CanReflow && vertical;
}
