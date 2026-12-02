using LazyCat.Core;

internal static class CoreReuseChecks
{
    private static void Check(bool ok,string text)
    { if(!ok)throw new Exception(text);Console.WriteLine("PASS: "+text); }
    public static async Task RunAsync(string fixture)
    {
        await CheckNavigationAndPublicationAsync();
        using var a=new LatestOperationScope();using var b=new LatestOperationScope();
        var old=a.Begin();var independent=b.Begin();var next=a.Begin();
        Check(!a.CanPublish(old)&&old.Token.IsCancellationRequested&&b.CanPublish(independent),"Replacing one activity leaves independent activities alive");
        a.Complete(old);Check(a.CanPublish(next),"Old operation cleanup cannot cancel replacement");
        using var parent=new CancellationTokenSource();var child=a.Begin(parent.Token);parent.Cancel();
        Check(!a.CanPublish(child)&&child.Token.IsCancellationRequested,"Parent closure prevents stale publication");
        var budget=new ResourceBudget(100);var released=0;var created=0;
        var lease=ResourceLease<object>.Create(()=>{created++;return new object();},_=>released++,"fixture",80,budget);
        Check(budget.Used==80&&created==1,"Resource creation reserves capacity before allocation");
        try{using var denied=ResourceLease<object>.Create(()=>{created++;return new object();},_=>{},"fixture",30,budget);throw new Exception("Expected denial");}
        catch(ResourceLimitException){}
        Check(created==1&&budget.Used==80,"Budget denial skips the resource factory");
        lease.Dispose();lease.Dispose();Check(released==1&&budget.Used==0,"Repeated resource release disposes allocation and reservation once");
        try{using var failed=ResourceLease<object>.Create(()=>throw new InvalidOperationException("fixture"),_=>{},"fixture",80,budget);}
        catch(InvalidOperationException){}
        Check(budget.Used==0,"Failed allocation returns its reservation");
        var badRelease=ResourceLease<object>.Create(()=>new object(),_=>throw new InvalidOperationException(),"fixture",80,budget);
        try{badRelease.Dispose();}catch(InvalidOperationException){}
        Check(budget.Used==0,"Release failure cannot strand the resource budget");
        var gate=new ResourceLoadGate(1);var first=await gate.EnterAsync();
        using var cancel=new CancellationTokenSource();var waiting=gate.EnterAsync(cancel.Token);
        Check(!waiting.IsCompleted,"Resource admission bounds buffers waiting for decode");
        cancel.Cancel();try{await waiting;throw new Exception("Expected cancellation");}catch(OperationCanceledException){}
        first.Dispose();first.Dispose();using var again=await gate.EnterAsync();
        Check(true,"Cancelled admission and repeated release leave the gate usable");
        var path=Path.Combine(fixture,"atomic.json");LocalJsonFile.Write(path,new[]{1,2});
        var original=File.ReadAllText(path);using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        try{LocalJsonFile.Write(path,new[]{3},cancelled.Token);}catch(OperationCanceledException){}
        Check(File.ReadAllText(path)==original,"Cancelled settings write preserves the old document");
        try{LocalJsonFile.Write(path,(Action)(()=>{}));}catch(NotSupportedException){}
        Check(File.ReadAllText(path)==original&&Directory.GetFiles(fixture,"atomic.json.*.tmp").Length==0,"Serialization failure preserves existing data and removes temporary output");
        var version=SourceVersion.Capture(path);
        File.WriteAllText(path,original+" ");
        Check(version.Exists&&SourceVersion.Capture(path)!=version,"Source version observations invalidate when file length changes");
        Check(SourceVersion.Capture(path+".missing")==default,"Missing sources have a consistent empty observation");
        var position=0;var focused=false;var closed=false;
        IReaderSession session=new ReaderSessionAdapter(()=>ContentLocation.Local(path),()=>ReaderCapabilities.PageNavigation,
            ReaderNavigationUnit.Chapter,()=>position>0,()=>position<2,d=>position+=d,
            ()=>position=0,()=>position=2,()=>focused=true,()=>closed=true);
        Check(session.NavigationUnit==ReaderNavigationUnit.Chapter&&!session.CanPrevious&&session.CanNext,"Session describes chapter navigation without forcing paper pages");
        session.Move(1);Check(session.CanPrevious&&session.CanNext,"Session capabilities query live adapter state");
        session.Last();session.Focus();Check(position==2&&!session.CanNext&&focused,"Shared commands route to the selected reader");
        session.First();session.Close();Check(position==0&&closed,"Session first and close use source-owned implementations");
        session.MoveFromPointer(1);Check(position==1,"Flowing reader pointer navigation defaults to the logical page command");
        IReaderSession physical=new ReaderSessionAdapter(()=>null,()=>ReaderCapabilities.PageNavigation,
            ReaderNavigationUnit.Page,()=>true,()=>true,d=>position+=d,()=>{},()=>{},()=>{},()=>{},d=>position-=d);
        physical.MoveFromPointer(1);Check(position==0,"Page readers can adapt physical mouse direction without duplicating gestures");
    }
    private static async Task CheckNavigationAndPublicationAsync()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var superseded=0;var order=new List<string>();
        var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var targets=new ReadingNavigationController(()=>superseded++,token=>ready.Task.WaitAsync(token));
        var first=targets.NavigateAsync(_=>{order.Add("obsolete");return Task.CompletedTask;});
        var latest=targets.NavigateAsync(_=>{order.Add("latest");return Task.CompletedTask;});
        Check(superseded==2&&!targets.WhenIdle.IsCompleted,"Explicit navigation invalidates old input immediately and exposes its preparation barrier");
        ready.SetResult(true);await Task.WhenAll(first,latest).WaitAsync(timeout.Token);
        Check(order.SequenceEqual(new[]{"latest"}),"Only the latest pending explicit target resolves after preparation");
        var started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var old=targets.NavigateAsync(async _=>{order.Add("old-start");started.SetResult(true);await release.Task;order.Add("old-end");});
        await started.Task.WaitAsync(timeout.Token);
        var newer=targets.NavigateAsync(_=>{order.Add("new-start");return Task.CompletedTask;});
        Check(!newer.IsCompleted&&!order.Contains("new-start"),"Navigation waits for a producer's actual return before starting another target");
        release.SetResult(true);await Task.WhenAll(old,newer).WaitAsync(timeout.Token);
        Check(order.TakeLast(3).SequenceEqual(new[]{"old-start","old-end","new-start"}),"Replacement navigation cannot overlap non-cancellable target mutations");
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();var ran=false;
        try{await targets.NavigateAsync(_=>{ran=true;return Task.CompletedTask;},cancelled.Token);}catch(OperationCanceledException){}
        Check(!ran,"A cancelled bookmark/restore request cannot resolve a target");
        var wait=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var closing=new ReadingNavigationController(()=>{},token=>wait.Task.WaitAsync(token));
        var pending=closing.NavigateAsync(_=>{ran=true;return Task.CompletedTask;});closing.Cancel();await pending.WaitAsync(timeout.Token);
        Check(!ran,"Closing the reader removes pending explicit navigation");
        object source=new();var layout=1;var expected=source;var shown=0;var released=0;
        using var lifetime=new CancellationTokenSource();
        var commit=new ReadingResultCommit(()=>ReferenceEquals(source,expected)&&layout==1,lifetime.Token);
        Check(commit.TryCommit(()=>shown=1)&&shown==1,"A current source/layout publishes its complete prepared state synchronously");
        layout=2;
        Check(!commit.TryCommit(new object(),_=>shown=2,_=>released++)&&shown==1&&released==1,"A changed layout rejects and releases prepared results without changing the display");
        layout=1;source=new object();
        Check(!commit.TryCommit(()=>shown=3)&&shown==1,"A result from an old book cannot overwrite a new source");
        source=expected;lifetime.Cancel();
        Check(!commit.TryCommit(()=>shown=4)&&shown==1,"Closing the owner rejects even a matching source and layout");
        var flags=new[]{false,false};var live=true;
        var atomic=new ReadingResultCommit(()=>live);
        atomic.TryCommit(()=>{flags[0]=true;flags[1]=true;});
        Check(flags.All(x=>x),"A display commit can replace both leaves and metadata in the same synchronous callback");
        live=false;Check(!atomic.TryCommit(()=>throw new Exception("Stale publish ran")),"Rejected display callbacks never execute");
    }

}
