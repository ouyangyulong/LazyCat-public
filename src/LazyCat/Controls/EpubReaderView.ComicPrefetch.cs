using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private readonly LatestWorkQueue comicPrefetchWork = new();
    private string[] comicPrefetchPlan = [];
    private int bookPrefetchDirection = 1;

    private void ScheduleBookPrefetch(int direction = 0)
    {
        if (Scrolls || !ready || sourceInvalid || Document is not { } document || server is not { } currentServer) return;
        if (direction != 0) bookPrefetchDirection = Math.Sign(direction);
        if (document.PresentationAt(ChapterIndex).Layout != EpubLayout.PrePaginated)
        {
            if (fixedTurnLayout is not null || comicPrefetchPlan.Length > 0) ClearBookPrefetch();
            ScheduleFlowTurnFrames(currentServer, bookPrefetchDirection);
            return;
        }
        if (flowTurnLayout is not null) ClearFlowTurnFrames();
        var first = ChapterIndex;
        var last = secondLeaf?.Chapter ?? first;
        var indices = Wide
            ? ReadingPrefetchWindow.SelectSpreads(document.Spine.Count, new(first,last-first+1), NeighborGroup, bookPrefetchDirection)
            : ReadingPrefetchWindow.Select(document.Spine.Count, first, last, bookPrefetchDirection);
        var plan = indices.Skip(last - first + 1)
            .Where(IsFixedPage)
            .Select(chapter => document.Spine[chapter]).ToArray();
        ScheduleFixedTurnFrames(currentServer,indices.Where(IsFixedPage).ToArray(),last-first+1);

        bool IsFixedPage(int chapter) => chapter >= 0 && chapter < document.Spine.Count
            && document.PresentationAt(chapter).Layout == EpubLayout.PrePaginated;

        ReadingGroup NeighborGroup(int chapter)
        {
            if (!IsFixedPage(chapter)) return new(chapter,1);
            if (chapter < first && IsFixedPage(chapter-1) && CanPair(new(chapter-1,0),new(chapter,0)))
                return new(chapter-1,2);
            if (chapter > last && IsFixedPage(chapter+1) && CanPair(new(chapter,0),new(chapter+1,0)))
                return new(chapter,2);
            return new(chapter,1);
        }
        if (comicPrefetchPlan.SequenceEqual(plan, StringComparer.Ordinal)) return;
        comicPrefetchPlan = plan;
        _ = comicPrefetchWork.Replace(token => Task.Run(() => currentServer.ComicPrefetch.WarmAsync(plan, token), token));
    }

    private void ClearBookPrefetch()
    {
        ClearFixedTurnFrames();
        ClearFlowTurnFrames();
        comicPrefetchWork.Cancel();
        comicPrefetchPlan = [];
        bookPrefetchDirection = 1;
        server?.ComicPrefetch.Clear();
    }
}
