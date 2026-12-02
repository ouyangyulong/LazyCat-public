using LazyCat.Core;

namespace LazyCat.Services;

// Compatibility facade for the existing image/ZIP, animation and PDF pipelines.
// Ordering, cancellation and promotion now belong to the global scheduler.
internal static class ImageReadGate
{
    internal sealed class Priority(bool speculativeRead)
    {
        internal ContentWorkUrgency Urgency { get; } = new(speculativeRead ? ContentWorkPriority.Prefetch : ContentWorkPriority.Reading);
        public bool IsSpeculative => Urgency.Priority == ContentWorkPriority.Prefetch;
        public void Promote() => Urgency.Promote();
    }
    public static IDisposable PriorityScope(Priority priority) => ContentWorkScheduler.Use(priority.Urgency);
    public static ValueTask<IDisposable> EnterAsync(CancellationToken token) =>
        ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Pixels, token, ContentWorkPriority.Visible);
    public static ValueTask<IDisposable> EnterPreviewAsync(CancellationToken token) =>
        ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.PreviewPixels, token, ContentWorkPriority.Visible);
    public static ValueTask<IDisposable> EnterReadingAsync(CancellationToken token) =>
        ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Pixels, token);
    public static ValueTask<IDisposable> EnterAnimationAsync(CancellationToken token) =>
        ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Pixels, token, urgency: new(ContentWorkPriority.Animation));
}
