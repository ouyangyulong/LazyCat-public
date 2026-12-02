using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LazyCat.Core;
using LazyCat.Services;
using Avalonia.Platform.Storage;

namespace LazyCat;

public partial class MainWindow
{
    private bool sidebarFloating;
    private bool propertiesFloating;
    private bool sidebarIconsOnly;
    private bool sidebarChromeReady;
    private bool floatingSidebarShown;
    private bool floatingPropertiesShown;
    private bool NavigationPanelVisible => sidebarVisible && (!sidebarFloating || floatingSidebarShown);
    private bool PropertiesPanelVisible => sidebarVisible && PropertiesPanel.IsVisible && (!propertiesFloating || floatingPropertiesShown);
    private bool AnySidebarPanelVisible => NavigationPanelVisible || PropertiesPanelVisible;
    private bool UseFloatingSidebarHost => sidebarFloating && NavigationPanelVisible;
    private readonly DispatcherTimer sidebarDismissTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly Popup sidebarFloatPopup = new();
    private readonly Popup propertiesFloatPopup = new();
    private readonly LatestWorkQueue sidebarLayoutWork = new();
    private Window? sidebarSettingsWindow;
    private bool HasPinnedSidebar => sidebarVisible && (!sidebarFloating || PropertiesPanel.IsVisible && !propertiesFloating);

    private void InitializeSidebarChrome()
    {
        foreach (var popup in new[] { sidebarFloatPopup, propertiesFloatPopup })
        {
            popup.PlacementTarget = SidebarRail;
            popup.Placement = PlacementMode.RightEdgeAlignedTop;
            popup.ShouldUseOverlayLayer = false; // Native EPUB/media surfaces must remain below floating navigation.
            popup.IsLightDismissEnabled = false;
            popup.TakesFocusFromNativeControl = false;
            popup.WindowManagerAddShadowHint = true;
            ContentGrid.Children.Add(popup);
            WindowsPopupOrder.FollowOwner(popup);
        }
        foreach (var region in new Control[] { SidebarRail, SidebarHost, PropertiesCard, SidebarPropertiesButton })
        {
            region.PointerEntered += (_, _) => ScheduleSidebarHideCheck();
            region.PointerExited += (_, _) => ScheduleSidebarHideCheck();
        }
        foreach (var button in new[] { SidebarFilesButton, SidebarContentsButton, SidebarBookmarksButton, SidebarPropertiesButton, SidebarThemeButton, SidebarSettingsButton })
            if (button.Content is StackPanel content)
                foreach (var glyph in content.Children.OfType<Avalonia.Controls.Shapes.Path>())
                    glyph.SizeChanged += (_, _) => CenterSidebarIconGeometry(glyph);
        sidebarDismissTimer.Tick += (_, _) => HideFloatingPanelsIfOutside();
        Deactivated += (_, _) => ScheduleSidebarHideCheck();
        sidebarChromeReady = true;
        Opened += (_, _) => UpdateSidebarPopupBounds();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty || e.Property == IsVisibleProperty) UpdateSidebarPopupBounds();
        };
        ContentGrid.SizeChanged += (_, _) => UpdateSidebarPopupBounds();
        SidebarRail.LayoutUpdated += (_, _) => UpdateSidebarSelectionSeam();
        Closed += (_, _) =>
        {
            sidebarDismissTimer.Stop();
            sidebarLayoutWork.Dispose();
            sidebarFloatPopup.IsOpen = propertiesFloatPopup.IsOpen = false;
            sidebarFloatPopup.Child = propertiesFloatPopup.Child = null;
        };
    }

    private void ApplySidebarPresentation()
    {
        if (!sidebarChromeReady) return;
        var floatingProperties = propertiesFloating && !UseFloatingSidebarHost;
        if (floatingProperties && !ReferenceEquals(propertiesFloatPopup.Child, PropertiesCard))
        {
            SidebarHost.Children.Remove(PropertiesCard);
            propertiesFloatPopup.Child = PropertiesCard;
        }
        else if (!floatingProperties && ReferenceEquals(propertiesFloatPopup.Child, PropertiesCard))
        {
            propertiesFloatPopup.IsOpen = false;
            propertiesFloatPopup.Child = null;
            SidebarHost.Children.Add(PropertiesCard);
        }
        if (UseFloatingSidebarHost && !ReferenceEquals(sidebarFloatPopup.Child, SidebarHost))
        {
            SidebarShell.Children.Remove(SidebarHost);
            sidebarFloatPopup.Child = SidebarHost;
        }
        else if (!UseFloatingSidebarHost && ReferenceEquals(sidebarFloatPopup.Child, SidebarHost))
        {
            sidebarFloatPopup.IsOpen = false;
            sidebarFloatPopup.Child = null;
            SidebarShell.Children.Add(SidebarHost);
        }
        SidebarHost.Width = UseFloatingSidebarHost ? Math.Max(300, sidebarWidth - SidebarRailWidth) : double.NaN;
        SidebarHost.Height = UseFloatingSidebarHost ? Math.Max(1, ContentGrid.Bounds.Height) : double.NaN;
        foreach (var button in new[] { SidebarFilesButton, SidebarContentsButton, SidebarBookmarksButton,
                     SidebarPropertiesButton, SidebarThemeButton, SidebarSettingsButton })
        {
            var index = button.Classes.Contains("index-tab");
            button.Width = index ? SidebarRailWidth : SidebarRailWidth - 8;
            button.Height = index ? 88 : 62;
            if (button.Content is StackPanel content)
            {
                foreach (var text in content.Children.OfType<TextBlock>()) text.IsVisible = !sidebarIconsOnly;
                foreach (var glyph in content.Children.OfType<Avalonia.Controls.Shapes.Path>()) CenterSidebarIconGeometry(glyph);
            }
        }
        SidebarExpandButton.Width = 40;
        UpdateSidebarPins();
        UpdateSidebarPopupBounds();
    }

    private void UpdateSidebarPopupBounds()
    {
        if (!sidebarChromeReady || ContentGrid.Bounds.Height <= 0) return;
        var height = ContentGrid.Bounds.Height;
        var availableWidth = Math.Max(1, ContentGrid.Bounds.Width - SidebarRailWidth);
        var width = Math.Clamp(sidebarWidth - SidebarRailWidth, Math.Min(300, availableWidth), availableWidth);
        var navigationReserve = NavigationPanelVisible && !propertiesFloating
            ? 30 + WindowLayoutMetrics.MinimumNavigationHeight + FolderTree.Margin.Top + FolderTree.Margin.Bottom : 0;
        PropertiesCard.Height = Math.Min(propertiesHeight, Math.Max(0, height - navigationReserve));
        // Fixed properties must leave the tree's final rows reachable by scrolling.
        // The outer navigation host retains its full size; only its inner viewport reserves the overlay.
        SidebarTabs.Padding = new Thickness(0, 0, 0, PropertiesPanelVisible && !propertiesFloating ? PropertiesCard.Height : 0);
        sidebarFloatPopup.Width = width;
        sidebarFloatPopup.Height = height;
        if (UseFloatingSidebarHost) { SidebarHost.Width = width; SidebarHost.Height = height; }
        propertiesFloatPopup.Width = width;
        propertiesFloatPopup.Height = PropertiesCard.Height;
        propertiesFloatPopup.VerticalOffset = Math.Max(0, height - PropertiesCard.Height);
        var open = sidebarVisible && IsVisible && sidebarSettingsWindow is null && WindowState != WindowState.Minimized;
        sidebarFloatPopup.IsOpen = open && UseFloatingSidebarHost;
        propertiesFloatPopup.IsOpen = open && !UseFloatingSidebarHost && propertiesFloating && PropertiesPanelVisible;
        PropertiesPanel.SetFolderSizeVisibility(PropertiesPanelVisible && IsVisible && WindowState != WindowState.Minimized
            && (!propertiesFloating || open));
    }

    private Task ApplySidebarOptionsAsync(bool floating, bool floatingProperties, bool iconsOnly) => sidebarLayoutWork.Replace(_ =>
    {
        if (!ReaderInteraction.CanChangeLayout) return Task.CompletedTask;
        // A fixed inspector is part of the fixed navigation column.
        if (!floatingProperties) floating = false;
        RememberSidebarSizes();
        if (sidebarFloating != floating) floatingSidebarShown = false;
        if (propertiesFloating != floatingProperties) floatingPropertiesShown = false;
        sidebarFloating = floating;
        propertiesFloating = floatingProperties;
        sidebarIconsOnly = iconsOnly;
        // Do not capture the old reserved column a second time after changing modes/rail width.
        SidebarSplitter.IsVisible = false;
        UpdateSidebarLayout(); UpdateMenuState(); SaveWindowPreferences();
        return Task.CompletedTask;
    });

    private static void CenterSidebarIconGeometry(Avalonia.Controls.Shapes.Path glyph)
    {
        if (glyph.Stretch != Stretch.Uniform || glyph.Data is null || !double.IsFinite(glyph.Width) || !double.IsFinite(glyph.Height)) return;
        var bounds = glyph.Data.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var scale = Math.Min(glyph.Width / bounds.Width, glyph.Height / bounds.Height);
        // Uniform keeps the original visible size but leaves any spare width on the right.
        // Translate that unchanged outline into the center of its existing icon box.
        var offset = (glyph.Width - bounds.Width * scale) / 2;
        if (glyph.RenderTransform is not TranslateTransform transform || Math.Abs(transform.X - offset) > .001)
            glyph.RenderTransform = new TranslateTransform(offset, 0);
    }

    private void UpdateSidebarSelectionSeam()
    {
        if (!sidebarChromeReady) return;
        var selected = new[] { SidebarFilesButton, SidebarContentsButton, SidebarBookmarksButton }
            .FirstOrDefault(button => button.Classes.Contains("active"));
        var top = selected?.TranslatePoint(default, SidebarRail)?.Y ?? 0;
        var viewportTop = SidebarIndexScroller.TranslatePoint(default, SidebarRail)?.Y ?? 0;
        var start = Math.Max(top, viewportTop);
        var end = Math.Min(top + (selected?.Bounds.Height ?? 0), viewportTop + SidebarIndexScroller.Bounds.Height);
        var gap = selected is null ? 0 : Math.Max(0, end - start);
        SidebarLineTop.Height = gap <= 0 ? 0 : Math.Clamp(start, 0, SidebarRail.Bounds.Height);
        SidebarLineGap.Height = gap;
    }

    private void UpdateSidebarPins()
    {
        foreach (var (button, floating, label) in new[] { (SidebarPinButton, sidebarFloating, "侧栏"), (PropertiesPinButton, propertiesFloating, "属性栏") })
        {
            button.IsChecked = !floating;

            if (button.Content is Control glyph)
            {
                glyph.RenderTransformOrigin = RelativePoint.Center;
                glyph.RenderTransform = new RotateTransform(floating ? 45 : 0);
            }
        }
    }

    private async void SidebarPinClick(object? sender, RoutedEventArgs e)
    {
        if (!ReaderInteraction.CanChangeLayout) { UpdateSidebarPins(); return; }
        var nav = ReferenceEquals(sender, SidebarPinButton) ? SidebarPinButton.IsChecked != true : sidebarFloating;
        var properties = ReferenceEquals(sender, PropertiesPinButton) ? PropertiesPinButton.IsChecked != true : propertiesFloating;
        if (ReferenceEquals(sender, SidebarPinButton) && nav) properties = true;
        if (ReferenceEquals(sender, PropertiesPinButton) && !properties) nav = false;
        var focus = CaptureReaderFocus();
        try { await ApplySidebarOptionsAsync(nav, properties, sidebarIconsOnly); }
        finally { await RestoreReaderFocusAsync(focus); }
    }

    private void ScheduleSidebarHideCheck()
    {
        sidebarDismissTimer.Stop();
        if (floatingSidebarShown || floatingPropertiesShown) sidebarDismissTimer.Start();
    }

    private void HideFloatingPanelsIfOutside()
    {
        sidebarDismissTimer.Stop();
        if (sidebarSettingsWindow is not null) return;
        if (!ReaderInteraction.CanChangeLayout) { ScheduleSidebarHideCheck(); return; }
        DismissFloatingPanels(SidebarRail.IsPointerOver || SidebarHost.IsEffectivelyVisible && SidebarHost.IsPointerOver,
            SidebarPropertiesButton.IsPointerOver || PropertiesCard.IsEffectivelyVisible && PropertiesCard.IsPointerOver);
    }

    private void DismissFloatingPanels(bool inNavigation, bool inProperties)
    {
        if (!ReaderInteraction.CanChangeLayout) return;
        var changed = false;
        if (sidebarFloating && floatingSidebarShown && !inNavigation) { floatingSidebarShown = false; changed = true; }
        if (propertiesFloating && floatingPropertiesShown && !inProperties) { floatingPropertiesShown = false; changed = true; }
        if (changed) { UpdateSidebarLayout(); UpdateMenuState(); }
    }

    private async void SidebarSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (!ReaderInteraction.CanChangeLayout || sidebarSettingsWindow is not null) return;
        PausePlayback(); CancelReadingPan();
        var focus = CaptureReaderFocus();
        var panel = new LazyCat.Controls.PreviewSettingsPanel();
        panel.ChangePreviewCacheLocationButton.IsVisible = !previewCacheSettings.UsesFixedDirectory;
        string Location() => previewDiskCache?.DirectoryPath ?? previewCacheOptions.CacheDirectory ?? LazyCat.Services.ThumbnailDiskCache.DefaultDirectory;
        panel.Initialize(new(FileList.ThumbnailWidth, FileList.ThumbnailHeight), previewCacheOptions, Location());
        var editingAppearance=false;
        void BeginAppearanceEdit()
        {
            if(editingAppearance)return;
            if(IsText){TextView.BeginAppearanceEdit();editingAppearance=true;}
            else if(IsEpub){EpubView.BeginAppearanceEdit();editingAppearance=true;}
        }
        void EndAppearanceEdit()
        {
            if (!editingAppearance) return;
            editingAppearance = false;
            if (IsText) TextView.EndAppearanceEdit();
            else if (IsEpub) EpubView.EndAppearanceEdit();
        }
        panel.TypographyOpened+=BeginAppearanceEdit;
        var pendingPageLayout = TextView.Surface.Appearance;
        var appliedVertical = pendingPageLayout.Vertical;
        panel.InitializePageLayout(() => pendingPageLayout);
        var pendingReadingPreferences = readingPreferences;
        var pageSettings = ActiveReaderSession?.PageSettings ?? new(ReadingSettingsKind.Defaults, SourcePageLabels: true);
        var displayedPreferences = pageSettings.Kind == ReadingSettingsKind.FixedPages
            && !pendingReadingPreferences.HorizontalLeft.HasValue && FixedPagesLeftward
            ? pendingReadingPreferences with { HorizontalLeft = true } : pendingReadingPreferences;
        panel.InitializeReadingPreferences(displayedPreferences, pageSettings);
        panel.InitializeTypography(() => TextView.Surface.Appearance);
        panel.InitializeEncoding(IsText && TextView.Document is { } text
            ? text.EncodingChoice : textEncodingSettings.Load());
        panel.TypographyChanged+=settings=>
        {
            if(!ReaderInteraction.CanAdjustAppearance)return;
            BeginAppearanceEdit();
            TextView.SetAppearance(settings.WithPageLayout(TextView.Surface.Appearance) with { PageMargin = settings.PageMargin });
            if (IsEpub) EpubView.SetAppearance(settings.WithPageLayout(EpubView.Appearance) with { PageMargin = settings.PageMargin }, userEdit: !panel.TypographyPanel!.IsResetting);
        };
        using var saves = new LatestWorkQueue();
        using var encodingChanges = new LatestWorkQueue();
        using var turnStyleSaves = new LatestWorkQueue();
        using var readingModeChanges = new LatestWorkQueue();
        var busy = false;
        var choosingFolder = false;
        Task operation = Task.CompletedTask;
        var dialog = new Window { Title = "设置", Width = LazyCat.Controls.PreviewSettingsPanel.DialogWidth, MinWidth = LazyCat.Controls.PreviewSettingsPanel.DialogWidth, MinHeight = 300, MaxHeight = 600,
            CanResize = false, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        sidebarSettingsWindow = dialog; UpdateSidebarPopupBounds();

        Task ApplyPageChoicesAsync() => readingModeChanges.Replace(async pending =>
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(pending, windowCancellation.Token);
            var preferences = pendingReadingPreferences;
            var reader = ActiveReaderSession;
            var changeMode = preferences != readingPreferences || appliedVertical != pendingPageLayout.Vertical;
            if (changeMode || !ReaderInteraction.CanAdjustAppearance) EndAppearanceEdit();
            if (reader is not null) await reader.WaitForLayoutAsync(lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            var current = TextView.Surface.Appearance;
            var layout = pendingPageLayout with { PageMargin = current.PageMargin };
            if (current != current.WithPageLayout(layout))
            {
                if (!changeMode) BeginAppearanceEdit();
                ApplyReadingPageLayout(layout);
            }
            if (!changeMode) return;
            if (reader is not null) await reader.WaitForLayoutAsync(lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            await ApplyReadingPreferencesAsync(preferences);
            appliedVertical = layout.Vertical;
        });

        panel.PageLayoutChanged += async settings =>
        {
            pendingPageLayout = settings;
            try { await ApplyPageChoicesAsync(); }
            catch (OperationCanceledException) when (windowCancellation.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            { panel.Notice("页面排版未能应用。"); }
        };
        panel.ReadingPreferencesChanged += async preferences =>
        {
            if (preferences == pendingReadingPreferences) return;
            pendingReadingPreferences = preferences;
            try
            {
                var apply = ApplyPageChoicesAsync();
                var save = turnStyleSaves.Replace(token => Task.Run(() => pageTurnStyles.Save(preferences, token), token));
                await Task.WhenAll(apply, save);
            }
            catch (OperationCanceledException) when (windowCancellation.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                panel.Notice("阅读设置未能应用或保存。");
            }
        };
        panel.EncodingChanged += async choice =>
        {
            try
            {
                await encodingChanges.Replace(async _ =>
                {
                    if (IsText && !await ReopenTextEncodingAsync(choice, fromSettings: true))
                    {
                        panel.SetEncodingChoice(TextView.Document?.EncodingChoice ?? textEncodingSettings.Load());
                        panel.Notice("无法切换 TXT 编码，请重新选择。");
                        return;
                    }
                    await Task.Run(() => textEncodingSettings.Save(choice));
                    panel.Notice(null);
                });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            { panel.Notice("TXT 编码已应用，但暂未保存到本机。"); }
        };
        async Task SaveLiveAsync(bool dimensionChanged)
        {
            if (busy) return;
            var dimensions = new ThumbnailDimensions((int)(panel.WidthChoice.Value ?? FileList.ThumbnailWidth), (int)(panel.HeightChoice.Value ?? FileList.ThumbnailHeight));
            if (!dimensions.IsValid)
            {
                if (dimensionChanged) return;
                dimensions = new(FileList.ThumbnailWidth, FileList.ThumbnailHeight);
            }
            var options = new PreviewCacheSettings(panel.ConcurrentLoads, panel.CapacityMiB, previewCacheOptions.CacheDirectory);
            if (dimensionChanged)
            {
                FileList.SetThumbnailDimensions(dimensions); UpdateThumbnailResolution();
                ThumbnailSizeMenu.Items.Clear(); PopulateThumbnailSizeMenu(ThumbnailSizeMenu); UpdateMenuState();
            }
            panel.Notice(null);
            try
            {
                await saves.Replace(async _ =>
                {
                    await ApplyPreviewCacheSettingsAsync(options);
                    if (FileList.ThumbnailSize == ThumbnailSize.Custom) await Task.Run(() => thumbnailSettings.SaveDimensions(dimensions));
                });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            { if (dialog.IsVisible) panel.Notice("部分更改未能保存或完成，请重新调整后重试。"); }
        }
        async Task RunAsync(Func<Task> action)
        {
            busy = true; panel.SetBusy(true); panel.Notice(null);
            try { await saves.WhenIdle; if (!windowCancellation.IsCancellationRequested) await action(); }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            { if (dialog.IsVisible) panel.Notice("操作未能完成，请检查缓存位置后重试。"); }
            finally { busy = false; panel.SetLocation(Location()); panel.SetBusy(false); }
        }
        panel.Changed += dimensionChanged => _ = SaveLiveAsync(dimensionChanged);
        panel.ClearRequested += () => { if (!busy) operation = RunAsync(ClearPreviewCacheAsync); };
        panel.OpenLocationRequested += () => { if (!busy) operation = RunAsync(OpenPreviewCacheDirectoryAsync); };
        panel.LocationRequested += () =>
        {
            if (busy) return;
            operation = RunAsync(async () =>
            {
                if (!dialog.IsVisible || windowCancellation.IsCancellationRequested) return;
                IReadOnlyList<Avalonia.Platform.Storage.IStorageFolder> folders;
                choosingFolder = true;
                try
                {
                    folders = await dialog.StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
                    { Title = "选择缓存位置", AllowMultiple = false });
                }
                finally { choosingFolder = false; }
                var selected = folders.FirstOrDefault()?.TryGetLocalPath();
                if (selected is null || windowCancellation.IsCancellationRequested) return;
                var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(selected));
                var target = LazyCat.Core.FileOrdering.PathComparer.Equals(full, Location()) || System.IO.Path.GetFileName(full) == "LazyCat-Previews-v1"
                    ? full : System.IO.Path.Combine(full, "LazyCat-Previews-v1");
                await ApplyPreviewCacheSettingsAsync(previewCacheOptions with { CacheDirectory = target });
            });
        };
        void HandleSettingsKey(object? sender, KeyEventArgs args)
        {
            if (choosingFolder || !dialog.IsVisible) return;
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                var menu = panel.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(control => control.IsDropDownOpen);
                if (menu is not null) menu.IsDropDownOpen = false;
                else dialog.Close();
            }
            else if (ReferenceEquals(sender, this)) args.Handled = true;
        }
        dialog.AddHandler(KeyDownEvent, HandleSettingsKey, RoutingStrategies.Tunnel);

        void SettingsOutsidePress(object? _, PointerPressedEventArgs args)
        {
            if (choosingFolder || args.Source is Avalonia.Visual source && ReferenceEquals(source.GetVisualRoot(), dialog)
                || !ShowSettingsCloseHint()) return;
            args.Handled = true;
        }
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) => closed.TrySetResult();
        AddHandler(PointerPressedEvent, SettingsOutsidePress, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, HandleSettingsKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        try
        {
            dialog.Show(this);
            await closed.Task;
        }
        finally
        {
            RemoveHandler(PointerPressedEvent, SettingsOutsidePress);
            RemoveHandler(KeyDownEvent, HandleSettingsKey);
            try { await Task.WhenAll(saves.WhenIdle, operation, encodingChanges.WhenIdle, turnStyleSaves.WhenIdle, readingModeChanges.WhenIdle); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { System.Diagnostics.Trace.WriteLine(error); }
            catch (OperationCanceledException) when (windowCancellation.IsCancellationRequested) { }
            EndAppearanceEdit();
            sidebarSettingsWindow = null;
            if (IsVisible) { UpdateSidebarLayout(); _ = RestoreReaderFocusAsync(focus); }
        }
    }
    private bool ShowSettingsCloseHint()
    {
        if (sidebarSettingsWindow is not { IsVisible: true, Content: ScrollViewer { Content: LazyCat.Controls.PreviewSettingsPanel panel } } dialog)
            return false;
        LazyCat.Controls.FloatingNotice.Show(panel, "按 ESC 关闭设置面板", TimeSpan.FromSeconds(3), inverse: true);
        dialog.Activate();
        return true;
    }

}
