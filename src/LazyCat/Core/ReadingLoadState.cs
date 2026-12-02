namespace LazyCat.Core;

public enum ReadingLoadPhase { Idle,Loading,Ready,Failed,Cancelled }
public readonly record struct ReadingLoadStatus(ReadingLoadPhase Phase,string Message="",bool CanRetry=false);

// One instance per independent activity. Reuses operation ownership and result
// validation; adapters retain their messages and UI, including silent cancellation.
public sealed class ReadingLoadState : IDisposable
{
    private readonly LatestOperationScope operations=new();
    private Func<bool>? applies;
    public ReadingLoadStatus Status {get;private set;}=new(ReadingLoadPhase.Idle);
    public LatestOperationScope.Operation Begin(CancellationToken token=default,Func<bool>? isCurrent=null,string message="")
    {
        var operation=operations.Begin(token);applies=isCurrent;
        Status=new(ReadingLoadPhase.Loading,message);return operation;
    }
    public bool IsCurrent(LatestOperationScope.Operation operation)=>operations.IsCurrent(operation);
    public bool CanPublish(LatestOperationScope.Operation operation)=>operations.CanPublish(operation)&&(applies?.Invoke()??true);
    public void ThrowIfNotCurrent(LatestOperationScope.Operation operation)
    {operations.ThrowIfNotCurrent(operation);if(!(applies?.Invoke()??true))throw new OperationCanceledException(operation.Token);}
    public bool Ready(LatestOperationScope.Operation operation,string message="",Action? publish=null)=>
        Publish(operation,new(ReadingLoadPhase.Ready,message),publish);
    public bool Failed(LatestOperationScope.Operation operation,string message,bool canRetry,Action? publish=null)=>
        Publish(operation,new(ReadingLoadPhase.Failed,message,canRetry),publish);
    private bool Publish(LatestOperationScope.Operation operation,ReadingLoadStatus status,Action? publish)
    {
        return new ReadingResultCommit(()=>CanPublish(operation),operation.Token).TryCommit(()=>
        {Status=status;publish?.Invoke();});
    }
    public void Complete(LatestOperationScope.Operation operation)
    {
        if(IsCurrent(operation))
        {if(Status.Phase==ReadingLoadPhase.Loading)Status=new(ReadingLoadPhase.Cancelled);applies=null;}
        operations.Complete(operation);
    }
    public void Cancel()
    {
        operations.Cancel();applies=null;
        Status=new(Status.Phase==ReadingLoadPhase.Loading?ReadingLoadPhase.Cancelled:ReadingLoadPhase.Idle);
    }
    public void Dispose()=>Cancel();
}
