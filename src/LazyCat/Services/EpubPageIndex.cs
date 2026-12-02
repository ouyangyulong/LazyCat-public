using LazyCat.Core;

namespace LazyCat.Services;

// Chapter page counts for one source and layout. No rendered pages are retained.
public sealed class EpubPageIndex : IDisposable
{
    private readonly int[] counts,prefix;
    private readonly Dictionary<string,(int Chapter,int Page)> targets;
    private readonly Dictionary<string,string> sourceLabels;
    public string? SourceLabelForTarget(string target)=>sourceLabels.GetValueOrDefault(target);
    public int Revision {get;private set;}
    public int? PageForTarget(string target)=>targets.TryGetValue(target,out var p)?PageAt(p.Chapter,p.Page)+1:null;
    public bool TargetIsOnPage(string target, int chapter, int page) =>
        targets.TryGetValue(target, out var position) && position == (chapter, page);
    private readonly ResourceBudget.Reservation budget;
    private long reservedBytes;
    public bool HasTarget(string key)=>targets.ContainsKey(key);
    public void SetTarget(string key,int chapter,int page,string? sourceLabel=null)
    {
        var oldLabel=sourceLabels.GetValueOrDefault(key);
        if(targets.TryGetValue(key,out var old)&&old==(chapter,page)&&oldLabel==sourceLabel)return;
        var next=checked(reservedBytes+(!targets.ContainsKey(key)?128L+key.Length*2L:0)+LabelBytes(sourceLabel)-LabelBytes(oldLabel));
        budget.Resize(next);reservedBytes=next;
        if(sourceLabel is null)sourceLabels.Remove(key);else sourceLabels[key]=sourceLabel;
        targets[key]=(chapter,page);Revision++;
    }
    public void RemoveChapterReferences(int chapter)
    {foreach(var key in targets.Where(p=>p.Value.Chapter==chapter).Select(p=>p.Key).ToArray())RemoveTarget(key);}
    public void RemoveTarget(string key)
    {
        if(!targets.Remove(key))return;
        reservedBytes-=128L+key.Length*2L+LabelBytes(sourceLabels.GetValueOrDefault(key));sourceLabels.Remove(key);budget.Resize(reservedBytes);Revision++;
    }
    private static long LabelBytes(string? label)=>label is null?0:64L+label.Length*2L;
    public EpubPageIndex(int[] chapters,Dictionary<string,(int Chapter,int Page)>? references=null,IReadOnlyDictionary<string,string>? labels=null)
    {
        reservedBytes=checked(128L+chapters.Length*8L+(references?.Sum(p=>128L+p.Key.Length*2L)??0)+(labels?.Sum(p=>LabelBytes(p.Value))??0));
        budget=ResourceBudget.Shared.Reserve("epub-page-index",reservedBytes);
        try{targets=references??new(StringComparer.Ordinal);sourceLabels=labels is null?new(StringComparer.Ordinal):new(labels,StringComparer.Ordinal);counts=(int[])chapters.Clone();prefix=new int[counts.Length+1];Rebuild();}
        catch{budget.Dispose();throw;}
    }
    public int Count=>prefix[^1];
    public int ChapterCount(int chapter)=>counts[chapter];
    public int PageAt(int chapter,int page)=>prefix[chapter]+Math.Clamp(page,0,counts[chapter]-1);
    public (int Chapter,int Page) Locate(int page)
    {
        page=Math.Clamp(page,0,Count-1);var lo=0;var hi=counts.Length;
        while(lo+1<hi){var mid=(lo+hi)/2;if(prefix[mid]<=page)lo=mid;else hi=mid;}
        return(lo,page-prefix[lo]);
    }
    public void Update(int chapter,int count){if(counts[chapter]!=count){counts[chapter]=Math.Max(1,count);Rebuild();}}
    private void Rebuild(){Revision++;for(var i=0;i<counts.Length;i++){if(counts[i]<1)throw new InvalidDataException("章节页码无效。");prefix[i+1]=checked(prefix[i]+counts[i]);}}
    public void Dispose()=>budget.Dispose();
}
