using LazyCat.Core;

namespace LazyCat.Services;

// Native reader positions use a DOM child-index path and UTF-16 text-node offset.
// DomPath=null is a legacy paragraph position; native restore falls back to chapter start.
// Offset is the caret range top in the viewport divided by computed line height (or font size).
// BlockIndex remains only for legacy state compatibility; native positions are not paragraph-model offsets.
public sealed record EpubReadingPosition(string ChapterPath, int BlockIndex, int CharacterOffset, double Offset = 0, string? DomPath = null,
    string? Cfi=null,string? Before=null,string? After=null,string? PublicationId=null,string? PackagePath=null);
public sealed record EpubReadingState(EpubReadingPosition Position, TextAppearanceSettings Appearance,
    bool OverrideLineSpacing, bool OverrideLetterSpacing, long? SourceLength = null, DateTime? SourceModifiedUtc = null, bool Wide = false);
public readonly record struct EpubTextLocation(int BlockIndex, int CharacterOffset);
