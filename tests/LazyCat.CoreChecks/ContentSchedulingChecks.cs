using LazyCat.Core;

internal static class ContentSchedulingChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    private static async Task Cancelled(Task task)
    { try { await task; throw new Exception("Expected cancellation"); } catch (OperationCanceledException) { } }
    public static async Task RunAsync()
    {
        var scheduler = new ContentWorkScheduler();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var held = await scheduler.EnterAsync(ContentWorkLane.Pixels, token);
        var prefetchUrgency = new ContentWorkUrgency(ContentWorkPriority.Prefetch);
        var prefetch = scheduler.EnterAsync(ContentWorkLane.Pixels, token, urgency: prefetchUrgency).AsTask();
        var visible = scheduler.EnterAsync(ContentWorkLane.Pixels, token, ContentWorkPriority.Visible).AsTask();
        var reading = scheduler.EnterAsync(ContentWorkLane.Pixels, token).AsTask();
        using (await scheduler.EnterAsync(ContentWorkLane.Icons, token))
            Check(!reading.IsCompleted, "Independent icon work does not wait for the occupied pixel lane");
        held.Dispose(); held.Dispose();
        using (await reading) Check(!visible.IsCompleted && !prefetch.IsCompleted, "Reading bypasses queued previews and prefetch");
        using (await visible) Check(!prefetch.IsCompleted, "Visible preview precedes speculative work");
        (await prefetch).Dispose();
        held = await scheduler.EnterAsync(ContentWorkLane.Archive, token);
        var promoted = scheduler.EnterAsync(ContentWorkLane.Archive, token, urgency: prefetchUrgency).AsTask();
        visible = scheduler.EnterAsync(ContentWorkLane.Archive, token, ContentWorkPriority.Visible).AsTask();
        prefetchUrgency.Promote(); held.Dispose();
        using (await promoted) Check(!visible.IsCompleted, "Promotion moves the existing resource ahead without starting a duplicate");
        (await visible).Dispose();
        using (var parent = ContentWorkScheduler.Use(ContentWorkPriority.Visible))
        {
            var inherited = ContentWorkScheduler.CurrentUrgency;
            using (ContentWorkScheduler.Use(ContentWorkPriority.Prefetch))
                Check(ContentWorkScheduler.CurrentUrgency!.Priority == ContentWorkPriority.Prefetch, "Background intent is explicit within a foreground operation");
            Check(ReferenceEquals(ContentWorkScheduler.CurrentUrgency, inherited), "Nested work restores its parent's priority");
        }
        Check(ContentWorkScheduler.CurrentUrgency is null, "A work scope cannot leak priority into unrelated operations");
        // Race cancellation against handoff repeatedly: no pending registration or
        // permit may survive, whether cancellation wins before or after admission.
        for (var i = 0; i < 300; i++)
        {
            held = await scheduler.EnterAsync(ContentWorkLane.Pixels, token);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var pending = scheduler.EnterAsync(ContentWorkLane.Pixels, cancellation.Token).AsTask();
            await Task.WhenAll(Task.Run(cancellation.Cancel), Task.Run(held.Dispose));
            try { (await pending).Dispose(); } catch (OperationCanceledException) { }
        }
        Check(scheduler.Snapshot().All(s => s.Active == 0 && s.Waiting == 0 && s.Started == s.Completed), "Cancellation/admission races return every permit and remove all registrations");
        // Cancelling a consumer does not release a producer that ignores its token.
        held = await scheduler.EnterAsync(ContentWorkLane.Pixels, token);
        using var consumer = new CancellationTokenSource();
        var nativeDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Producer() { using (held) await nativeDone.Task; }
        var producer = Producer(); var next = scheduler.EnterAsync(ContentWorkLane.Pixels, token).AsTask();
        var consumerWait = producer.WaitAsync(consumer.Token);consumer.Cancel();await Cancelled(consumerWait);
        Check(!next.IsCompleted, "A native producer retains admission until it actually returns");
        nativeDone.SetResult(true); await producer; (await next).Dispose();

        using var updates = new LatestWorkQueue();
        var oldStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOld = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();
        var first = updates.Replace(async t => { order.Add("old-start"); oldStarted.SetResult(true); await releaseOld.Task; order.Add("old-end"); });
        await oldStarted.Task.WaitAsync(token);
        var skipped = updates.Replace(t => { order.Add("obsolete"); return Task.CompletedTask; });
        var final = updates.Replace(t => { t.ThrowIfCancellationRequested(); order.Add("latest"); return Task.CompletedTask; });
        Check(!final.IsCompleted && order.SequenceEqual(new[] { "old-start" }), "Replacement waits for actual completion of a non-cancellable mutation");
        releaseOld.SetResult(true); await final.WaitAsync(token); await first; await skipped;
        Check(order.SequenceEqual(new[] { "old-start", "old-end", "latest" }), "Rapid settings changes coalesce to the latest work in a serial order");
        var blockerStarted=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var unblock=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _=updates.Replace(async t=>{blockerStarted.SetResult(true);await unblock.Task;});
        await blockerStarted.Task.WaitAsync(token);
        var shouldNotRun = updates.Replace(t => throw new Exception("Cancelled pending work ran")); updates.Cancel();unblock.SetResult(true); await shouldNotRun.WaitAsync(token);
        Check(true, "Closing the owner removes pending layout work before it starts");
        var turns = new ReadingTurnQueue(); turns.Enqueue(1); turns.Enqueue(1); turns.Enqueue(-1); turns.Enqueue(1);
        Check(turns.TakeBatch() == 2 && turns.TakeBatch() == -1 && turns.TakeBatch() == 1 && !turns.HasPending,
            "Relative commands preserve direction order while batching consecutive equal inputs");
        turns.Enqueue(-1);turns.Enqueue(-1);turns.Enqueue(1);turns.Enqueue(-1);
        turns.SkipUnavailable(false,true);
        Check(turns.TakeBatch()==1&&turns.TakeBatch()==-1&&!turns.HasPending,
            "First-page filtering drops blocked input and preserves later direction changes");
        turns.Enqueue(1);turns.Enqueue(1);turns.Enqueue(-1);turns.Enqueue(1);
        turns.SkipUnavailable(true,false);
        Check(turns.TakeBatch()==-1&&turns.TakeBatch()==1&&!turns.HasPending,
            "Last-page filtering preserves the reverse move and subsequent forward command");
        turns.Enqueue(-1);turns.Enqueue(1);turns.SkipUnavailable(false,false);
        Check(!turns.HasPending,"A one-page book has no previewable turn commands");
        turns.Enqueue(1); turns.Clear(); Check(!turns.HasPending, "An explicit source/jump reset clears old relative commands");
        Check(scheduler.Snapshot().All(s => s.Active == 0 && s.Waiting == 0), "Scheduler diagnostics settle to zero active and queued work");
    }
}
