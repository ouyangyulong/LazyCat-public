using System.Diagnostics;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LazyCat.Core;

namespace LazyCat.Services;

// One worker per visible animation, with one pending frame and the shared decode gate.
// The UI callback owns an accepted frame. Workers own and dispose all native resources.
public sealed class AnimatedImagePlayback : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    public Task Completion { get; }
    public AnimatedImagePlayback(ContentSources sources, ContentLocation location, PixelSize target,
        Func<Bitmap, bool> present, Action<Exception>? failed = null, SourceVersion? expectedSourceVersion = null)
    {
        var token = cancellation.Token;
        var sourceVersion = expectedSourceVersion ?? ContentDisplayIssues.Capture(location);
        void ValidateSource()
        { if (ContentDisplayIssues.Capture(location) != sourceVersion) throw new ContentSourceChangedException(); }
        Completion = Task.Run(async () =>
        {
            using var urgency=ContentWorkScheduler.Use(ContentWorkPriority.Animation);
            try
            {
                ValidateSource();
                Stream? stream = null;
                IAnimationDecoder animation;
                {
                    var source = location.IsLocal ? null : sources.Resolve(location);
                    using var preparation = source is IBufferedArchiveContentSource ? await ArchiveReadGate.EnterAsync(token, foreground: true) : null;
                    // Keep local files editable/deletable during playback. Archive sources
                    // retain their existing bounded, verified, in-memory member reads.
                    if (source is IBufferedArchiveContentSource) stream = await source.OpenReadAsync(location, token);
                    try
                    {
                        using var pixels = await ImageReadGate.EnterAnimationAsync(token);
                        ValidateSource();
                        stream ??= location.IsLocal ? new FileStream(location.FilePath, FileMode.Open, FileAccess.Read,
                            FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.RandomAccess)
                            : await source!.OpenReadAsync(location, token);
                        animation = ApngAnimationDecoder.IsAnimated(stream, token)
                            ? new ApngAnimationDecoder(stream, !location.IsLocal, token)
                            : AvifAnimationDecoder.IsAvif(stream) ? new AvifAnimationDecoder(stream, !location.IsLocal, token)
                                : new SkiaAnimationDecoder(stream, !location.IsLocal, token);
                        try { ValidateSource(); } catch { animation.Dispose(); throw; }
                    }
                    catch { stream?.Dispose(); throw; }
                }
                using (stream)
                using (animation)
                {
                    if (animation.FrameCount < 2) return;
                    var watch = Stopwatch.StartNew();
                    var due = TimeSpan.Zero;
                    for (long play = 0; animation.Plays == 0 || play < animation.Plays; play++)
                    {
                        for (var index = 0; index < animation.FrameCount; index++)
                        {
                            Bitmap? frame = null;
                            using var pendingBudget = ResourceBudget.Shared.Reserve("animation-pending", checked((long)target.Width * target.Height * 4));
                            try
                            {
                                using (await ImageReadGate.EnterAnimationAsync(token))
                                { ValidateSource(); frame = animation.DecodeFrame(index, target, token); ValidateSource(); }
                                if (due > watch.Elapsed) await Task.Delay(due - watch.Elapsed, token);
                                var accepted = await Dispatcher.UIThread.InvokeAsync(() =>
                                { token.ThrowIfCancellationRequested(); ValidateSource(); pendingBudget.Dispose(); return present(frame); });
                                if (!accepted) return;
                                frame = null;
                                due = watch.Elapsed + animation.Duration(index);
                            }
                            finally { frame?.Dispose(); }
                        }
                    }
                    // A finite animation stays on its final frame for its full duration.
                    if (due > watch.Elapsed) await Task.Delay(due - watch.Elapsed, token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested && failed is not null)
                    await Dispatcher.UIThread.InvokeAsync(() => { if (!token.IsCancellationRequested) failed(error); });
            }
            finally { cancellation.Dispose(); }
        });
    }
    public void Dispose()
    {
        // Completion owns disposal; a naturally finished animation can be stopped again.
        try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
    }
}
