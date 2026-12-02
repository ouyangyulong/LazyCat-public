using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private readonly PageTurnController pageTurns = new();
    private bool turnWaitingForQuiet;
    private bool pageTurnPending;
    private bool turnContentPrepared;
    private double turnPhase;
    private bool pageTurnAnimationEnabled = true;
    private readonly PageTurnStyleStore pageTurnStyles;
    private ReadingPreferences readingPreferences;
    private bool IsContinuousReader => IsMarkdown || IsFixedPageStrip || IsText && TextView.Scrolls || IsEpub && EpubView.Scrolls;

    private async Task ApplyReadingPreferencesAsync(ReadingPreferences preferences)
    {
        var previous = readingPreferences;
        readingPreferences = preferences;
        CancelReadingPan();
        pageTurnAnimationEnabled = preferences.Style == PageTurnStyle.Paper;
        await ApplyTextPageSettingsAsync();
        if (ImageViewer.IsVisible && !IsText && !IsEpub && !IsSpreadsheet && !IsMediaReading
            && reading.Current is { } page)
        {
            var showStrip = CanShowPageStrip(page);
            if (showStrip != IsFixedPageStrip) ShowPageCore(true);
            else if (showStrip && (previous.ScrollHorizontally != preferences.ScrollHorizontally
                || preferences.ScrollHorizontally && previous.HorizontalLeft != preferences.HorizontalLeft))
                ShowPageStrip(page, preservePage: true);
            else if (!showStrip && CanUsePageStrip(page) && FixedPageDirection(previous) != FixedPageDirection(preferences))
                ShowPageCore(true);
        }
        UpdateMenuState();
    }

    private Task ApplyTextPageSettingsAsync()
    {
        var vertical = TextView.Surface.Appearance.Vertical;
        if (IsEpub && EpubView.Document is { } document)
            return EpubView.ApplyReadingPreferencesAsync(EpubPageSettings(document).Resolve(readingPreferences, vertical));
        if (!IsText) return Task.CompletedTask;
        var effective = TextSession.PageSettings.Resolve(readingPreferences, vertical);
        TextView.TurnAnimationEnabled = effective.Style == PageTurnStyle.Paper;
        return TextView.SetReadingModeAsync(effective.TextIsUnpaginated, effective.TextPagesScroll,
            effective.ScrollHorizontally, effective.HorizontalLeft);
    }

    private bool FixedPageDirection(ReadingPreferences preferences) => preferences.Style == PageTurnStyle.ContinuousScroll
        ? reading.RightToLeft : preferences.HorizontalLeft ?? reading.RightToLeft;

    private static bool SplitTurnPage(Bitmap? page, bool doublePage) => page is not null
        && !FilePlaceholderPages.IsPlaceholder(page)
        && (doublePage || MixedReadingLayout.Classify(DecodedPageInfo.Size(page)) == ReadingPageKind.Wide);

    private void CancelPageTurn()
    {
        pageTurnPending=false;
        pageTurns.Cancel();
        turnWaitingForQuiet = false;
        HidePageTurn();
    }

    private void HidePageTurn()
    {
        turnContentPrepared = false;
        turnPhase = 0;
        PageTurnEffect.IsVisible = false;
        PageTurnEffect.ClearImages();
    }

    private async void QueuePageTurn(int direction)
    {
        if (!ImageViewer.IsVisible || reading.Current is null || windowCancellation.IsCancellationRequested) return;
        mixedGroupDirection = direction < 0 ? -1 : 1;
        PrepareReadingPageZoom();
        // A second input joins the pending visual operation, regardless of how
        // long its decoder has taken. Completed operations always start fresh.
        var continuingInput = turnWaitingForQuiet || PageTurnEffect.IsVisible || ReadingLoadingIndicator.IsVisible;
        var retainDirectHint = !pageTurnAnimationEnabled && pageTurnPending && ReadingLoadingIndicator.IsVisible;
        CancelPageLoad();
        pageTurnPending=true;
        turnWaitingForQuiet = true;
        resolutionCancellation?.Cancel();
        var cancellation = pageTurns.Begin(windowCancellation.Token);
        var token = cancellation.Token;
        PageJumpInput.Text = (reading.Index + 1).ToString();
        PageJumpError.IsVisible = false;
        UpdateMenuState();
        StatusText.Text = "正在加载内容…";
        ReadingLoadingText.Text = reading.SpreadStart == reading.SpreadEnd ? $"正在加载第 {reading.Index + 1} 页…"
            : $"正在加载第 {reading.SpreadStart + 1}–{reading.SpreadEnd + 1} 页…";
        // Animated bursts defer their target until input settles. Direct turns
        // can promote an in-flight neighbour to the foreground immediately.
        if (pageTurnAnimationEnabled) pageCache?.PauseNavigationReads();
        if (officeOriginal is null) PropertiesPanel.PauseRead();
        // Each accepted input starts a fresh sheet immediately. Replace any
        // unfinished effect rather than queuing animation debt after key release.
        // Native media has no paper bitmap. Replacing it with another media
        // entry must not turn an empty sheet before the next player appears.
        // The missing source also covers rapid inputs while that player loads.
        var mediaWithoutPaper = (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows()) && reading.Current.Location.IsLocal
            && FileFormats.IsMedia(reading.Current.Name) && PageImage.Source is null;
        var animate = pageTurnAnimationEnabled && !mediaWithoutPaper;
        var animation = animate ? AnimatePageTurn(direction, cancellation, token, !continuingInput) : null;
        ReadingLoadingIndicator.IsVisible = retainDirectHint || !animate && pageTurnAnimationEnabled;
        // Direct input requests the latest target right away. Keep the quiet
        // interval for overlapping paper animations.
        if (!continuingInput || !pageTurnAnimationEnabled)
        {
            turnWaitingForQuiet = false;
            if (!pageTurnAnimationEnabled)
            {
                // Give the native window a dispatch turn to paint the status before
                // starting a cold read, without waiting for a quiet input period.
                try
                {
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(static () => { }, Avalonia.Threading.DispatcherPriority.Background);
                }
                catch (OperationCanceledException) { return; }
                if (token.IsCancellationRequested || !pageTurns.IsCurrent(cancellation)) return;
            }
            ShowPageCore(true, animation, token);
            return;
        }
        try
        {
            await pageTurns.WaitForQuietAsync(cancellation);
            if (!token.IsCancellationRequested && pageTurns.IsCurrent(cancellation))
            {
                turnWaitingForQuiet = false;
                ShowPageCore(true, animation, token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task ShowDirectPageLoadingHintAsync(LatestOperationScope.Operation load)
    {
        try { await Task.Delay(120, load.Token); }
        catch (OperationCanceledException) { return; }
        if (!pageLoading.CanPublish(load) || pageLoading.Status.Phase != ReadingLoadPhase.Loading) return;
        PositionReadingLoadingIndicator();
        ReadingLoadingIndicator.IsVisible = true;
    }

    private static async Task StartDirectPrefetchAsync(ReadingPageCache cache, IReadOnlyList<ContentItem> window,
        int pageCount, PageDecodeSize size, CancellationToken token)
    {
        try
        {
            await Task.Run(() =>
            {
                cache.ConfigureWindow(window, pageCount, size, token);
                token.ThrowIfCancellationRequested();
                cache.StartPrefetch();
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        { System.Diagnostics.Trace.WriteLine("Direct page prefetch: " + error.Message); }
    }

    private async Task AnimatePageTurn(int direction, LatestOperationScope.Operation owner, CancellationToken token, bool showCurrentPreview)
    {
        PageTurnEffect.TurnsLeft = direction > 0 != FixedPagesLeftward;
        PageTurnSurface Capture(Image image)
        {
            if (image.Source is not { } source || image.TranslatePoint(default, ReaderArea) is not { } origin
                || image.Bounds.Width <= 0 || image.Bounds.Height <= 0) return default;
            var bounds = new Rect(origin, image.Bounds.Size).Intersect(new Rect(ReaderArea.Bounds.Size));
            var region = new Rect((bounds.Left - origin.X) / image.Bounds.Width * source.Size.Width,
                (bounds.Top - origin.Y) / image.Bounds.Height * source.Size.Height,
                Math.Max(0, bounds.Width) / image.Bounds.Width * source.Size.Width,
                Math.Max(0, bounds.Height) / image.Bounds.Height * source.Size.Height);
            return new(source, bounds, region);
        }
        var firstOnLeft = Grid.GetColumn(PageImage) == 0 || !SecondPageImage.IsVisible;
        PageTurnEffect.CurrentLeft = Capture(firstOnLeft ? PageImage : SecondPageImage);
        PageTurnEffect.CurrentRight = SecondPageImage.IsVisible ? Capture(firstOnLeft ? SecondPageImage : PageImage) : null;
        if (displayedSideLeaf && VacantPage.TranslatePoint(default, ReaderArea) is { } vacantOrigin)
        {
            var vacant = new PageTurnSurface(null, new Rect(vacantOrigin, VacantPage.Bounds.Size), default);
            if (Grid.GetColumn(PageImage) == 1)
            { PageTurnEffect.CurrentRight = Capture(PageImage); PageTurnEffect.CurrentLeft = vacant; }
            else PageTurnEffect.CurrentRight = vacant;
        }
        else if (!SecondPageImage.IsVisible && SplitTurnPage(bitmap, displayedDoublePage))
        {
            var full = PageTurnEffect.CurrentLeft;
            PageTurnEffect.CurrentLeft = PageTurnOverlay.HalfSurface(full, true);
            PageTurnEffect.CurrentRight = PageTurnOverlay.HalfSurface(full, false);
        }
        PageTurnEffect.FixedGeometry = reading.MixedLayout is not null;
        PageTurnEffect.Spine = PageTurnEffect.CurrentRight is { } currentRight
            ? (PageTurnEffect.CurrentLeft.Bounds.Right + currentRight.Bounds.Left) / 2 : ReaderArea.Bounds.Width / 2;
        PositionReadingLoadingIndicator();
        if (ReaderArea.Background is { } background) PageTurnEffect.PageBackground = background;
        PageTurnEffect.UseCurrentImageForPreview = showCurrentPreview;
        PageTurnEffect.Progress = 0;
        turnPhase = 0;
        PageTurnEffect.IsVisible = true;
        try
        {
            await pageTurns.RunAsync(owner, (raw, eased) =>
            {
                if (showCurrentPreview && !PageTurnEffect.ContentReady
                    && !turnWaitingForQuiet && turnContentPrepared) PublishTurnContent();
                turnPhase = raw;
                PageTurnEffect.Progress = eased;
                // Decode/quiet waiting never creates another visual turn.
                if (raw >= 1 && turnContentPrepared && !turnWaitingForQuiet) PublishTurnContent();
            });
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (pageTurns.IsCurrent(owner))
            {
                if (token.IsCancellationRequested)
                    HidePageTurn();
                else
                {
                    PageTurnEffect.Progress = 1;
                    ReadingLoadingIndicator.IsVisible = !PageTurnEffect.ContentReady;
                }
            }
        }
    }

    private void PrepareTurnContent(LazyCat.Services.PageBitmapLease?[] pages)
    {
        var first = pages[0]?.Bitmap;
        var second = pages.Length == 2 ? pages[1]?.Bitmap : null;
        var viewport = zoomMode == ReadingZoomMode.FitWindow ? ReaderArea.Bounds.Size : ReadingViewport;
        var vacantLeaf = reading.DoublePage && pages.Length == 1 && reading.MixedLayout?.IsSideLeaf(reading.Index) == true;
        var twoLeaves = pages.Length == 2 || vacantLeaf;
        var gap = twoLeaves ? 8 : 0;
        var layout = LayoutReadingPages(first, second, zoomMode, viewport.Width, viewport.Height, RenderScaling, gap,
            customZoomFactor, pageRotation, vacantLeaf);
        var width = ReadingSpreadWidth(layout, gap, twoLeaves);
        var slot = twoLeaves ? Math.Max(layout.FirstWidth, layout.SecondWidth) : layout.FirstWidth;
        var leftward = FixedPagesLeftward;
        var x = width > viewport.Width ? leftward ? viewport.Width - width : 0 : (viewport.Width - width) / 2;
        var y = Math.Max(0, (viewport.Height - layout.Height) / 2);
        var firstBounds = new Rect(x + (twoLeaves ? leftward ? slot + gap : slot - layout.FirstWidth : 0),
            y + (layout.Height - layout.FirstHeight) / 2, layout.FirstWidth, layout.FirstHeight);
        var secondBounds = new Rect(x + (leftward ? slot - layout.SecondWidth : slot + gap),
            y + (layout.Height - layout.SecondHeight) / 2, layout.SecondWidth, layout.SecondHeight);
        PageTurnEffect.IncomingLeft = leftward && twoLeaves ? second : first;
        PageTurnEffect.IncomingRight = twoLeaves ? leftward ? first : second : null;
        PageTurnEffect.IncomingLeftBounds = leftward && twoLeaves ? secondBounds : firstBounds;
        PageTurnEffect.IncomingRightBounds = leftward ? firstBounds : secondBounds;
        PageTurnEffect.IncomingTwoLeaves = twoLeaves;
        PageTurnEffect.IncomingLeftRegion = PageTurnEffect.IncomingRightRegion = null;
        if (!twoLeaves && SplitTurnPage(first, reading.DoublePage))
        {
            var surface = new PageTurnSurface(first, firstBounds, first is null ? default : new Rect(first.Size));
            var left = PageTurnOverlay.HalfSurface(surface, true);
            var right = PageTurnOverlay.HalfSurface(surface, false);
            PageTurnEffect.IncomingLeft = PageTurnEffect.IncomingRight = first;
            PageTurnEffect.IncomingLeftBounds = left.Bounds; PageTurnEffect.IncomingRightBounds = right.Bounds;
            PageTurnEffect.IncomingLeftRegion = left.SourceRegion; PageTurnEffect.IncomingRightRegion = right.SourceRegion;
            PageTurnEffect.IncomingTwoLeaves = true;
        }
        turnContentPrepared = true;
        if (turnPhase >= 1 && !turnWaitingForQuiet) PublishTurnContent();
        PageTurnEffect.InvalidateVisual();
    }

    private void PublishTurnContent()
    {
        PageTurnEffect.ContentReady = true;
        ReadingLoadingIndicator.IsVisible = false;
    }

    private void PositionReadingLoadingIndicator()
    {
        var board = PageTurnEffect.CurrentLeft.Bounds;
        if (PageTurnEffect.CurrentRight is { } right) board = board.Union(right.Bounds);
        if (board.Width <= 0 || board.Height <= 0) board = new Rect(ReaderArea.Bounds.Size);
        ReadingLoadingText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var hintHeight = ReadingLoadingText.DesiredSize.Height + ReadingLoadingIndicator.Padding.Top + ReadingLoadingIndicator.Padding.Bottom;
        var hintCenterY = Math.Max(board.Top + hintHeight / 2, board.Bottom - 16 - hintHeight / 2);
        // Anchor the hint inside the sheet's bottom edge with a little breathing room.
        ReadingLoadingIndicator.RenderTransform = new TranslateTransform(
            board.Center.X - ReaderArea.Bounds.Width / 2,
            hintCenterY - ReaderArea.Bounds.Height / 2);
    }

    private void GoToReadingPage(int target)
    {
        if(!ReaderInteraction.CanNavigate)return;
        if (IsEpub) { _ = EpubView.JumpBookPageAsync(target); return; }
        PausePlayback();
        if (!ImageViewer.IsVisible) return;
        if (IsFixedPageStrip)
        {
            if (target < 0 || target >= reading.Pages.Count || !IsLocalWindowsMedia(reading.Pages[target]))
            { PageStrip.Jump(target); return; }
            ClosePageStrip();
        }
        CancelMixedNavigation();
        var oldSpread = reading.SpreadStart;
        var oldIndex = reading.Index;
        reading.RestartPairingAt(target);
        if (!reading.MoveTo(target)) { ShowPage(); return; }
        if (oldSpread == reading.SpreadStart) ShowPage();
        else QueuePageTurn(reading.Index > oldIndex ? 1 : -1);
    }
}
