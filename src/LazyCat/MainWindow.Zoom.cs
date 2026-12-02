using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private ReadingZoomMode zoomMode = ReadingZoomMode.FitWindow;
    private ReadingZoomMode displayedZoomMode = ReadingZoomMode.FitWindow;
    private double customZoomFactor = 1;
    private double displayedZoomFactor = 1;
    private bool zoomPercentEditing;
    private ContentLocation? zoomPage;
    private int pageRotation;
    private int displayedRotation;
    private bool pageFlipHorizontal;
    private bool pageFlipVertical;

    private bool CanRotatePage => !IsEpub && !IsText && !IsStaticMediaReading && ImageViewer.IsVisible && !reading.DoublePage && bitmap is not null
        && !FilePlaceholderPages.IsPlaceholder(bitmap)
        && !ReadingLoadingIndicator.IsVisible && !PageTurnEffect.IsVisible && !turnWaitingForQuiet
        && !windowCancellation.IsCancellationRequested;

    private void RotatePage(int delta)
    {
        if (!CanRotatePage) return;
        pageRotation = (pageRotation + delta + 360) % 360;
        // Keep subsequent rotations relative to the currently displayed picture.
        if (delta % 180 != 0) (pageFlipHorizontal, pageFlipVertical) = (pageFlipVertical, pageFlipHorizontal);
        RefreshPageTransform();
    }

    private void RefreshPageTransform()
    {
        PausePlayback();
        CancelReadingPan();
        ApplyPageRotation();
        UpdateImageSize();
        ResetReadingScroll(pageRequest);
        ShowPageCore(true);
    }

    private void ApplyPageRotation()
    {
        displayedRotation = pageRotation;
        var current = animatedFirstFrame ?? bitmap;
        PageImage.Source = current is null || displayedRotation == 0 && !pageFlipHorizontal && !pageFlipVertical
            ? current : new RotatedPageImage(current, displayedRotation, pageFlipHorizontal, pageFlipVertical);
    }

    private void RotateLeftClick(object? sender, RoutedEventArgs e) => RotatePage(-90);
    private void RotateRightClick(object? sender, RoutedEventArgs e) => RotatePage(90);
    private void RotateHalfClick(object? sender, RoutedEventArgs e) => RotatePage(180);
    private void ResetRotationClick(object? sender, RoutedEventArgs e)
    {
        if (!CanRotatePage) return;
        pageRotation = 0;
        pageFlipHorizontal = pageFlipVertical = false;
        RefreshPageTransform();
    }

    private void FlipHorizontalClick(object? sender, RoutedEventArgs e)
    {
        if (!CanRotatePage) return;
        pageFlipHorizontal = !pageFlipHorizontal;
        RefreshPageTransform();
    }

    private void FlipVerticalClick(object? sender, RoutedEventArgs e)
    {
        if (!CanRotatePage) return;
        pageFlipVertical = !pageFlipVertical;
        RefreshPageTransform();
    }

    private void PrepareReadingPageZoom()
    {
        if (reading.Current is not { } page) return;
        if (!ImageViewer.IsVisible || reading.DoublePage || zoomPage is null || !zoomPage.Matches(page.Location))
        {
            pageRotation = 0;
            pageFlipHorizontal = pageFlipVertical = false;
        }
        if (zoomPage is not null && !zoomPage.Matches(page.Location))
            zoomMode = ReadingZoomMode.FitWindow;
        zoomPage = page.Location;
    }

    private Size ReadingViewport => ImageViewer.Viewport is { Width: > 0, Height: > 0 } viewport
        ? viewport : ReaderArea.Bounds.Size;

    private void ApplyZoomMode(ReadingZoomMode mode)
    {
        zoomMode = mode;
        displayedZoomMode = mode;
        displayedZoomFactor = customZoomFactor;
        PageImage.Stretch = SecondPageImage.Stretch = mode == ReadingZoomMode.ActualSize ? Stretch.None : Stretch.Uniform;
        UpdateImageSize();
    }

    private void SelectZoomMode(ReadingZoomMode mode)
    {
        if(IsText||IsEpub||IsFixedPageStrip)return;
        PausePlayback();
        ApplyZoomMode(mode);
        if (ImageViewer.IsVisible) ShowPageCore(true);
        UpdateMenuState();
    }

    private PageDecodeSize GetPageDecodeSize()
    {
        var pdf = officePages is { IsPdf: true };
        if (zoomMode == ReadingZoomMode.ActualSize && !pdf || zoomMode == ReadingZoomMode.Custom && customZoomFactor >= 1 && !pdf) return default;
        static int Bucket(double pixels) => ReadingViewportGeometry.BucketPixels(pixels);
        if (zoomMode == ReadingZoomMode.Custom || pdf && zoomMode == ReadingZoomMode.ActualSize)
        {
            var first = DecodedPageInfo.Size(bitmap);
            var second = reading.DoublePage ? DecodedPageInfo.Size(secondBitmap) : default;
            if (first.Width <= 0 && second.Width <= 0) return default;
            var factor = zoomMode == ReadingZoomMode.ActualSize ? 1 : customZoomFactor;
            if (pdf) factor *= RenderScaling;
            return new(Bucket(Math.Max(first.Width, second.Width) * factor),
                Bucket(Math.Max(first.Height, second.Height) * factor));
        }
        var viewport = zoomMode != displayedZoomMode && zoomMode == ReadingZoomMode.FitWindow
            ? ReaderArea.Bounds.Size : ReadingViewport;
        var geometry=new ReadingViewportGeometry(viewport.Width,viewport.Height,RenderScaling);
        var size = new PageDecodeSize(zoomMode == ReadingZoomMode.FitHeight ? int.MaxValue : geometry.PixelWidth,
            zoomMode == ReadingZoomMode.FitWidth ? int.MaxValue : geometry.PixelHeight);
        return pageRotation is 90 or 270 ? new(size.Height, size.Width) : size;
    }

    private void UpdateImageSize()
    {
        if (IsText || IsEpub || IsFixedPageStrip) { UpdateZoomPercent(); return; }
        var twoLeaves = SecondPageImage.IsVisible || displayedSideLeaf;
        var gap = twoLeaves ? 8 : 0;
        var fixedPage = FilePlaceholderPages.IsPlaceholder(bitmap) || SecondPageImage.IsVisible && FilePlaceholderPages.IsPlaceholder(secondBitmap);
        PageSpread.ColumnSpacing = gap;
        // Reserve the perpendicular scrollbar using the unreserved reader bounds;
        // Auto here could oscillate around the fit threshold as the viewport shrinks.
        var full = LayoutReadingPages(bitmap, SecondPageImage.IsVisible ? secondBitmap : null, displayedZoomMode,
            ReaderArea.Bounds.Width, ReaderArea.Bounds.Height, RenderScaling, gap, displayedZoomFactor, displayedRotation, displayedSideLeaf);
        ImageViewer.HorizontalScrollBarVisibility = displayedZoomMode is ReadingZoomMode.ActualSize or ReadingZoomMode.Custom
            || fixedPage && ReadingSpreadWidth(full, gap, twoLeaves) > ReaderArea.Bounds.Width ? ScrollBarVisibility.Auto
            : displayedZoomMode == ReadingZoomMode.FitHeight && ReadingSpreadWidth(full, gap, twoLeaves) > ReaderArea.Bounds.Width + 0.5
                ? ScrollBarVisibility.Visible : ScrollBarVisibility.Disabled;
        ImageViewer.VerticalScrollBarVisibility = displayedZoomMode is ReadingZoomMode.ActualSize or ReadingZoomMode.Custom
            || fixedPage && full.Height > ReaderArea.Bounds.Height ? ScrollBarVisibility.Auto
            : displayedZoomMode == ReadingZoomMode.FitWidth && full.Height > ReaderArea.Bounds.Height + 0.5
                ? ScrollBarVisibility.Visible : ScrollBarVisibility.Disabled;
        var viewport = ReadingViewport;
        var layout = LayoutReadingPages(bitmap, SecondPageImage.IsVisible ? secondBitmap : null, displayedZoomMode,
            viewport.Width, viewport.Height, RenderScaling, gap, displayedZoomFactor, displayedRotation, displayedSideLeaf);
        PageImage.Width = layout.FirstWidth; PageImage.Height = layout.FirstHeight;
        SecondPageImage.Width = layout.SecondWidth; SecondPageImage.Height = layout.SecondHeight;
        VacantPage.Width = layout.SecondWidth; VacantPage.Height = layout.SecondHeight;
        var slot = twoLeaves ? Math.Max(layout.FirstWidth, layout.SecondWidth) : layout.FirstWidth;
        PageSpread.ColumnDefinitions[0].Width = new GridLength(slot);
        PageSpread.ColumnDefinitions[1].Width = new GridLength(twoLeaves ? slot : 0);
        PageImage.HorizontalAlignment = twoLeaves
            ? Grid.GetColumn(PageImage) == 0 ? Avalonia.Layout.HorizontalAlignment.Right : Avalonia.Layout.HorizontalAlignment.Left
            : Avalonia.Layout.HorizontalAlignment.Center;
        SecondPageImage.HorizontalAlignment = Grid.GetColumn(SecondPageImage) == 0
            ? Avalonia.Layout.HorizontalAlignment.Right : Avalonia.Layout.HorizontalAlignment.Left;
        VacantPage.HorizontalAlignment = Grid.GetColumn(VacantPage) == 0
            ? Avalonia.Layout.HorizontalAlignment.Right : Avalonia.Layout.HorizontalAlignment.Left;
        PageSpread.HorizontalAlignment = ReadingSpreadWidth(layout, gap, twoLeaves) > viewport.Width + 0.5
            ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Center;
        PageSpread.VerticalAlignment = layout.Height > viewport.Height + 0.5
            ? Avalonia.Layout.VerticalAlignment.Top : Avalonia.Layout.VerticalAlignment.Center;
        SecondPageImage.Stretch = PageImage.Stretch;
        UpdateZoomPercent();
    }

    private void UpdateZoomPercent()
    {
        if (ZoomPercentInput is null) return;
        if (IsEpub || IsText) { ZoomPercentInput.IsEnabled = ZoomPresetButton.IsEnabled = false; ZoomPercentInput.Text = "—"; return; }
        if (IsSpreadsheet)
        {
            ZoomPercentInput.IsEnabled = ZoomPresetButton.IsEnabled = SpreadsheetView.HasDocument;
            if (!zoomPercentEditing) ZoomPercentInput.Text = (SpreadsheetView.ZoomFactor * 100).ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) + "%";
            return;
        }
        var firstReal = bitmap is not null && !FilePlaceholderPages.IsPlaceholder(bitmap);
        var real = firstReal ? bitmap : FilePlaceholderPages.IsPlaceholder(secondBitmap) ? null : secondBitmap;
        ZoomPercentInput.IsEnabled = ZoomPresetButton.IsEnabled = ImageViewer.IsVisible && real is not null&&ReaderInteraction.CanChangeLayout;
        if (real is null) { if (!zoomPercentEditing) ZoomPercentInput.Text = "—"; return; }
        var size = DecodedPageInfo.Size(real);
        var pixels = firstReal && displayedRotation is 90 or 270 ? size.Height : size.Width;
        var width = firstReal ? PageImage.Width : SecondPageImage.Width;
        var percent = pixels > 0 && double.IsFinite(width) ? width * RenderScaling / pixels * 100 : 100;
        if (!zoomPercentEditing) ZoomPercentInput.Text = percent.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) + "%";
    }

    private void SetCustomZoom(double percent)
    {
        if(IsText||IsEpub)return;
        if (IsSpreadsheet)
        {
            zoomPercentEditing = false; SpreadsheetView.SetZoom(percent / 100); UpdateZoomPercent(); FocusPreview(); return;
        }
        if (!ImageViewer.IsVisible || (bitmap is null || FilePlaceholderPages.IsPlaceholder(bitmap))
            && (secondBitmap is null || FilePlaceholderPages.IsPlaceholder(secondBitmap))) return;
        zoomPercentEditing = false;
        customZoomFactor = percent / 100;
        SelectZoomMode(percent == 100 ? ReadingZoomMode.ActualSize : ReadingZoomMode.Custom);
        FocusPreview();
    }

    private void ZoomPresetsClick(object? sender, RoutedEventArgs e)
    {
        if(IsText||IsEpub)return;
        var menu = new ContextMenu();
        if (IsSpreadsheet)
        {
            var current = SpreadsheetView.ZoomFactor * 100;
            var active = new MenuItem { Header = current.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) + "%" };
            active.Click += (_, _) => SetCustomZoom(current);
            menu.Items.Add(active); menu.Items.Add(new Separator());
            foreach (var value in new[] { 50, 100, 200, 400, 800, 1600 })
            {
                var item = new MenuItem { Header = value + "%" };
                item.Click += (_, _) => SetCustomZoom(value); menu.Items.Add(item);
            }
            OpenZoomPresets(menu); return;
        }
        var first = DecodedPageInfo.Size(bitmap);
        if (displayedRotation is 90 or 270) first = new(first.Height, first.Width);
        var second = displayedSideLeaf ? first : SecondPageImage.IsVisible ? DecodedPageInfo.Size(secondBitmap) : default;
        var fit = LayoutReadingPages(bitmap, SecondPageImage.IsVisible ? secondBitmap : null, ReadingZoomMode.FitWindow,
            ReaderArea.Bounds.Width, ReaderArea.Bounds.Height, RenderScaling, SecondPageImage.IsVisible || displayedSideLeaf ? 8 : 0,
            rotation: displayedRotation, vacantLeaf: displayedSideLeaf);
        var fitPercent = first.Width > 0 ? fit.FirstWidth * RenderScaling / first.Width * 100
            : second.Width > 0 ? fit.SecondWidth * RenderScaling / second.Width * 100 : 100;
        var automatic = new MenuItem { Header = $"{fitPercent:0.##}%" };
        automatic.Click += (_, _) => { zoomPercentEditing = false; SelectZoomMode(ReadingZoomMode.FitWindow); FocusPreview(); };
        menu.Items.Add(automatic);
        menu.Items.Add(new Separator());
        foreach (var percent in new[] { 50, 100, 200, 400, 800, 1600 })
        {
            var item = new MenuItem { Header = percent + "%" };
            item.Click += (_, _) => SetCustomZoom(percent);
            menu.Items.Add(item);
        }
        OpenZoomPresets(menu);
    }
    private void OpenZoomPresets(ContextMenu menu)
    {
        menu.PlacementTarget = ZoomPercentInput;
        menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        menu.Bind(WidthProperty, new Avalonia.Data.Binding("Bounds.Width") { Source = ZoomPercentInput });
        menu.Padding = new Thickness(2, 4);
        menu.Resources["MenuInputGestureTextMargin"] = new Thickness(0);
        var headerTemplate = new FuncDataTemplate<string>((label, _) => new Viewbox
        {
            StretchDirection = StretchDirection.DownOnly,
            Child = new TextBlock { Text = label, FontSize = ZoomPercentInput.FontSize }
        });
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            item.Padding = new Thickness(2, 4);
            item.HeaderTemplate = headerTemplate;
        }
        ZoomPresetButton.ContextMenu?.Close();
        ZoomPresetButton.ContextMenu = menu;
        activeContextMenu?.Close(); activeContextMenu = menu;
        menu.Open(ZoomPresetButton);
    }

    private void ZoomPercentGotFocus(object? sender, GotFocusEventArgs e) => zoomPercentEditing = true;
    private void ZoomPercentLostFocus(object? sender, RoutedEventArgs e) { zoomPercentEditing = false; UpdateZoomPercent(); }
    private void ZoomPercentKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        { e.Handled = true; zoomPercentEditing = false; UpdateZoomPercent(); FocusPreview(); return; }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        var text = (ZoomPercentInput.Text ?? "").Trim().TrimEnd('%', '％').Trim();
        var maximum = IsText ? 300 : 1600;
        if (!double.TryParse(text, System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.CurrentCulture, out var percent) || !double.IsFinite(percent) || percent < 50 || percent > maximum)
        { StatusText.Text = $"请输入 50%–{maximum}% 之间的缩放倍率。"; return; }
        SetCustomZoom(percent);
    }

    private bool HasCenteredReadingSpine => SecondPageImage.IsVisible || displayedSideLeaf || SplitTurnPage(bitmap, displayedDoublePage);

    private void CenterReadingSpineAfterViewportChange()
    {
        if (!ImageViewer.IsVisible || !HasCenteredReadingSpine) return;
        var request = pageRequest;
        Dispatcher.UIThread.Post(() =>
        {
            if (request != pageRequest || !ImageViewer.IsVisible || !HasCenteredReadingSpine || windowCancellation.IsCancellationRequested) return;
            ImageViewer.UpdateLayout();
            ImageViewer.Offset = new Vector(Math.Max(0, ImageViewer.Extent.Width - ImageViewer.Viewport.Width) / 2, ImageViewer.Offset.Y);
        }, DispatcherPriority.Loaded);
    }

    private void ResetReadingScroll(int request) => Dispatcher.UIThread.Post(() =>
    {
        if (request != pageRequest || !ImageViewer.IsVisible || windowCancellation.IsCancellationRequested) return;
        ImageViewer.UpdateLayout();
        var overflow = Math.Max(0, ImageViewer.Extent.Width - ImageViewer.Viewport.Width);
        ImageViewer.Offset = new Vector(HasCenteredReadingSpine ? overflow / 2 : FixedPagesLeftward ? overflow : 0, 0);
    }, DispatcherPriority.Loaded);

    private void FitHeightClick(object? sender, RoutedEventArgs e) => SelectZoomMode(ReadingZoomMode.FitHeight);
    private void FitWidthClick(object? sender, RoutedEventArgs e) => SelectZoomMode(ReadingZoomMode.FitWidth);
}
