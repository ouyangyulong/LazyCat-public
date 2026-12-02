using System.Diagnostics;

namespace LazyCat.Core;

// Access from the reader UI thread. No dependency on bitmaps, text or native views:
// a format adapter owns page preparation/presentation and any temporary frames.
public sealed class PageTurnController
{
    public const int DurationMilliseconds = 240;
    public const int InputDelayMilliseconds = 300;
    public const int KeyboardHoldMilliseconds = 2000;
    public const int KeyboardBurstPressCount = 3;
    private readonly LatestOperationScope operations = new();
    public LatestOperationScope.Operation Begin(CancellationToken lifetime = default) => operations.Begin(lifetime);
    public bool IsCurrent(LatestOperationScope.Operation operation) => operations.IsCurrent(operation);
    public void Cancel() => operations.Cancel();
    public void Complete(LatestOperationScope.Operation operation) => operations.Complete(operation);
    public async Task WaitForQuietAsync(LatestOperationScope.Operation operation)
    {
        await Task.Delay(InputDelayMilliseconds, operation.Token);
        Validate(operation);
    }
    public async Task RunAsync(LatestOperationScope.Operation operation, Action<double, double> update,
        Task? contentReady=null, Func<CancellationToken,Task>? waitForFrame=null)
    {
        var watch = Stopwatch.StartNew();
        double held=0;
        while (true)
        {
            Validate(operation);
            var elapsed=watch.Elapsed.TotalMilliseconds;
            var phase = Math.Min(1, (elapsed-held) / DurationMilliseconds);
            // Keep the source leaf on the near side of its fold until real target
            // pixels have rendered. Preparation never completes an old-page turn.
            if(contentReady is not null&&phase>=.45)
            {
                if(!contentReady.IsCompleted){held=elapsed-.45*DurationMilliseconds;phase=.45;}
                else {await contentReady;Validate(operation);}
            }
            update(phase, phase * phase * (3 - 2 * phase));
            if (phase >= 1) return;
            if (waitForFrame is null) await Task.Delay(16, operation.Token);
            else await waitForFrame(operation.Token);
        }
    }
    // Repeat the existing clock for an input burst. Stop on the next clock tick
    // when the target may be prepared; never accumulate completed animations.
    public async Task RunUntilReadyAsync(LatestOperationScope.Operation operation,Task ready,Action<double,double> update,
        Func<CancellationToken,Task>? waitForFrame=null)
    {
        try
        {
            while(!ready.IsCompleted)
                await RunAsync(operation,(raw,eased)=>
                {
                    if(ready.IsCompleted)throw new PreviewReadyException();
                    update(raw,eased);
                }, waitForFrame:waitForFrame);
        }
        catch(PreviewReadyException) { }
        Validate(operation);await ready;
    }
    private sealed class PreviewReadyException : Exception;
    private void Validate(LatestOperationScope.Operation operation) => operations.ThrowIfNotCurrent(operation);
}
