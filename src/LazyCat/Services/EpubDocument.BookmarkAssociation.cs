using LazyCat.Core;

namespace LazyCat.Services;

public sealed partial class EpubDocument
{
    internal async Task<bool> VerifyBookmarkPositionsAsync(IEnumerable<EpubReadingPosition> positions, CancellationToken token)
    {
        if (Identifier.Length == 0) return false;
        var targets = new List<(string Chapter, EpubCfi.Location Location, EpubReadingPosition Position)>();
        var hasLongContext = false;
        foreach (var position in positions)
        {
            token.ThrowIfCancellationRequested();
            if (position.PublicationId != Identifier
                || (position.PackagePath is null ? !IsDefaultPackage : position.PackagePath != PackagePath)
                || position.Cfi is not { } cfi || ResolveCfi(cfi) is not { } target || target.Chapter != position.ChapterPath)
                return false;
            targets.Add((target.Chapter, target.Location, position));
            hasLongContext |= Normalize((position.Before ?? "") + (position.After ?? "")).Trim().Length >= 24;
        }
        if (!hasLongContext) return false;

        foreach (var chapter in targets.GroupBy(target => target.Chapter))
        {
            using var input = await ReadWebResourceAsync(chapter.Key, token).ConfigureAwait(false);
            using var budget = ResourceBudget.Shared.Reserve("epub-bookmark-association", checked(input.Value.Length * 24L + 32768));
            using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Document, token).ConfigureAwait(false);
            var verified = await Task.Run(() =>
            {
                var xml = ParseWebXml(input.Value, recoverDisplay: true);
                return chapter.All(target =>
                {
                    token.ThrowIfCancellationRequested();
                    return EpubCfi.MatchesSource(xml, target.Location, target.Position.Before, target.Position.After);
                });
            }, token).ConfigureAwait(false);
            if (!verified) return false;
        }
        return true;
    }
}
