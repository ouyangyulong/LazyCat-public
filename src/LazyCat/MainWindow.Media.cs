using Avalonia.Input;
using Avalonia;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private IMediaPreviewHost? mediaPreview;
    private IDisposable? mediaBackgroundBinding;
    private ContentLocation? mediaLocation;
    private double mediaPlaybackRate = 1;
    private bool IsMediaReading => mediaPreview is not null and not WindowsMediaPreviewHost { Error: not null };
    private bool MediaPreviewSupported => mediaPreview is not WindowsMediaPreviewHost host || host.Ready;
    private bool MediaTransportOwnsKey(KeyEventArgs e) => mediaPreview switch
    {
        WindowsMediaPreviewHost windows => windows.OwnsPopupInput(e.Source),
        MacMediaPreviewHost mac => mac.Transport.OwnsPopupInput(e.Source),
        _ => false
    };
    private bool IsStaticMediaReading => !IsMediaReading && ImageViewer.IsVisible
        && reading.Current is { } item && IsLocalWindowsMedia(item);
    private static bool IsLocalWindowsMedia(ContentItem item) =>
        OperatingSystem.IsWindows() && item.Location.IsLocal && FileFormats.IsMedia(item.Name);
    private void StopMediaPreview()
    {
        if (mediaPreview is WindowsMediaPreviewHost host) host.ReturnFocusToReader(ReaderArea);
        mediaPreview?.Stop(); mediaPreview = null; mediaLocation = null;
        mediaBackgroundBinding?.Dispose(); mediaBackgroundBinding = null;
        VideoContainer.Content = null; VideoContainer.IsVisible = false; PageSpread.IsVisible = true;
    }
    private async Task<bool> TryShowMediaAsync(ContentItem page, int request, CancellationToken token, Task? animation)
    {
        if ((!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) || !page.Location.IsLocal || !FileFormats.IsMedia(page.Name)) return false;
        // AVFoundation and the file provider handle access during explicit reading.
        var stamp = ContentDisplayIssues.Capture(page.Location);
        var macTracks = MacMediaSupport.Tracks.None;
        if (OperatingSystem.IsMacOS())
        {
            macTracks = await MacMediaSupport.ReadTracksAsync(page.Location, token);
            if (macTracks == MacMediaSupport.Tracks.None) return false;
        }
        token.ThrowIfCancellationRequested();
        if (request != pageRequest || reading.Current?.Location != page.Location || ContentDisplayIssues.Capture(page.Location) != stamp) return false;
        if (animation is not null) await animation.WaitAsync(token);
        using var admission=await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.NativePreview,token);
        token.ThrowIfCancellationRequested();
        if (request != pageRequest) return false;
        if (reading.MixedLayout is { } layout)
            await layout.ResolveAsync(reading.Index, 1, (_, _) => Task.FromResult(ReadingPageKind.Placeholder), token);
        if (token.IsCancellationRequested || request != pageRequest || reading.Current?.Location != page.Location
            || ContentDisplayIssues.Capture(page.Location) != stamp) return false;
        // Canceling the transition also cancels its linked page token. Commit
        // only after all awaited work and token checks have completed.
        CancelPageTurn();
        PausePlayback(); pageCache?.Clear(); ClearAnimatedFrames();
        PageImage.Source = SecondPageImage.Source = null; SecondPageImage.IsVisible = false;
        bitmapLease?.Dispose(); bitmapLease = null; bitmap = null;
        secondBitmapLease?.Dispose(); secondBitmapLease = null; secondBitmap = null;
        displayedPageNumbers = null; VacantPage.IsVisible = false;
        mediaLocation = page.Location;
        bool CanHandleMediaInput() => !PlaybackMenuOpen && sidebarSettingsWindow is not { IsVisible: true };
        if (OperatingSystem.IsWindows())
        {
            var source = page.Location;
            var host = new WindowsMediaPreviewHost(this, source.FilePath, HandleMediaKey, HandleMediaPointer,
                CanHandleMediaInput, DismissReadingContextMenu, mediaPlaybackRate, rate => mediaPlaybackRate = rate,
                () =>
                {
                    if (mediaLocation != source || reading.Current?.Location != source || request != pageRequest) return;
                    (mediaPreview as WindowsMediaPreviewHost)?.ReturnFocusToReader(ReaderArea);
                    StatusText.Text = "";
                    currentEntries.FirstOrDefault(entry => entry.Location == source)?.SetMediaSupport(false);
                    UpdateMenuState();
                }, () =>
                {
                    if (mediaLocation != source || reading.Current?.Location != source || request != pageRequest) return;
                    StatusText.Text = FileFormats.IsAudio(page.Name) ? "音乐播放" : "视频预览";
                    PropertiesPanel.SetNativePreviewSupported(source);
                    currentEntries.FirstOrDefault(entry => entry.Location == source)?.SetMediaSupport(true);
                });
            mediaPreview = host;
        }
        else mediaPreview = new MacMediaPreviewHost(this, page.Location.FilePath, macTracks == MacMediaSupport.Tracks.Video, HandleMediaKey, HandleMediaPointer,
            CanHandleMediaInput, DismissReadingContextMenu, mediaPlaybackRate, rate => mediaPlaybackRate = rate);
        mediaBackgroundBinding = ((Avalonia.Controls.UserControl)mediaPreview).Bind(Avalonia.Controls.UserControl.BackgroundProperty,
            ReaderArea.GetObservable(Avalonia.Controls.Panel.BackgroundProperty));
        PageSpread.IsVisible = false; VideoContainer.IsVisible = true; VideoContainer.Content = mediaPreview;
        ReadingLoadingIndicator.IsVisible = false;
        ContentDisplayIssues.Set(page.Location, ContentDisplayScope.Reading, null, stamp);
        StatusText.Text = mediaPreview is WindowsMediaPreviewHost { Ready: false } ? ""
            : macTracks == MacMediaSupport.Tracks.Audio || FileFormats.IsAudio(page.Name) ? "音乐播放" : "视频预览";
        PageJumpInput.Text = (reading.Index + 1).ToString();
        UpdateMenuState(); FocusPreview();
        return true;
    }
    private async void HandleMediaKey(Key key)
    {
        if (windowCancellation.IsCancellationRequested || !ImageViewer.IsVisible) return;
        if (key == Key.Left) MovePhysical(-1);
        else if (key == Key.Right) MovePhysical(1);
        else if (key == Key.Home) FirstClick(null, null!);
        else if (key == Key.End) LastClick(null, null!);
        else if (key == Key.Escape) await ReturnFromReading();
        else if (key == Key.Back) await HandleBackspaceAsync();
        else if (key == Key.F11) FullscreenClick(null, null!);
    }
    private void HandleMediaPointer(ReadingPointerPhase phase, Point position, MouseButton button)
    {
        if (!IsMediaReading) return;
        HandleNativeReadingPointer(phase,((Avalonia.Controls.Control)mediaPreview!).TranslatePoint(position,ReaderArea)??position,button);
    }
}
