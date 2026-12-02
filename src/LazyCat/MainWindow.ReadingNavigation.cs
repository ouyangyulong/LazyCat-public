using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LazyCat.Core;
using LazyCat.Controls;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private readonly LocalContentSource adjacentSource = new();
    private CancellationTokenSource? adjacentCancellation;
    private ContentLocation? previousFolder;
    private ContentLocation? nextFolder;
    private bool navigatingAdjacent;
    private Point? pagePress;
    private IPointer? pagePointer;
    private MouseButton pageButton;
    private bool pageDragged;
    private int pressedPageRequest;
    private bool pagePanCandidate;
    private Vector pagePanOffset;
    private CancellationTokenSource? pageHoldCancellation;
    private const int ReadingContextHoldMilliseconds = 600;
    private long pagePressTimestamp;
    private readonly ReadingPanCursors readingCursors = new();

    private bool CanPanReading => !windowCancellation.IsCancellationRequested && !IsText && ImageViewer.IsVisible &&
        (ImageViewer.Extent.Width > ImageViewer.Viewport.Width + 0.5 || ImageViewer.Extent.Height > ImageViewer.Viewport.Height + 0.5);

    private void UpdateReadingHand() => PageSpread.Cursor = CanPanReading ? (pagePanCandidate ? readingCursors.Closed : readingCursors.Open) : null;

    private void CancelReadingPan()
    {
        pageHoldCancellation?.Cancel(); pageHoldCancellation?.Dispose(); pageHoldCancellation = null;
        HideReadingHoldFeedback();
        ReadingHoldProgress.Progress = 0;
        var pointer = pagePointer;
        pagePress = null;
        pressedReader=null;pressedReaderSource=null;
        pagePointer = null;
        pagePanCandidate = false;
        pageDragged = false;
        ReaderArea.Cursor = null;
        if (pointer?.Captured == ReaderArea) pointer.Capture(null);
        UpdateReadingHand();
    }

    private void InitializeReadingNavigation()
    {
        TextView.Surface.FindTextClicked += point =>
        {
            if (TextView.Surface.TranslatePoint(point, ReaderArea) is { } position && BeginReadingPointer(position, MouseButton.Left))
                EndReadingPointer(position, MouseButton.Left);
        };
        ReaderArea.AddHandler(PointerWheelChangedEvent, (_, _) =>
        {
            if (IsContinuousReader && pagePress is not null) CancelReadingPan();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        ImageViewer.AddHandler(PointerWheelChangedEvent, (_, e) => e.Handled = true, RoutingStrategies.Tunnel);
        AdjacentFoldersMenu.SubmenuOpened += (_, _) => { if (!navigatingAdjacent) _ = RefreshAdjacentFoldersAsync(); };
        ImageViewer.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ExtentProperty || e.Property == ScrollViewer.ViewportProperty || e.Property == IsVisibleProperty)
                UpdateReadingHand();
        };
        ReaderArea.AddHandler(PointerPressedEvent, (_, e) =>
        {
            CancelReadingPan();
            if(sidebarSettingsWindow is {IsVisible:true})return;
            if (IsSpreadsheet || IsMediaReading || IsText && TextView.IsFindSource(e.Source)
                || ActiveReaderSession is null || e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.None
                || e.Source is not Visual source
                || source.GetVisualAncestors().Prepend(source).Any(control => control is ScrollBar or TextBox or Button
                    or Avalonia.Controls.Primitives.Popup)) return;
            var properties = e.GetCurrentPoint(ReaderArea).Properties;
            if (!properties.IsLeftButtonPressed && !properties.IsRightButtonPressed) return;
            var button=properties.IsRightButtonPressed?MouseButton.Right:MouseButton.Left;
            if (button == MouseButton.Left && IsText && ReferenceEquals(e.Source, TextView.Surface)
                && !fileOperationBusy && !fileOperationDialogOpen && !windowCancellation.IsCancellationRequested
                && activeContextMenu?.IsOpen != true && TextView.Surface.TryBeginFindSelection(e))
            { e.Handled = true; return; }
            if (button == MouseButton.Left && CanSelectPageText && BeginPageSelection(e)) { e.Handled = true; return; }
            if (IsContinuousReader && button == MouseButton.Left) return;
            if(!BeginReadingPointer(e.GetPosition(ReaderArea),button)) {e.Handled=true;return;}
            pagePointer=e.Pointer;
            // EPUB switches between native content and an Avalonia animation.
            // Keep a managed press owned by the stable reader until release.
            if(IsEpub)pagePointer.Capture(ReaderArea);
            pagePanCandidate=button==MouseButton.Left&&CanPanReading;
            pagePanOffset=ImageViewer.Offset;
            if (pagePanCandidate)
            {
                ReaderArea.Cursor = readingCursors.Closed;
                UpdateReadingHand();
                e.Pointer.Capture(ReaderArea);
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        ReaderArea.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if(sidebarSettingsWindow is {IsVisible:true}){CancelReadingPan();return;}
            if (MovePageSelection(e)) { e.Handled = true; return; }
            if(e.Pointer==pagePointer)MoveReadingPointer(e.GetPosition(ReaderArea));
            if (pageDragged && pagePanCandidate && pagePress is { } origin && e.Pointer == pagePointer)
            {
                if (pressedPageRequest != pageRequest || !ImageViewer.IsVisible || !e.GetCurrentPoint(ReaderArea).Properties.IsLeftButtonPressed)
                { CancelReadingPan(); return; }
                var delta = e.GetPosition(ReaderArea) - origin;
                ImageViewer.Offset = new Vector(
                    Math.Clamp(pagePanOffset.X - delta.X, 0, Math.Max(0, ImageViewer.Extent.Width - ImageViewer.Viewport.Width)),
                    Math.Clamp(pagePanOffset.Y - delta.Y, 0, Math.Max(0, ImageViewer.Extent.Height - ImageViewer.Viewport.Height)));
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        ReaderArea.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if(sidebarSettingsWindow is {IsVisible:true}){CancelReadingPan();return;}
            if (EndPageSelection(e)) { e.Handled = true; return; }
            if(e.Pointer!=pagePointer&&!(IsEpub&&pagePointer is null&&pagePress is not null&&ReadingPointerIsCurrent))return;
            var valid=e.KeyModifiers==KeyModifiers.None&&e.InitialPressMouseButton==pageButton
                && !(e.Source is Visual source&&source.GetVisualAncestors().Prepend(source).Any(control=>control is ScrollBar));
            if(EndReadingPointer(e.GetPosition(ReaderArea),e.InitialPressMouseButton,valid))e.Handled=true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        // Native media owns its pointer tracking. Entering a native child can
        // look like leaving the Avalonia surface, without leaving the reader.
        ReaderArea.PointerExited += (_, _) => { if (pagePointer is not null && pagePointer.Captured != ReaderArea) CancelReadingPan(); };
        ReaderArea.PointerCaptureLost += (_, _) => { if (pagePointer is not null) CancelReadingPan(); };
        Deactivated += (_, _) => CancelReadingPan();
    }

    private bool DismissReadingContextMenu()
    {
        if (activeContextMenu is not { IsOpen: true } menu) return false;
        CancelReadingPan(); menu.Close();
        return true;
    }

    private void HideReadingHoldFeedback()
    {
        ReadingHoldProgress.IsVisible = false;
        mediaPreview?.HideHoldIndicator();
        EpubView.HideHoldFeedback();
        MarkdownView.HideFindHoldFeedback();
    }

    private void ShowReadingHoldFeedback(Point press, double progress)
    {
        var position = ReadingHoldIndicator.ClampPosition(press + new Vector(12, 12), ReaderArea.Bounds.Size);
        var color = (ReadingHoldProgress.RingBrush as Avalonia.Media.ISolidColorBrush)?.Color ?? ReadingHoldIndicator.DefaultTrackColor;
        if (IsEpub && EpubView.ShowHoldFeedback(ReaderArea.TranslatePoint(press, EpubView) ?? press,
            ReaderArea.TranslatePoint(position, EpubView) ?? position, progress, color))
        {
            ReadingHoldProgress.IsVisible=false;
        }
        else if (IsMarkdown && MarkdownView.ShowFindHoldFeedback(ReaderArea.TranslatePoint(position, MarkdownView) ?? position, progress, color))
        {
            ReadingHoldProgress.IsVisible = false;
        }
        else if (mediaPreview is { } host)
        {
            ReadingHoldProgress.IsVisible = false;
            var control = (Avalonia.Controls.Control)host;
            var local = ReadingHoldIndicator.ClampPosition(ReaderArea.TranslatePoint(position, control) ?? position, control.Bounds.Size);
            host.ShowHoldIndicator(local, progress, color);
        }
        else
        {
            Canvas.SetLeft(ReadingHoldProgress, position.X); Canvas.SetTop(ReadingHoldProgress, position.Y);
            ReadingHoldProgress.Progress = progress; ReadingHoldProgress.IsVisible = true;
        }
    }

    private static bool PagePointerMoved(Point start, Point end) =>
        Math.Abs(end.X - start.X) > 4 || Math.Abs(end.Y - start.Y) > 4;

    private async Task OpenReadingContextAfterHoldAsync(CancellationToken token, int request)
    {
        try
        {
            const int feedbackDelay = 150;
            await Task.Delay(feedbackDelay, token);
            while (true)
            {
                if (token.IsCancellationRequested || pagePress is not { } position || pageDragged || request != pageRequest
                    || !ReadingPointerIsCurrent || fileOperationBusy || fileOperationDialogOpen) return;
                var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(pagePressTimestamp).TotalMilliseconds;
                if (elapsed >= ReadingContextHoldMilliseconds) break;
                ShowReadingHoldFeedback(position, (elapsed - feedbackDelay) / (ReadingContextHoldMilliseconds - feedbackDelay));
                await Task.Delay(16, token);
            }
            if (token.IsCancellationRequested || pagePress is null || pageDragged || request != pageRequest
                || !ReadingPointerIsCurrent || fileOperationBusy || fileOperationDialogOpen) return;
            var anchor = IsMediaReading||IsEpub||IsMarkdown ? pagePress : null;
            var target = ReadingOperationTarget(pagePress);
            CancelReadingPan();
            if (target is not null) ShowFileContextMenuAt(ReaderArea, target, anchor);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            // A cancelled older gesture must not hide feedback for a new press.
            if (pageHoldCancellation is null || pageHoldCancellation.Token == token)
                HideReadingHoldFeedback();
        }
    }

    private void CancelAdjacentFolders()
    {
        adjacentCancellation?.Cancel();
        adjacentCancellation?.Dispose();
        adjacentCancellation = null;
        previousFolder = nextFolder = null;
        CancelReadingPan();
        UpdateAdjacentFolderMenu();
    }

    private void UpdateAdjacentFolderMenu()
    {
        PreviousFolderMenu.IsEnabled = !navigatingAdjacent && previousFolder is not null;
        NextFolderMenu.IsEnabled = !navigatingAdjacent && nextFolder is not null;
    }

    private async Task<(ContentLocation? Previous, ContentLocation? Next)> ReadAdjacentFoldersAsync(
        ContentLocation directory, CancellationToken token)
    {
        var source = directory.IsLocal ? adjacentSource : sources.Resolve(directory);
        if (source.GetParent(directory) is not { } parent) return (null, null);
        // ZIP roots share their physical parent's reading-directory list with ordinary
        // folders. Within an archive, only siblings in the same virtual parent apply.
        var parentSource = parent.IsLocal ? adjacentSource : sources.Resolve(parent);
        var folders = await parentSource.ListAsync(parent, token, directoriesOnly: true);
        token.ThrowIfCancellationRequested();
        var view = OrderingFor(parent);
        var ordered = ContentGrouping.Groups(view.Sort.Apply(folders), view.Group, descending: view.GroupDescending)
            .SelectMany(group => group.Items).ToArray();
        var index = Array.FindIndex(ordered, folder => folder.Location.Matches(directory));
        return (index > 0 ? ordered[index - 1].Location : null,
            index >= 0 && index + 1 < ordered.Length ? ordered[index + 1].Location : null);
    }

    private async Task RefreshAdjacentFoldersAsync()
    {
        CancelAdjacentFolders();
        if (currentDirectory is not { } directory || windowCancellation.IsCancellationRequested) return;
        var request = directoryRequest;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(windowCancellation.Token);
        adjacentCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            var targets = await ReadAdjacentFoldersAsync(directory, token);
            if (token.IsCancellationRequested || request != directoryRequest || currentDirectory != directory) return;
            (previousFolder, nextFolder) = targets;
            UpdateAdjacentFolderMenu();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        { System.Diagnostics.Trace.WriteLine($"Adjacent folders unavailable: {ex.Message}"); }
    }

    private async Task NavigateAdjacentFolder(int direction)
    {
        if (navigatingAdjacent || currentDirectory is not { } directory) return;
        navigatingAdjacent = true;
        UpdateAdjacentFolderMenu();
        var request = directoryRequest;
        var wasReading = ImageViewer.IsVisible;
        var zoom = zoomMode;
        try
        {
            // Re-read on action so stale menu targets cannot open the wrong neighbour.
            var targets = await ReadAdjacentFoldersAsync(directory, windowCancellation.Token);
            if (windowCancellation.IsCancellationRequested || request != directoryRequest || currentDirectory != directory) return;
            var target = direction < 0 ? targets.Previous : targets.Next;
            if (target is null)
            {
                (previousFolder, nextFolder) = targets;
                StatusText.Text = direction < 0 ? "已经是第一个同级文件夹。" : "已经是最后一个同级文件夹。";
                return;
            }
            if (await OpenDirectory(target) && !windowCancellation.IsCancellationRequested
                && request + 1 == directoryRequest && currentDirectory == target && wasReading)
            {
                if (reading.Current is not null) { ApplyZoomMode(zoom); ShowPage(); }
                else StatusText.Text = "该文件夹没有可内置阅读的图片，已显示目录。";
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        {
            if (!windowCancellation.IsCancellationRequested && request == directoryRequest)
                StatusText.Text = ex.Message;
        }
        finally
        {
            navigatingAdjacent = false;
            if (!windowCancellation.IsCancellationRequested) UpdateMenuState();
        }
    }

    private async void PreviousFolderClick(object? sender, RoutedEventArgs e) => await NavigateAdjacentFolder(-1);
    private async void NextFolderClick(object? sender, RoutedEventArgs e) => await NavigateAdjacentFolder(1);
}
