using LazyCat.Core;

internal static class PageTurnControllerChecks
{
    public static async Task RunAsync()
    {
        var turns = new PageTurnController();
        var first = turns.Begin();
        var calls = 0;
        var obsolete = turns.RunAsync(first, (_, _) => calls++);
        var second = turns.Begin();
        await Cancelled(obsolete);
        Require(calls == 1 && first.Token.IsCancellationRequested && turns.IsCurrent(second),
            "Replacing a turn cancels the old clock before it can publish another frame");
        turns.Complete(first);
        Require(turns.IsCurrent(second) && !second.Token.IsCancellationRequested,
            "Late cleanup of an old turn leaves its replacement active");
        var frames = new List<(double Raw, double Eased)>();
        await turns.RunAsync(second, (raw, eased) => frames.Add((raw, eased)));
        Require(frames.Count > 1 && frames[^1] == (1d, 1d)
            && frames.All(p => p.Raw >= 0 && p.Raw <= 1 && p.Eased >= 0 && p.Eased <= 1)
            && frames.Zip(frames.Skip(1)).All(p => p.First.Raw <= p.Second.Raw && p.First.Eased <= p.Second.Eased),
            "The shared clock advances monotonically to exactly the final frame");
        turns.Complete(second);
        turns.Complete(second);
        Require(!turns.IsCurrent(second) && second.Token.IsCancellationRequested,
            "Completing a turn releases its cancellation source idempotently");
        using var lifetime = new CancellationTokenSource();
        var linked = turns.Begin(lifetime.Token);
        lifetime.Cancel();
        await Cancelled(turns.RunAsync(linked, (_, _) => throw new Exception("Cancelled turn published a frame")));
        turns.Complete(linked);
        Console.WriteLine("PASS Closing the owner prevents even the first frame of a cancelled turn");
        var waiting = turns.Begin();
        var quiet = turns.WaitForQuietAsync(waiting);
        turns.Cancel();
        await Cancelled(quiet);
        Console.WriteLine("PASS Cancelling input coalescing stops the delayed navigation continuation");
        var failing = turns.Begin();
        try
        {
            await turns.RunAsync(failing, (_, _) => throw new InvalidOperationException("fixture"));
            throw new Exception("Expected renderer failure");
        }
        catch (InvalidOperationException error) when (error.Message == "fixture") { }
        finally { turns.Complete(failing); }
        Require(!turns.IsCurrent(failing) && failing.Token.IsCancellationRequested,
            "A failing presentation callback can be cleaned up without leaving an active turn");
        var preview=turns.Begin();var ready=new TaskCompletionSource<bool>();var previewFrames=0;
        await turns.RunUntilReadyAsync(preview,ready.Task,(_,_)=>{if(++previewFrames==3)ready.SetResult(true);});
        Require(previewFrames==3&&turns.IsCurrent(preview),"A continuous preview stops when ready without creating animation debt or cancelling the target owner");
        turns.Complete(preview);
        var gated=turns.Begin();var pixels=new TaskCompletionSource<bool>();double gatedPhase=0;
        var gatedRun=turns.RunAsync(gated,(phase,_)=>gatedPhase=phase,pixels.Task);
        await Task.Delay(PageTurnController.DurationMilliseconds+100);
        Require(!gatedRun.IsCompleted&&gatedPhase is >0 and <.5,"A target-gated turn stays before the fold until target pixels exist");
        pixels.SetResult(true);await gatedRun;
        Require(gatedPhase==1,"A target-gated turn completes after its target has rendered");turns.Complete(gated);
        var interrupted=turns.Begin();var neverReady=new TaskCompletionSource<bool>();
        var interruptedRun=turns.RunAsync(interrupted,(_,_)=>{},neverReady.Task);turns.Cancel();await Cancelled(interruptedRun);turns.Complete(interrupted);
        Require(!turns.IsCurrent(interrupted),"Canceling a target-gated turn never waits for the target task");
    }
    private static async Task Cancelled(Task task)
    {
        try { await task; throw new Exception("Expected cancellation"); }
        catch (OperationCanceledException) { }
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }
}
