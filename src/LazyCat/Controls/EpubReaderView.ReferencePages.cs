using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private readonly LatestWorkQueue referenceUpdates=new();
    private readonly HashSet<int> pendingReferenceChapters=[];
    private int referenceStateRevision;
    public bool ReferencePagesPending(string target)=>Document is { } doc&&pendingReferenceChapters.Contains(doc.IndexOf(target));
    private (EpubPageIndex Index,int Chapter,int Count,EpubReadingPosition? Anchor,int References)? lastReferenceMeasure;
    private void ScheduleReferenceRefresh()
    {
        if(bookPageIndex is not { } index||Document is not { } document||engine is null||!chapterSettled)return;
        var chapter=ChapterIndex;var web=engine.Value;var revision=generation;var key=pageCountKey;
        var identity=(index,chapter,PageCount,chapterAnchors.GetValueOrDefault(chapter),bookmarkReferencesRevision);
        if(lastReferenceMeasure==identity)return;lastReferenceMeasure=identity;
        if (!ScrollPages)
        {
            pendingReferenceChapters.Add(chapter);referenceStateRevision++;index.RemoveChapterReferences(chapter);ViewChanged?.Invoke();
        }
        var scrollPages=ScrollPages;
        _=referenceUpdates.Replace(async token=>
        {
            try
            {
                using var budget=ResourceBudget.Shared.Reserve("epub-reference-measure",ReferenceMeasureBytes(document));
                var requests=ReferenceRequests(document).Where(r=>r.Chapter==chapter).ToArray();
                var measured=await MeasureNavigationAsync(web,document,chapter,requests,token,scrollPages);
                var commit=new ReadingResultCommit(()=>ReferenceEquals(Document,document)&&ReferenceEquals(index,bookPageIndex)&&IsCurrent(web,document)&&revision==generation&&key==pageCountKey&&lastReferenceMeasure==identity,token);
                commit.TryCommit(()=>{if(scrollPages)index.RemoveChapterReferences(chapter);foreach(var item in measured)index.SetTarget(item.Key,chapter,item.Page,item.Label);ApplyTargetMeasurements(requests,measured.Select(m=>m.Key));pendingReferenceChapters.Remove(chapter);referenceStateRevision++;ViewChanged?.Invoke();});
            }
            catch(OperationCanceledException){}
            catch(Exception error){if(lastReferenceMeasure==identity)lastReferenceMeasure=null;System.Diagnostics.Trace.WriteLine("EPUB reference pages: "+error.Message);}
        });
    }
}
