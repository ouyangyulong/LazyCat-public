namespace LazyCat.Services;

public sealed partial class EpubDocument
{
    public IReadOnlyList<EpubChapter> Landmarks {get;private set;}=[];
    public IReadOnlyList<EpubChapter> PageList {get;private set;}=[];
    public IReadOnlyList<EpubChapter> Navigation {get;private set;}=[];
    private Dictionary<string,string> sourcePageLabels=new(StringComparer.Ordinal);
    private Dictionary<int,EpubChapter[]> sourcePagesByChapter=[];
    public IReadOnlyList<EpubChapter> SourcePagesAt(int chapter)=>sourcePagesByChapter.GetValueOrDefault(chapter,[]);
    private long NavigationBytes=>NavigationNodes(Navigation).Sum(n=>256L+(n.Title.Length+n.Target.Length+(n.SourcePageLabel?.Length??0))*4L);
    private void SetNavigation(EpubChapter[] landmarks,EpubChapter[] pages)
    {
        Landmarks=landmarks;PageList=pages;
        sourcePageLabels=pages.Where(p=>p.Target.Length>0&&p.SourcePageLabel is not null)
            .DistinctBy(p=>TargetKey(p.Target)).ToDictionary(p=>TargetKey(p.Target),p=>p.SourcePageLabel!,StringComparer.Ordinal);
        sourcePagesByChapter=pages.Where(p=>IndexOf(p.Target)>=0).GroupBy(p=>IndexOf(p.Target)).ToDictionary(g=>g.Key,g=>g.ToArray());
        var navigation=new List<EpubChapter>(Chapters);
        // Keep publication landmarks for internal semantics without duplicating them in the contents panel.
        if(pages.Length>0)navigation.Add(new("原书页码","",pages));
        Navigation=navigation.ToArray();
    }
    public static IEnumerable<EpubChapter> NavigationNodes(IEnumerable<EpubChapter> nodes)
    {foreach(var node in nodes){yield return node;foreach(var child in NavigationNodes(node.Children))yield return child;}}
    // Only authored labels are used. Chapter titles and numeric sequences are never guessed.
    public string? ExactSourcePageLabel(string target)=>sourcePageLabels.GetValueOrDefault(TargetKey(target));
    private static string TargetKey(string target)
    {
        var hash=target.IndexOf('#');return hash<0?target:target[..hash]+"#"+Uri.UnescapeDataString(target[(hash+1)..]);
    }
}
