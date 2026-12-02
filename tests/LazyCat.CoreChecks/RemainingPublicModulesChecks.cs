using LazyCat.Core;

internal static class RemainingPublicModulesChecks
{
    private static void Check(bool ok,string message)
    {if(!ok)throw new Exception(message);Console.WriteLine("PASS: "+message);}
    private sealed record Position(long Byte,string Encoding);
    public static void Run()
    {
        var page=new ReadingNavigationNode<ReadingDestination>("  Chapter\n one ",new ReadingDestination.Page(4),[]);
        var link=new ReadingNavigationNode<ReadingDestination>("注释",new ReadingDestination.Resource("Text/note.xhtml#n1"),[]);
        var children=new List<ReadingNavigationNode<ReadingDestination>>{page,link};
        var group=new ReadingNavigationNode<ReadingDestination>("Part",null,children);children.Clear();
        Check(group.Target is null&&group.Children.Count==2&&page.Title=="Chapter one","Common contents trees keep non-clickable groups, normalized titles and owned child lists");
        Check(page.Target is ReadingDestination.Page{Index:4}&&link.Target is ReadingDestination.Resource{Path:"Text/note.xhtml#n1"},"Page destinations and chapter anchors remain distinct in one navigation tree");
        page.IsExpanded=false;Check(!page.IsExpanded&&link.IsExpanded,"Contents expansion state belongs to each node independently");
        var history=new ReadingHistory<string>(3);history.Append("a");history.Append("b");history.Append("c");
        history.Select(1);history[1]="b-restored";
        Check(history.CanBack&&history.CanForward&&history.Index==1,"History restores an existing entry without changing direction capabilities");
        history.Append("d");Check(history.SequenceEqual(new[]{"a","b-restored","d"})&&!history.CanForward,"A new destination after Back discards only the obsolete forward branch");
        history.Append("e");Check(history.SequenceEqual(new[]{"b-restored","d","e"})&&history.Index==2,"Bounded history evicts the oldest entry while retaining the current destination");
        history.RemoveAt(0);Check(history.Index==1&&history[history.Index]=="e","Deleting or moving unavailable history entries keeps the selected destination aligned");
        history.RemoveAt(1);Check(history.Index==0&&history[0]=="d","Removing the current history entry falls back to its predecessor");
        var index=history.Index;try{history.Select(9);}catch(ArgumentOutOfRangeException){}
        Check(history.Index==index,"An invalid history selection cannot corrupt the current cursor");
        history.Clear();Check(history.Index==-1&&!history.CanBack&&!history.CanForward,"Clearing a session releases both history and navigation capabilities");
        var version=new SourceVersion(true,100,DateTime.UnixEpoch);var cache=new ReadingPositionHistory<Position>(2,StringComparer.OrdinalIgnoreCase);
        cache.Remember("a",version,new(17,"gb18030"));cache.Remember("b",version,new(20,"utf-8"));
        Check(cache.TryRestore("A",version,out var saved)&&saved==new Position(17,"gb18030"),"Session positions preserve format-specific anchors and caller path comparison");
        cache.Remember("a",version,new(19,"gb18030"));cache.Remember("c",version,new(30,"utf-8"));
        Check(!cache.TryRestore("b",version,out _)&&cache.Count==2,"Remembering a position refreshes bounded storage without retaining old entries indefinitely");
        cache.RewriteKeys(key=>key=="a"?"moved":null);
        Check(cache.Count==1&&cache.TryRestore("moved",version,out saved)&&saved?.Byte==19,"Moved session sources keep their typed position and deleted sources are removed");
        Check(!cache.TryRestore("moved",version with{Length=101},out _)&&cache.Count==0,"Changed sources invalidate stored positions before restore");
        cache.Remember("missing",default,new(1,"utf-8"));Check(cache.Count==0,"Missing sources cannot create restorable session positions");
        cache.Remember("a",version,new(1,"utf-8"));cache.Remember("b",version,new(2,"utf-8"));cache.RewriteKeys(_=>"same");
        Check(cache.Count==1&&cache.TryRestore("same",version,out saved)&&saved?.Byte==2,"Path-rewrite collisions retain the most recently remembered source position");
        foreach(var wide in new[]{false,true})
        foreach(var size in new[]{(1200d,900d),(900d,1200d)})
        {
            var area=new ReadingViewportGeometry(size.Item1,size.Item2,2).Inset(16,16);
            var paper=area.FitPaper(new(210,297),wide,12);
            var expected=ReadingZoom.Calculate(ReadingZoomMode.FitWindow,new(210,297),wide?new(210,297):default,size.Item1-16,size.Item2-16,gap:wide?12:0);
            Check(Math.Abs(paper.Height-expected.Height)<.001&&Math.Abs(paper.Width-(expected.TotalWidth+(wide?12:0)))<.001,
                "Shared viewport preserves fitted A4 geometry and spread gap, wide="+wide+" size="+size);
        }
        var snapped=new ReadingViewportGeometry(1200,900).Inset(16,16).FitPaper(new(210,297),true,8,snap:true);
        Check(snapped.LeafWidth==Math.Floor(snapped.LeafWidth)&&snapped.Width==2*snapped.LeafWidth+8,"Native portrait leaves share an integer viewport and exact spread gap");
        var invalid=new ReadingViewportGeometry(double.NaN,-3,-2).Inset(100,100);
        Check(invalid.LogicalWidth==1&&invalid.LogicalHeight==1&&invalid.Scale==1,"Invalid and undersized reading areas cannot produce negative geometry or invalid DPI");
        Check(new ReadingViewportGeometry(100,200,2).PixelWidth==256&&new ReadingViewportGeometry(100,200,2).PixelHeight==448
            &&ReadingViewportGeometry.BucketPixels(double.PositiveInfinity)==8192&&ReadingViewportGeometry.BucketPixels(double.NaN)==64,
            "Decode dimensions use shared DPI buckets with finite bounds before allocation");
        using var loading=new ReadingLoadState();var source=true;var callbacks=0;
        var old=loading.Begin(isCurrent:()=>source,message:"loading old");var latest=loading.Begin(isCurrent:()=>source,message:"loading new");
        Check(!loading.Failed(old,"late error",true,()=>callbacks++)&&loading.Status.Message=="loading new","An old producer's failure cannot replace current loading status");
        loading.Complete(old);Check(loading.CanPublish(latest),"Completing an old activity cannot cancel the new load or its source validation");
        Check(loading.Failed(latest,"budget denied",true,()=>callbacks++)&&loading.Status is{Phase:ReadingLoadPhase.Failed,CanRetry:true}&&callbacks==1,
            "Current failures publish their message and retry capability once through the common guard");
        loading.Complete(latest);Check(loading.Status.Phase==ReadingLoadPhase.Failed,"Releasing a completed load preserves its terminal failure state");
        var retry=loading.Begin(isCurrent:()=>source);loading.Ready(retry,"ready",()=>callbacks++);loading.Complete(retry);
        Check(loading.Status is{Phase:ReadingLoadPhase.Ready,CanRetry:false}&&callbacks==2,"A successful retry clears obsolete failure and retry state");
        var changed=loading.Begin(isCurrent:()=>source);source=false;
        Check(!loading.Ready(changed,publish:()=>callbacks++)&&!loading.Failed(changed,"wrong source",true),"Source replacement rejects both late ready and error publications");
        loading.Complete(changed);Check(loading.Status.Phase==ReadingLoadPhase.Cancelled&&callbacks==2,"Abandoned preparation completes silently without a stale failure notification");
        source=true;using var cancel=new CancellationTokenSource();var closed=loading.Begin(cancel.Token,()=>source);cancel.Cancel();
        Check(!loading.Failed(closed,"cancelled",true,()=>callbacks++),"Cancellation is never published as a retryable error");
        loading.Cancel();Check(loading.Status.Phase==ReadingLoadPhase.Cancelled&&!loading.CanPublish(closed),"Closing an active reading activity invalidates its terminal publication");
    }
}
