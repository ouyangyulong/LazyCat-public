using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow : Window
{
    private readonly ContentSources sources = new(new ZipContentSource(), new RarSevenZipContentSource(), new TarContentSource(), new LocalContentSource());
    private IReadOnlyList<ContentItem> directoryReadingItems = Array.Empty<ContentItem>();
    private readonly ReadingSession reading = new() { MixedPages = true };
    private (int Index, int Start, int End, int Count)? displayedPageNumbers;
    private ContentSortOptions sortOptions = new();
    private ContentGroupField groupField;
    private bool groupDescending;
    private readonly IAccessErrorPresenter accessErrors;
    private Exception? lastDirectoryError;
    private readonly HashSet<FolderNode> programmaticExpansions = new();
    private readonly Dictionary<FolderNode, int> reportedTreeFailures = new();
    private readonly IContentSearchService searches;
    private CancellationTokenSource? searchCancellation;
    private int searchRequest;
    private CancellationTokenSource? searchInputCancellation;
    private string observedSearchInput = "";
    private bool searchBusy;
    private string? searchStatusMessage;
    private bool searchView;
    private string? activeSearchText;
    private string searchViewSummary = "";
    private readonly IPageDecoder decoder;
    private readonly ReadingArchiveLock readingArchiveLock = new();
    private readonly VisibleThumbnailLoader thumbnailLoader;
    private readonly IPlatformFileLauncher launcher = new PlatformFileLauncher();
    private Bitmap? bitmap;
    private Bitmap? secondBitmap;
    private PageBitmapLease? bitmapLease;
    private PageBitmapLease? secondBitmapLease;
    private readonly ReadingPageCache? pageCache;
    private readonly DispatcherTimer resourceTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool resourcePressure;
    private PageDecodeSize requestedPageSize;
    private ContentLocation? prefetchSource;
    private int previousSpread = -1;
    private int prefetchDirection = 1;
    private CancellationTokenSource? resolutionCancellation;
    private bool sidebarVisible = true;
    private const double SidebarRailWidth = 52;
    private double MinimumSidebarWidth => SidebarRailWidth + 300;
    private double sidebarWidth = 352;
    private double propertiesHeight = 320;
    private int directoryRequest;
    private ContentLocation? currentDirectory;
    private sealed record NavigationState(ContentLocation Location, ContentLocation[] Selected, Vector Offset,
        ContentLocation? Page, bool Reading, ReadingZoomMode ZoomMode, SourceVersion DocumentVersion = default, double? TextPercent = null,
        string? TextEncoding = null, EpubReadingPosition? EpubPosition = null);
    private readonly ReadingHistory<NavigationState> navigationHistory = new(100);
    private int navigationIndex {get=>navigationHistory.Index;set=>navigationHistory.Select(value);}
    private bool navigatingHistory;
    private List<FileEntry> currentEntries = new();
    private CancellationTokenSource? directoryCancellation;
    private CancellationTokenSource? pageCancellation;
    private int pageRequest;
    private readonly ReadingLoadState pageLoading=new();
    private readonly CancellationTokenSource windowCancellation = new();
    private readonly ObservableCollection<FolderNode> folderRoots = new();
    private bool synchronizingTree;
    private bool startupReady;
    private readonly RecentFilesStore recentFiles;
    private readonly PickerSession pickerSession = new();
    private readonly ThumbnailSettingsStore thumbnailSettings;
    private ContextMenu? activeContextMenu;
    private readonly MacNativeMenuBridge? nativeMenus;
    private readonly BrowserLocationsMonitor? locationsMonitor;
    private readonly TreeSystemIconLoader treeIcons = new();
    private readonly HashSet<Image> visibleTreeIcons = new();

    public MainWindow() : this(RecentFilesStore.ForCurrentUser(), windowSettings: WindowSettingsStore.ForCurrentUser(),textBookmarks:TextBookmarksStore.ForCurrentUser(),textAppearanceSettings:TextAppearanceSettingsStore.ForCurrentUser(),epubBookmarks:EpubBookmarksStore.ForCurrentUser(),pdfBookmarks:PdfBookmarksStore.ForCurrentUser(),previewCacheSettings:PreviewCacheSettingsStore.ForCurrentUser(),textEncodingSettings:TextEncodingSettingsStore.ForCurrentUser(),pageTurnStyles:PageTurnStyleStore.ForCurrentUser()) { }
    public MainWindow(RecentFilesStore recentFiles, SortSettingsStore? sortSettings = null,
        IAccessErrorPresenter? accessErrors = null, ContentSources? contentSources = null, IContentSearchService? searches = null,
        Func<IReadOnlyList<BrowserLocation>>? locationProvider = null, ThumbnailSettingsStore? thumbnailSettings = null, IPageDecoder? pageDecoder = null,
        FileOperations? fileOperations = null, ThemeSettingsStore? themeSettings = null, PlaybackSettingsStore? playbackSettings = null,
        WindowSettingsStore? windowSettings = null, Func<IArchiveExtractionTool?>? extractionToolProvider = null,TextBookmarksStore? textBookmarks=null,TextAppearanceSettingsStore? textAppearanceSettings=null,EpubBookmarksStore? epubBookmarks=null,PdfBookmarksStore? pdfBookmarks=null,PreviewCacheSettingsStore? previewCacheSettings=null,ThumbnailDiskCache? previewCache=null,TextEncodingSettingsStore? textEncodingSettings=null,PageTurnStyleStore? pageTurnStyles=null,
        IContentFileAvailability? thumbnailAvailability = null, TimeSpan? locationRefreshInterval = null)
    {
        this.recentFiles = recentFiles;
        this.textBookmarks=textBookmarks??new TextBookmarksStore(null);
        this.pdfBookmarks=pdfBookmarks??new PdfBookmarksStore(null);
        this.epubBookmarks=epubBookmarks??new EpubBookmarksStore(null);
        this.textAppearanceSettings=textAppearanceSettings??new TextAppearanceSettingsStore(null);
        this.textEncodingSettings=textEncodingSettings??new TextEncodingSettingsStore(null);
        this.pageTurnStyles = pageTurnStyles ?? new PageTurnStyleStore(null);
        this.sortSettings = sortSettings ?? SortSettingsStore.ForCurrentUser();
        mixDirectories = this.sortSettings.LoadMixDirectories();
        sortOptions = sortOptions with { MixDirectories = mixDirectories };
        this.windowSettings = windowSettings;
        this.extractionToolProvider = extractionToolProvider ?? ArchiveExtractionTools.Find;
        this.playbackSettings = playbackSettings ?? PlaybackSettingsStore.ForCurrentUser();
        this.themeSettings = themeSettings ?? ThemeSettingsStore.ForCurrentUser();
        if (fileOperations is not null) this.fileOperations = fileOperations;
        this.accessErrors = accessErrors ?? new PlatformAccessErrorPresenter();
        this.searches = searches ?? new ContentSearchService();
        if (contentSources is not null) sources = contentSources;
        this.thumbnailSettings = thumbnailSettings ?? ThumbnailSettingsStore.ForCurrentUser();
        if (Application.Current is { } application) MacPresentation.ConfigureApplication(application);
        InitializeComponent();
        PropertiesPanel.ShowDetailsDialogAsync = ShowFileDetailsDialogAsync;
        readingPreferences = this.pageTurnStyles.Load();
        pageTurnAnimationEnabled = readingPreferences.Style == PageTurnStyle.Paper;
        Closed += (_, _) => turnNoticeTimer?.Stop();
        StatusText.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) UpdateSearchStatusVisibility();
        };
        Closing+=(_,e)=>
        {
            if(e.CloseReason!=WindowCloseReason.OSShutdown&&!CanCloseReaderWindow)
            {e.Cancel=true;StatusText.Text="阅读操作进行中，请完成后再退出。";}
        };
        foreach (var chrome in new Control[] { MainMenu, NavigationBar, NavigationSeparator, ReadingFooter, StatusBar })
            chrome.SizeChanged += (_, _) => UpdateReaderMinimumSize();
        ReadingFooter.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) UpdateReaderMinimumSize();
        };
        PageNavigationControls.SizeChanged += (_, _) => UpdateReaderMinimumSize();
        ContentGrid.SizeChanged += (_, _) => UpdateReaderMinimumSize();
        SpreadsheetTabsHost.Content = SpreadsheetView.SheetTabs;
        SpreadsheetView.ViewChanged += () => { if (IsSpreadsheet) UpdateZoomPercent(); };
        SpreadsheetView.Notice += message =>
        {
            if (!IsSpreadsheet) return;
            StatusText.Text = message;
            if (officeOriginal is not null) PropertiesPanel.SetPageNotice(officeOriginal, message);
        };
        InitializeTextReader();
        InitializeWebReaderFind();
        InitializePageTextSelection();
        MarkdownView.HostCommand += async command =>
        {
            if (IsMarkdown && sidebarSettingsWindow is null && !fileOperationBusy && !fileOperationDialogOpen)
                await RunWebReaderHostCommandAsync(command);
        };
        InitializeTextBookmarks();
        SidebarTabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, SidebarTabs)) UpdateSidebarTabVisibility(); };
        DocumentContentsTree.SelectionChanged += ContentsSelectionChanged;
        SidebarHost.SizeChanged += (_, _) => ConstrainSidebarRows();
        foreach (var column in new[] { ContentGrid.ColumnDefinitions[0] })
            column.PropertyChanged += (_, e) => { if (e.Property == ColumnDefinition.WidthProperty) UpdateReaderMinimumSize(); };
        InitializeAppearance();
        InitializePlayback();
        UpdateReaderMinimumSize();
        ApplyZoomMode(zoomMode);
        FileList.SetThumbnailSize(this.thumbnailSettings.Load());
        if (this.thumbnailSettings.Load() == ThumbnailSize.Custom) FileList.SetThumbnailDimensions(this.thumbnailSettings.LoadDimensions());
        PopulateThumbnailSizeMenu(ThumbnailSizeMenu);
        InitializeNavigationIcons();
        CurrentPath.Navigate += async target => await NavigateBreadcrumb(target);

        SortMenu.SubmenuOpened += (_, _) => PopulateSortMenu(SortMenu);
        PopulateSortMenu(SortMenu);
        GroupMenu.SubmenuOpened += (_, _) => PopulateGroupMenu(GroupMenu);
        PopulateGroupMenu(GroupMenu);
        recentFiles.Load();
        UpdateRecentFilesMenu();
        decoder = new OfficePageDecoder(pageDecoder ?? new ImagePageDecoder(sources), () => officePages);
        if (pageDecoder is null) pageCache = new ReadingPageCache(decoder);
        this.previewCacheSettings = previewCacheSettings ?? new PreviewCacheSettingsStore(null);
        previewCacheOptions = this.previewCacheSettings.Load();
        previewDiskCache = previewCache ?? (previewCacheSettings is not null ? ThumbnailDiskCache.ForCurrentUser(previewCacheOptions.CapacityMiB, previewCacheOptions.CacheDirectory) : null);
        if (previewCacheSettings is not null) ContentWorkScheduler.Shared.SetPreviewConcurrency(previewCacheOptions.ConcurrentLoads);
        thumbnailLoader = new VisibleThumbnailLoader(new ThumbnailService(sources,
            OperatingSystem.IsMacOS() ? new MacSystemThumbnailProvider() : OperatingSystem.IsWindows() ? new WindowsMediaThumbnailProvider() : null,
            availability: thumbnailAvailability),
            disk:previewDiskCache, concurrentLoads:previewCacheSettings is null ? 2 : previewCacheOptions.ConcurrentLoads);
        resourceTimer.Tick += (_, _) =>
        {
            ResourceBudget.Shared.SamplePressure();
            pageCache?.TrimForPressure();
            EpubView.TrimTurnFrames();
            var pressure = ResourceBudget.Shared.UnderPressure;
            if (IsFixedPageStrip && resourcePressure != pressure) PageStrip.RefreshResources();
            else if (resourcePressure && !pressure) pageCache?.StartPrefetch();
            resourcePressure = pressure;
            thumbnailLoader.MaintainResources();
            _ = ApplyDirectoryChangesAsync();
            FolderTree.TrimResources();
        };
        resourceTimer.Start();
        UpdateThumbnailResolution();
        ScalingChanged += (_, _) =>
        {
            UpdateThumbnailResolution();
            if (IsFixedPageStrip) PageStrip.RefreshResources();
            else QueuePageResolution();
        };
        FileList.VisibleEntriesChanged += thumbnailLoader.SetVisible;
        FileList.EntryActivated += async (_, _) => await OpenSelectedEntry();
        InitializeReadingNavigation();
        InitializePageStrip();
        // One route owns all right clicks: children may consume pointer events, and
        // opening on press can be undone by the same click's native release handling.
        ReaderArea.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (IsText && TextView.IsFindSource(e.Source)) return;
            if (IsRenameSource(e.Source)||sidebarSettingsWindow is {IsVisible:true}) return;
            if (ImageViewer.IsVisible || !e.GetCurrentPoint(ReaderArea).Properties.IsRightButtonPressed) return;
            var target = ContextTarget(e.Source);
            if (target is not null && !FileList.SelectedEntries.Contains(target)) FileList.Select(target);
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        ReaderArea.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (IsText && TextView.IsFindSource(e.Source)) return;
            if (IsRenameSource(e.Source)||sidebarSettingsWindow is {IsVisible:true}) return;
            if (IsEpub) return; // Native and Avalonia reading gestures share the hold route.
            if (IsSpreadsheet && e.InitialPressMouseButton == MouseButton.Right)
            { ShowFileContextMenuAt(ReaderArea, CurrentOperationTarget(), e.GetPosition(ReaderArea)); e.Handled = true; return; }
            if (ImageViewer.IsVisible || e.InitialPressMouseButton != MouseButton.Right) return;
            ShowFileContextMenu(ReaderArea, ContextTarget(e.Source));
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        ReaderArea.AddHandler(ContextRequestedEvent, (_, e) =>
        {
            if (IsText && TextView.IsFindSource(e.Source)) return;
            if (IsRenameSource(e.Source)||sidebarSettingsWindow is {IsVisible:true}) return;
            if ((IsSpreadsheet || IsText || IsEpub || IsMarkdown || IsPdf) && !e.TryGetPosition(ReaderArea, out var sheetContextPoint))
            { ShowFileContextMenu(ReaderArea, ReadingOperationTarget(null)); e.Handled = true; return; }
            if (ImageViewer.IsVisible) { e.Handled = true; return; }
            if (e.Handled) return;
            // Pointer menus are already opened on release. Keyboard context requests
            // still use the selected entry and cannot open a second native menu.
            if (!e.TryGetPosition(ReaderArea, out var contextPosition)) ShowFileContextMenu(ReaderArea, FileList.SelectedEntry);
            e.Handled = true;
        }, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        MainMenu.AddHandler(MenuItem.SubmenuOpenedEvent, (_, _) => UpdateMenuState());
        PageJumpInput.TextChanged += (_, _) => PageJumpError.IsVisible = false;
        SearchInput.AddHandler(PointerPressedEvent, SearchInputPressed, RoutingStrategies.Tunnel);
        SearchInput.TextChanged += async (_, _) =>
        {
            var text = SearchInput.Text ?? "";
            ClearSearchButton.IsVisible = text.Length > 0;
            if (text == observedSearchInput) return;
            observedSearchInput = text;
            CancelSearch();
            if (currentDirectory is not { IsLocal: true } || windowCancellation.IsCancellationRequested) return;
            SetSearchStatus(text.Trim().Length == 0 ? "正在恢复目录列表…" : "正在搜索…");
            var pending = new CancellationTokenSource();
            searchInputCancellation = pending;
            try
            {
                await Task.Delay(300, pending.Token);
                if (!pending.IsCancellationRequested && !windowCancellation.IsCancellationRequested)
                    await SearchCurrentDirectory();
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (ReferenceEquals(searchInputCancellation, pending)) searchInputCancellation = null;
                pending.Dispose();
            }
        };
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) UpdateMenuState(); };
        foreach (var item in new[] { FolderViewMenu, ReadingViewMenu, FullscreenMenu, FitMenu, ActualSizeMenu })
            item.ToggleType = MenuItemToggleType.CheckBox;
        AddHandler(KeyDownEvent, OnGlobalKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (IsEpub && Controls.EpubReaderView.IsTurnArrow(e.Key)) EpubView.TurnKeyUp(e.Key);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => EpubView.ClearTurnKeys();
        locationProvider ??= PlatformBrowserLocations.GetLocations;
        var initialLocations = locationProvider();
        UpdateLocationRoots(initialLocations);
        FolderTree.ItemsSource = folderRoots;
        FolderTree.ExpansionRequested += node =>
        {
            if (!programmaticExpansions.Contains(node)) _ = LoadTreeNodeForUser(node);
        };
        ReaderArea.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        FolderTree.AddHandler(KeyDownEvent, (_, e) => e.Handled = true, RoutingStrategies.Tunnel);
        FolderTree.AddHandler(PointerReleasedEvent, (_, _) => FocusPreview(), RoutingStrategies.Bubble, handledEventsToo: true);
        if (OperatingSystem.IsMacOS())
        {
            OpenFileMenu.InputGesture = new KeyGesture(Key.O, KeyModifiers.Meta);
            OpenFolderMenu.InputGesture = new KeyGesture(Key.D, KeyModifiers.Meta);
            RefreshMenu.InputGesture = new KeyGesture(Key.R, KeyModifiers.Meta);
            FullscreenMenu.InputGesture = new KeyGesture(Key.F, KeyModifiers.Meta | KeyModifiers.Control);
            CurrentPath.Watermark = "从左侧选择位置，或打开文件夹";
            OpenFileShortcut.Text = "⌘O";
            OpenFolderShortcut.Text = "⌘D";
            FullscreenShortcut.Text = "⌃⌘F / Esc";
            ParentRefreshShortcut.Text = "⌫ / ⌘R";
            MacShortcutHint.IsVisible = false;
            ConfigureMacAppearance();
            nativeMenus = new MacNativeMenuBridge(this, MainMenu, UpdateMenuState, () => playbackReadyAt = null);
        }
        // Platform defaults must be applied before restoring the user's layout.
        InitializeSidebarChrome();
        InitializeWindowPreferences();
        UpdateSidebarLayout();
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows())
            locationsMonitor = new BrowserLocationsMonitor(initialLocations, locationProvider, ApplyDetectedLocations, locationRefreshInterval);
        Opened += (_, _) =>
        {
            ResetStartupView();
            startupReady = true;
            locationsMonitor?.Start();
            FocusPreview();
        };
        ReaderArea.SizeChanged += (_, _) =>
        {
            UpdateImageSize();
            QueuePageResolution();
            // Geometry captured for an animation belongs to the old reader area.
            // Settle its requested page after a panel/window resize, retaining groups.
            if (ImageViewer.IsVisible && (PageTurnEffect.IsVisible || turnWaitingForQuiet))
            {
                var request = pageRequest;
                Dispatcher.UIThread.Post(() =>
                {
                    if (request == pageRequest && !windowCancellation.IsCancellationRequested && ImageViewer.IsVisible
                        && (PageTurnEffect.IsVisible || turnWaitingForQuiet)) ShowPageCore(true);
                }, DispatcherPriority.Loaded);
            }
        };
        ImageViewer.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty)
            { UpdateImageSize(); CenterReadingSpineAfterViewportChange(); QueuePageResolution(); }
        };
        Closed += (_, _) =>
        {
            windowCancellation.Cancel();
            mixedNavigationCancellation.Cancel();
            CancelPageLoad();
            quickLook?.Dispose(); directoryChanges?.Dispose();
            CloseOffice();
            textSessionPositions.Clear();
            epubSessionPositions.Clear();
            pdfSessionPositions.Clear();
            readingArchiveLock.Dispose();
            CancelAdjacentFolders();
            locationsMonitor?.Dispose();
            FolderTree.Dispose();
            treeIcons.Dispose();
            visibleTreeIcons.Clear();
            nativeMenus?.Dispose();
            CancelSearch();
            directoryRequest++;
            mixedNavigationCancellation.Dispose();
            ZipPasswords.Clear(); RarSevenZipContentSource.ClearPasswords(); ContentDisplayIssues.Clear();
            windowCancellation.Dispose();
            ClearAnimatedFrames();
            PageSpread.Cursor = ReaderArea.Cursor = null;
            readingCursors.Dispose();
            directoryCancellation?.Cancel();
            directoryCancellation?.Dispose();
            resolutionCancellation?.Cancel(); resolutionCancellation?.Dispose();
            pageCache?.Dispose();
            resourceTimer.Stop();
            thumbnailLoader.Dispose();
            PropertiesPanel.Dispose();
            PageImage.Source = SecondPageImage.Source = null;
            bitmap = secondBitmap = null;
            bitmapLease?.Dispose(); bitmapLease = null;
            secondBitmapLease?.Dispose(); secondBitmapLease = null;
            foreach (var entry in currentEntries) entry.Dispose();
        };
    }
    internal void InstallMacApplicationMenu(Application application)
    {
        if (nativeMenus is null) return;
        var about = new MenuItem { Header = ProductIdentity.About };
        about.Click += AboutClick;
        nativeMenus.InstallApplicationMenu(application, about);
    }
    private async void FolderSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!startupReady || synchronizingTree) return;
        if(!CanLeaveReader){RestoreTreeSelection();return;}
        if (FolderTree.SelectedItem is FolderNode node)
        {
            if (node.IsSection) { RestoreTreeSelection(); return; }
            await OpenDirectory(node.Location);
        }
    }
    private void ResetStartupView()
    {
        CloseOffice();
        readingArchiveLock.Clear();
        directoryRequest++;
        directoryCancellation?.Cancel();
        CancelPageLoad();
        ClearAnimatedFrames();
        thumbnailLoader.Clear();
        synchronizingTree = true;
        try
        {
            FolderTree.SelectedItem = null;
            foreach (var root in LocationRoots) root.IsExpanded = false;
        }
        finally { synchronizingTree = false; }
        currentDirectory = null;
        navigationHistory.Clear();
        navigationIndex = -1;
        CurrentPath.SetLocation(null, sources);
        FileList.SetEntries(Array.Empty<FileEntry>());
        foreach (var entry in currentEntries) entry.Dispose();
        currentEntries.Clear();
        reading.Clear();
        PageImage.Source = null;
        SecondPageImage.Source = null;
        SecondPageImage.IsVisible = false;
        bitmapLease?.Dispose(); bitmapLease = null; bitmap = null;
        secondBitmapLease?.Dispose(); secondBitmapLease = null; secondBitmap = null;
        FileList.IsVisible = ImageViewer.IsVisible = false;
        WelcomePanel.IsVisible = true;
        _ = PropertiesPanel.SelectAsync(null);
        StatusText.Text = ProductIdentity.ReadyStatus;
        UpdateMenuState();
    }
    private void UpdateRecentFilesMenu()
    {
        var items = new List<object>();
        var index = 0;
        foreach (var path in recentFiles.Files)
        {
            var entry = new MenuItem
            {
                Header = new TextBlock { Text = $"{++index}. {Path.GetFileName(path)} — {Path.GetDirectoryName(path)}",
                    MaxWidth = 480, TextTrimming = TextTrimming.CharacterEllipsis },
                Tag = path
            };
            entry.Click += async (_, _) => await OpenRecentFile(path);
            items.Add(entry);
        }
        if (items.Count == 0) items.Add(new MenuItem { Header = "暂无最近浏览记录", IsEnabled = false });
        items.Add(new Separator());
        var clear = new MenuItem { Header = "清空记录", IsEnabled = recentFiles.Files.Count > 0 };
        clear.Click += (_, _) =>
        {
            recentFiles.Clear();
            UpdateRecentFilesMenu();
            StatusText.Text = recentFiles.SaveError ?? "已清空最近浏览记录";
        };
        items.Add(clear);
        RecentFilesMenu.ItemsSource = items;
    }
    private void RememberOpenedFile(ContentLocation location)
    {
        if (!location.IsLocal) return;
        recentFiles.Record(location.FilePath);
        UpdateRecentFilesMenu();
        if (recentFiles.SaveError is not null) StatusText.Text = recentFiles.SaveError;
    }
    private async Task OpenRecentFile(string path)
    {
        if (!File.Exists(path) && !MacFileSystem.IsPackage(path))
        {
            recentFiles.Remove(path);
            UpdateRecentFilesMenu();
            StatusText.Text = "该文件已移动、删除或无法访问，已移除这条记录。";
            FocusPreview();
            return;
        }
        await OpenFilePath(path);
        FocusPreview();
    }
    private Task<bool> OpenDirectory(string path, string? selected = null) =>
        OpenDirectory(ContentLocation.Local(path), selected is null ? null : ContentLocation.Local(selected));

    private Task<bool> OpenDirectory(ContentLocation location, ContentLocation? selected = null, bool preserveView = false,
        int? historyTarget = null, bool openSelectedInReader = true, bool recordLeavingState = true) =>
        OpenDirectoryCore(location, selected, preserveView, historyTarget, openSelectedInReader, recordLeavingState);

    private async Task<bool> OpenDirectoryCore(ContentLocation location, ContentLocation? selected = null, bool preserveView = false,
        int? historyTarget = null, bool openSelectedInReader = true, bool recordLeavingState = true, bool archiveFailureUsesIcon = false)
    {
        if(!CanLeaveReader)return false;
        PausePlayback();
        CancelAdjacentFolders();
        CancelSearch();
        var leavingState = recordLeavingState ? CaptureNavigationState() : null;
        var returningState = historyTarget is { } target ? navigationHistory[target] : null;
        var restore = preserveView && currentDirectory == location;
        var selectedLocations = FileList.SelectedEntries.Select(entry => entry.Location).ToArray();
        var gridOffset = FileList.ScrollOffset;
        var treeScroll = FolderTree.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        var treeOffset = treeScroll?.Offset ?? default;
        var previousPage = restore ? reading.Current?.Location : null;
        var wasReading = restore && ImageViewer.IsVisible;
        var request = ++directoryRequest;
        quickLook?.Close();
        officeCancellation?.Cancel();
        lastDirectoryError = null;
        CancelPageLoad();
        directoryCancellation?.Cancel();
        directoryCancellation?.Dispose();
        directoryCancellation = new CancellationTokenSource();
        var token = directoryCancellation.Token;
        try
        {
            var editableArchive = !location.IsLocal && ArchiveMemberDeletion.Supports(location.FilePath);
            var archiveRevision = editableArchive ? ArchiveMemberDeletion.Revision.Capture(location.FilePath) : default;
            if (!await UnlockZipAsync(location, token))
            {
                if (request == directoryRequest)
                {
                    RestoreTreeSelection(); StatusText.Text = "已取消打开密码压缩包。";
                    if (ImageViewer.IsVisible && reading.Current is not null) ShowPage();
                }
                return false;
            }
            var archiveCanEdit = editableArchive && (FileFormats.IsZip(location.FilePath) ? ZipPasswords.Get(location.FilePath) is null
                : !RarSevenZipContentSource.HasCachedPassword(location.FilePath));
            var listed = await sources.Resolve(location).ListAsync(location, token);
            var pageItems = !location.IsLocal && sources.Resolve(location) is IArchiveContentSource zip
                ? await zip.ReadingItemsAsync(location, token) : listed;
            var folderNames = OperatingSystem.IsWindows() ? await Controls.BreadcrumbBar.ReadWindowsFolderNamesAsync(location, token) : null;
            var (items, entries, names, view) = await PrepareEntriesAsync(listed, token, viewLocation: location);
            while (view != OrderingFor(location))
            {
                foreach (var entry in entries) entry.Dispose();
                (items, entries, names, view) = await PrepareEntriesAsync(listed, token, viewLocation: location);
            }
            if (request != directoryRequest) { foreach (var entry in entries) entry.Dispose(); return false; }
            var openedArchiveRevision = archiveCanEdit && archiveRevision.Stamp.Exists
                && archiveRevision == ArchiveMemberDeletion.Revision.Capture(location.FilePath)
                ? archiveRevision : (ArchiveMemberDeletion.Revision?)null;
            if (leavingState is not null && navigationIndex >= 0) navigationHistory[navigationIndex] = leavingState;
            if (historyTarget is { } destination) navigationIndex = destination;
            else if (currentDirectory != location)
            {
                navigationHistory.Append(new(location, Array.Empty<ContentLocation>(), default, null, false, zoomMode));
            }
            thumbnailLoader.Clear();
            currentDirectory = location;
            archiveMemberRevision = openedArchiveRevision;
            WatchDirectory(location);
            documentDirectoryPending = false;
            searchView = false;
            activeSearchText = null;
            if (!restore) SetSearchInput("");
            CurrentPath.SetLocation(location, sources, folderNames);
            FileList.SetEntries(Array.Empty<FileEntry>());
            RestoreOrdering(view);
            foreach (var entry in currentEntries) entry.Dispose();
            currentEntries = entries;
            pageCache?.ResetSourceVersions();
            FileList.SetEntries(currentEntries, names);
            // This directory command was admitted before the asynchronous read.
            // A later turn/reflow must not veto its commit after directory data
            // has already changed. Use the existing forced cleanup, and reveal
            // the grid before waiting for its final layout.
            ShowFolderViewCore(force:true);
            await FileList.WaitForLayoutAsync();
            if (request != directoryRequest || token.IsCancellationRequested) return false;
            _ = PropertiesPanel.SelectAsync(new ContentItem(location, location.IsLocal
                ? Path.GetFileName(Path.TrimEndingDirectorySeparator(location.FilePath)) : ZipContentSource.Name(location), true, null)
            { FolderDisplayName = folderNames?.GetValueOrDefault(location.FilePath) });
            directoryReadingItems = pageItems;
            OpenFolderReadingSequence(location, OrderReadingItems(pageItems), previousPage ?? selected);
            ApplyZoomMode(zoomMode);
            if (!restore && selected is not null)
            {
                FileList.Select(entries.FirstOrDefault(entry => FileOrdering.PathComparer.Equals(entry.Location.FilePath, selected.FilePath) && entry.Location.MemberPath == selected.MemberPath));
                FileList.RevealReturnedSelection();
            }
            UpdateBrowsingStatus();
            // Restore the visible view before refreshing/synchronizing unrelated sidebar branches.
            // A File Provider directory can wait for synchronization without blanking the reader.
            if (restore)
            {
                if (wasReading && previousPage is not null && reading.Select(previousPage)) ShowPage();
                else if (wasReading) StatusText.Text = "原阅读文件已不存在，已返回目录。";
                FileList.RestoreView(selectedLocations, gridOffset);
            }
            else if (returningState is not null)
            {
                ApplyZoomMode(returningState.ZoomMode);
                FileList.RestoreView(returningState.Selected, returningState.Offset);
                if (returningState.Reading && returningState.Page is { } page)
                {
                    if (page.IsLocal && FileFormats.IsDocumentReadable(page.FilePath)) await RestoreOffice(page);
                    else if (reading.Select(page)) ShowPage();
                }
            }
            else if (openSelectedInReader && selected is { IsLocal: true } && FileFormats.IsDocumentReadable(selected.FilePath))
                await OpenOffice(selected);
            else if (openSelectedInReader && selected is not null && reading.Select(selected)) ShowPage();
            UpdateMenuState();
            if (restore) await RefreshTreeAsync(token);
            if (request != directoryRequest) return false;
            await SynchronizeFolderTree(location, request);
            if (request != directoryRequest) return false;
            if (restore)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (request == directoryRequest && treeScroll is not null) treeScroll.Offset = treeOffset;
                }, DispatcherPriority.Loaded);
            }
            UpdateMenuState();
            _ = RefreshAdjacentFoldersAsync();
            return true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        {
            if (request != directoryRequest) return false;
            lastDirectoryError = ex;
            if (restore) ClearUnavailableDirectory();
            else if (ImageViewer.IsVisible && reading.Current is not null) ShowPage();
            RestoreTreeSelection();
            StatusText.Text = ex.Message;
            if (!archiveFailureUsesIcon && !location.IsLocal && ex is InvalidDataException)
                await accessErrors.ShowArchiveAsync(this, location, ex);
            else if (ex is UnauthorizedAccessException) await accessErrors.ShowAsync(this, location, ex);
        }
        if (request == directoryRequest && !windowCancellation.IsCancellationRequested) _ = RefreshAdjacentFoldersAsync();
        return false;
    }
    private async Task SynchronizeFolderTree(ContentLocation location, int request, bool reveal = true)
    {
        if (!location.IsLocal)
        {
            await SynchronizeArchiveTree(location, request);
            return;
        }
        var ancestors = new Stack<ContentLocation>();
        var path = Path.TrimEndingDirectorySeparator(location.FilePath);
        // Prefer a familiar location such as Documents or OneDrive over expanding "/".
        var node = LocationRoots
            .Where(root => PlatformBrowserLocations.ContainsPath(root.Location.FilePath, path))
            .OrderByDescending(root => root.Location.FilePath.Length).FirstOrDefault();
        if (OperatingSystem.IsMacOS() && node is null)
        {
            node = new FolderNode(Path.GetFileName(path) is { Length: > 0 } name ? name : path,
                location, sources, windowCancellation.Token);
            AddOpenedLocation(node);
        }
        var section = folderRoots.FirstOrDefault(root => root.IsSection && root.Children.Contains(node!));
        if (section is not null) section.IsExpanded = true;
        while ((node is null || !FileOrdering.PathComparer.Equals(
            Path.TrimEndingDirectorySeparator(node.Location.FilePath), path)) && Directory.GetParent(path) is { } parent)
        {
            ancestors.Push(ContentLocation.Local(path));
            path = parent.FullName;
        }
        node ??= LocationRoots.FirstOrDefault(root => FileOrdering.PathComparer.Equals(
            Path.TrimEndingDirectorySeparator(root.Location.FilePath), Path.TrimEndingDirectorySeparator(path)));
        if (node is null)
        {
            node = new FolderNode(path, ContentLocation.Local(path), sources, windowCancellation.Token);
            folderRoots.Add(node);
        }
        while (ancestors.TryPop(out var child))
        {
            node = await ExpandToChild(node, child);
            if (request != directoryRequest || windowCancellation.IsCancellationRequested) return;
        }
        synchronizingTree = true;
        try { FolderTree.SelectedItem = node; }
        finally { synchronizingTree = false; }
        // Reveal through the virtualized list without forcing a full-window layout.
        if (reveal) Dispatcher.UIThread.Post(() =>
        {
            if (request != directoryRequest || windowCancellation.IsCancellationRequested) return;
            FolderTree.Reveal(node);
        }, DispatcherPriority.Loaded);
    }
    private async Task<FolderNode> ExpandToChild(FolderNode parent, ContentLocation child)
    {
        var node = await parent.GetNavigationChildAsync(child);
        if (!parent.IsExpanded)
        {
            programmaticExpansions.Add(parent);
            try { parent.IsExpanded = true; }
            finally { programmaticExpansions.Remove(parent); }
        }
        return node;
    }
    private void ShowPage() => ShowPageCore(false);
    private bool selectingReadingEntry;

    private void SelectReadingEntry(ContentItem page, bool updateBrowsing)
    {
        selectingReadingEntry = true;
        try { FileList.Select(currentEntries.FirstOrDefault(entry => entry.Location == (officeOriginal ?? page.Location)), updateBrowsing); }
        finally { selectingReadingEntry = false; }
    }

    private void UpdateReadingProperties(ContentItem page, ContentItem[]? spread = null)
    {
        if (officeOriginal is { } document)
            _ = PropertiesPanel.SelectDocumentAsync(new ContentItem(document, Path.GetFileName(document.FilePath), false, null));
        else if (spread is [var first, var second] && !first.Location.Matches(second.Location))
            _ = FixedPagesLeftward ? PropertiesPanel.SelectSpreadAsync(second, first) : PropertiesPanel.SelectSpreadAsync(first, second);
        else
            _ = PropertiesPanel.SelectAsync(page, reading: true);
    }
    private async void ShowPageCore(bool preservePage, Task? animation = null, CancellationToken turnToken = default)
    {
        if (IsSpreadsheet || IsText || IsEpub || IsMarkdown) return;
        if (preservePage && mediaPreview is not null && mediaLocation == reading.Current?.Location) return;
        quickLook?.Close();
        if (!preservePage) PausePlayback();
        playbackReadyAt = null;
        var page = reading.Current;
        if (page is null || turnToken.IsCancellationRequested) return;
        if (CanShowPageStrip(page))
        {
            ShowPageStrip(page,preservePage);
            return;
        }
        ClosePageStrip();
        if (!fileOperationBusy) readingArchiveLock.Set(page.Location);
        PrepareReadingPageZoom();
        activeContextMenu?.Close();
        ReaderArea.ContextMenu = null;
        PageJumpError.IsVisible = false;
        var directTurn = turnToken.CanBeCanceled && !pageTurnAnimationEnabled;
        if (!directTurn)
        {
            SelectReadingEntry(page, updateBrowsing: true);
            if (officeOriginal is not null || !reading.DoublePage) UpdateReadingProperties(page);
        }
        if (!turnToken.CanBeCanceled) CancelPageLoad();
        var request = pageRequest;
        pageCancellation = turnToken.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(turnToken, windowCancellation.Token)
            : new CancellationTokenSource();
        var token = pageCancellation.Token;
        var sequence = reading.SequenceVersion;
        var mixedLayout = reading.MixedLayout;
        var commit = new ReadingResultCommit(()=>request==pageRequest && sequence==reading.SequenceVersion
            && mixedLayout==reading.MixedLayout && !windowCancellation.IsCancellationRequested,token);
        var load=pageLoading.Begin(token,()=>commit.CanCommit,"正在加载内容…");
        try
        {
            using var mixedReads = new MixedPageReads();
            var decodeSize = requestedPageSize = GetPageDecodeSize();
            var wasVisible = ImageViewer.IsVisible;
            FileList.IsVisible = false;
            thumbnailLoader.Clear();
            ImageViewer.IsVisible = true;
            WelcomePanel.IsVisible = false;
            StatusText.Text = "正在加载内容…";
            ReadingLoadingText.Text = $"正在加载第 {reading.Index + 1} 页…";
            if (directTurn)
            {
                if (!ReadingLoadingIndicator.IsVisible) _ = ShowDirectPageLoadingHintAsync(load);
            }
            else ReadingLoadingIndicator.IsVisible = animation is null || animation.IsCompleted || turnPhase >= 1;
            try
            {
                if (await TryShowMediaAsync(page, request, token, animation))
                {
                    if (directTurn)
                        SelectReadingEntry(page, updateBrowsing: false);
                    if (directTurn || officeOriginal is null && reading.DoublePage) UpdateReadingProperties(page);
                    if (MediaPreviewSupported)
                        PropertiesPanel.SetNativePreviewSupported(page.Location);
                    pageLoading.Ready(load,StatusText.Text??"");return;
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) { StopMediaPreview(); System.Diagnostics.Trace.WriteLine("Video preview: " + error.Message); }
            try { await ResolveMixedGroupAsync(reading.Index, mixedGroupDirection, decodeSize, token, mixedReads); }
            catch (OperationCanceledException) { return; }
            // Let accepted input cross the newly resolved boundary before publishing
            // an intermediate spread that the reader has already asked to leave.
            if (pendingMixedMoves > 0) await Task.Yield();
            if (!commit.CanCommit) return;
            var spread = reading.GetSpreadPages();
            var pageNumbers = (Index: reading.Index, Start: reading.SpreadStart, End: reading.SpreadEnd, Count: reading.Pages.Count);
            var pages = reading.Pages;
            ContentItem[] prefetchWindow = [];
            if (pageCache is { } cache)
            {
                if (prefetchSource is not null && reading.Source is not null && prefetchSource.Matches(reading.Source))
                { if (previousSpread != reading.SpreadStart) prefetchDirection = reading.SpreadStart < previousSpread ? -1 : 1; }
                else prefetchDirection = 1;
                prefetchSource = reading.Source; previousSpread = reading.SpreadStart;
                var indices = reading.DoublePage
                    ? ReadingPrefetchWindow.SelectSpreads(pages.Count, reading.Group, reading.GroupAt, prefetchDirection)
                    : ReadingPrefetchWindow.Select(pages.Count, pageNumbers.Start, pageNumbers.End, prefetchDirection);
                prefetchWindow = indices.Select(index => pages[index]).ToArray();
                if (!directTurn) cache.ConfigureWindow(prefetchWindow, spread.Length, decodeSize, token);
            }
            var retainPrevious = (reading.DoublePage || preservePage) && wasVisible;
            FileList.IsVisible = false;
            thumbnailLoader.Clear();
            ImageViewer.IsVisible = true;
            // A resize/resolution refresh must not steal focus from a splitter:
            // GridSplitter cancels an active drag and restores its old size on focus loss.
            if (!preservePage || !wasVisible) FocusPreview();
            if (!retainPrevious)
            {
                ClearAnimatedFrames();
                displayedPageNumbers = null;
                PageJumpInput.Text = string.Empty;
                PageImage.Source = SecondPageImage.Source = null;
                SecondPageImage.IsVisible = false;
                bitmapLease?.Dispose(); bitmapLease = null; bitmap = null;
                secondBitmapLease?.Dispose(); secondBitmapLease = null; secondBitmap = null;
            }
            WelcomePanel.IsVisible = false;
            StatusText.Text = "正在加载内容…";
            ReadingLoadingText.Text = spread.Length == 2 ? $"正在加载第 {reading.SpreadStart + 1}–{reading.SpreadEnd + 1} 页…"
                : $"正在加载第 {reading.Index + 1} 页…";
            if (!directTurn)
            {
                if (animation is null) PositionReadingLoadingIndicator();
                ReadingLoadingIndicator.IsVisible = animation is null || animation.IsCompleted || turnPhase >= 1;
            }
            UpdateImageSize();
            UpdateMenuState();
            var failures = new List<(ContentItem Page, Exception Error)>();
            var prepared = new PageBitmapLease?[spread.Length];
            try
            {
                for (var i = 0; i < spread.Length; i++)
                {
                    PageBitmapLease? loaded = null;
                    try
                    {
                        loaded = mixedReads.Take(pageNumbers.Start + i)
                            ?? (pageCache is null ? PageBitmapLease.Own(await decoder.DecodeAsync(spread[i].Location, token))
                            : await ReadCachedPageAsync(spread[i].Location, decodeSize, token));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        if (request != pageRequest || token.IsCancellationRequested) return;
                        failures.Add((spread[i], ex));
                        loaded = PageBitmapLease.Own(await FilePlaceholderPages.FromFailureAsync(spread[i].Location, ex, token));
                    }
                    if (token.IsCancellationRequested || request != pageRequest) { loaded?.Dispose(); return; }
                    prepared[i] = loaded;
                }
                if (animation is not null)
                {
                    PrepareTurnContent(prepared);
                    await animation.WaitAsync(token);
                }
                // Commit the complete spread in one UI turn. No awaits or per-page layout
                // updates occur between source replacement and the final size calculation.
                commit.TryCommit(()=>
                {
                    HidePageTurn();
                    ClearAnimatedFrames();
                    var previousBitmapLease = bitmapLease;
                    var previousSecondBitmapLease = secondBitmapLease;
                    bitmapLease = prepared[0];
                    secondBitmapLease = prepared.Length == 2 ? prepared[1] : null;
                    bitmap = bitmapLease?.Bitmap;
                    secondBitmap = secondBitmapLease?.Bitmap;
                    displayedPageNumbers = pageNumbers;
                    pageTextWindow = prefetchWindow.Select(item => item.Location.DocumentPageIndex).OfType<int>().ToArray();
                    displayedDoublePage = reading.DoublePage;
                    displayedSideLeaf = reading.DoublePage && spread.Length == 1 && reading.MixedLayout?.IsSideLeaf(reading.Index) == true;
                    PageJumpInput.Text = (pageNumbers.Index + 1).ToString();
                    Array.Clear(prepared);
                    ReadingLoadingIndicator.IsVisible = false;
                    ApplyPageRotation();
                    SecondPageImage.Source = secondBitmap;
                    Avalonia.Automation.AutomationProperties.SetName(PageImage, FilePlaceholderPages.FileName(bitmap) ?? spread[0].Name);
                    Avalonia.Automation.AutomationProperties.SetName(SecondPageImage, FilePlaceholderPages.FileName(secondBitmap)
                        ?? (spread.Length == 2 ? spread[1].Name : ""));
                    SecondPageImage.IsVisible = spread.Length == 2;
                    VacantPage.IsVisible = displayedSideLeaf;
                    Grid.SetColumn(VacantPage, FixedPagesLeftward ? 0 : 1);
                    Grid.SetColumn(PageImage, FixedPagesLeftward && (spread.Length == 2 || displayedSideLeaf) ? 1 : 0);
                    Grid.SetColumn(SecondPageImage, FixedPagesLeftward ? 0 : 1);
                    SecondPageImage.Stretch = PageImage.Stretch;
                    ApplyZoomMode(zoomMode);
                    HidePageTurn();
                    StartAnimatedImages(spread);
                    previousBitmapLease?.Dispose();
                    previousSecondBitmapLease?.Dispose();
                    ResetReadingScroll(request);
                    UpdatePageTextLayout();
                    UpdateMenuState();
                    if (pageCache is { } activeCache)
                    {
                        if (directTurn) _ = StartDirectPrefetchAsync(activeCache, prefetchWindow, spread.Length, decodeSize, token);
                        else activeCache.StartPrefetch();
                    }
                    StatusText.Text = IsStaticMediaReading ? "媒体封面" : "阅读中";
                    var documentFailures = spread.Where(item => item.Location.DocumentPageIndex is not null)
                        .Select(item => (Page: item.Location.DocumentPageIndex!.Value + 1,
                            Error: ContentDisplayIssues.Get(item.Location, ContentDisplayScope.Reading)))
                        .Where(item => item.Error is not null).ToArray();
                    if (documentFailures.Length != 0)
                        StatusText.Text = string.Join("；", documentFailures.Select(item => $"第 {item.Page} 页未能显示：{item.Error}"));
                    if(failures.Count!=0||documentFailures.Length!=0)
                        pageLoading.Failed(load,failures.Count==0?StatusText.Text??"":string.Join("；",failures.Select(failure=>
                            ContentDisplayIssues.Reason(failure.Page.Location,failure.Error))),true);
                    else pageLoading.Ready(load,StatusText.Text??"");
                    if (directTurn)
                    {
                        SelectReadingEntry(page, updateBrowsing: false);
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (commit.CanCommit) UpdateReadingProperties(page, spread);
                        }, DispatcherPriority.Background);
                    }
                    else if (officeOriginal is null && displayedDoublePage) UpdateReadingProperties(page, spread);
                    PlaybackPageReady(failures.Count != 0 || spread.Any(item => !FilePlaceholderPages.IsUnsupported(item.Location)
                        && ContentDisplayIssues.Get(item.Location, ContentDisplayScope.Reading) is not null));
                });
            }
            catch (OperationCanceledException) { }
            finally { foreach (var pending in prepared) pending?.Dispose(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if(pageLoading.IsCurrent(load))
            {
                pageTurnPending=false;
                if (directTurn) ReadingLoadingIndicator.IsVisible = false;
                UpdateMenuState();
            }
            pageLoading.Complete(load);
        }
    }
    private void CancelPageLoad()
    {
        ClosePageStrip();
        pageLoading.Cancel();
        StopMediaPreview();
        StopAnimatedImages();
        CancelReadingPan();
        CancelPageTurn();
        ReadingLoadingIndicator.IsVisible = false;
        pageRequest++;
        pageCancellation?.Cancel();
        pageCancellation?.Dispose();
        pageCancellation = null;
    }
    private async void QueuePageResolution()
    {
        if (IsText || IsEpub || IsMarkdown || IsFixedPageStrip) return;
        if (pageCache is null || windowCancellation.IsCancellationRequested || turnWaitingForQuiet || !ImageViewer.IsVisible || GetPageDecodeSize() == requestedPageSize) return;
        resolutionCancellation?.Cancel(); resolutionCancellation?.Dispose();
        resolutionCancellation = CancellationTokenSource.CreateLinkedTokenSource(windowCancellation.Token);
        var token = resolutionCancellation.Token;
        try
        {
            await Task.Delay(200, token);
            if (!token.IsCancellationRequested && !turnWaitingForQuiet && ImageViewer.IsVisible && GetPageDecodeSize() != requestedPageSize) ShowPageCore(true);
        }
        catch (OperationCanceledException) { }
    }
    private bool SupportsPageLayout => ActiveReaderSession?.Capabilities.HasFlag(ReaderCapabilities.DoublePage) == true;

    private async void PageLayoutClick(object? sender, RoutedEventArgs e) => await TogglePageLayoutAsync();

    private async Task TogglePageLayoutAsync()
    {
        if (!SupportsPageLayout || !ReaderInteraction.CanChangeLayout) return;
        await RunReaderCommandAsync(async()=>
        {
            if (IsEpub) { reading.DoublePage=!EpubView.Wide;await EpubView.SetWideAsync(reading.DoublePage);UpdateMenuState();return; }
            if (IsText) { reading.DoublePage = !reading.DoublePage; TextView.SetWide(reading.DoublePage); UpdateMenuState(); return; }
            if (IsMarkdown)
            {
                reading.DoublePage = !reading.DoublePage;
                MarkdownView.SetWide(reading.DoublePage);
                UpdateMenuState();
                return;
            }
            CancelMixedNavigation();
            if (!reading.DoublePage) mixedGroupDirection = 1;
            reading.DoublePage = !reading.DoublePage;
            if (ImageViewer.IsVisible && !IsMediaReading) ShowPage();
            UpdateMenuState();
        });
    }

    private async void ReadingDirectionClick(object? sender, RoutedEventArgs e)
    {
        if (!ReaderInteraction.CanChangeLayout) return;
        if (ActiveReaderSession?.PageSettings.Kind == ReadingSettingsKind.FixedPages
            && (readingPreferences.ScrollHorizontally || readingPreferences.Style != PageTurnStyle.ContinuousScroll
                && readingPreferences.HorizontalLeft.HasValue))
        {
            var preferences = readingPreferences with { HorizontalLeft = !FixedPagesLeftward };
            try
            {
                await ApplyReadingPreferencesAsync(preferences);
                pageTurnStyles.Save(preferences, windowCancellation.Token);
            }
            catch (OperationCanceledException) when (windowCancellation.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                StatusText.Text = "翻页方向未能保存。";
            }
            return;
        }
        reading.RightToLeft = !reading.RightToLeft;
        if (ImageViewer.IsVisible && !IsMediaReading) ShowPage();
        UpdateMenuState();
    }
    private bool FixedPagesLeftward => IsFixedPageStrip ? PageStrip.Leftward
        : reading.Current is { } page && (IsLocalWindowsMedia(page)
            || !IsMediaReading && !IsStaticMediaReading && CanUsePageStrip(page))
            ? FixedPageDirection(readingPreferences) : reading.RightToLeft;
    private void MovePhysical(int direction) => Move(FixedPagesLeftward ? -direction : direction);
    protected virtual Task<IReadOnlyList<IStorageFile>> ChooseFilesAsync(FilePickerOpenOptions options) => StorageProvider.OpenFilePickerAsync(options);
    private async Task PickFile()
    {
        if(!CanLeaveReader)return;
        if (windowCancellation.IsCancellationRequested) return;
        var files = await ChooseFilesAsync(new FilePickerOpenOptions
        {
            Title = "打开文件", AllowMultiple = false,
            SuggestedStartLocation = await pickerSession.GetStartLocationAsync(StorageProvider),
            FileTypeFilter = new[] { FilePickerFileTypes.All }
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null && !windowCancellation.IsCancellationRequested)
        {
            pickerSession.Remember(Path.GetDirectoryName(path)!);
            await OpenFilePath(path);
        }
        FocusPreview();
    }
    private static string UnavailableFileNotice(string path)
    {
        // File.Exists also returns false on access errors. Probe metadata to distinguish those from missing files.
        try { _ = File.GetAttributes(path); }
        catch (IOException ex)
        { return ContentDisplayIssues.AccessReason(ex) == "文件找不到。" ? "文件不存在" : "无法访问"; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        { return "无法访问"; }
        return "无法访问";
    }
    private async Task OpenFilePath(string path)
    {
        if(!CanLeaveReader)return;
        if (windowCancellation.IsCancellationRequested) return;
        path = Path.GetFullPath(path);
        PausePlayback();
        if (!File.Exists(path) && !MacFileSystem.IsPackage(path))
        {
            StatusText.Text = UnavailableFileNotice(path);
            return;
        }
        if (FileFormats.IsReadableArchive(path)) { await OpenZip(path); return; }
        if (FileFormats.IsDocumentReadable(path))
        {
            await OpenDocumentFileDirectly(ContentLocation.Local(path));
            return;
        }
        var request = directoryRequest + 1;
        var opened = await OpenDirectory(Path.GetDirectoryName(path)!, path);
        if (opened && request == directoryRequest && !windowCancellation.IsCancellationRequested
            && currentDirectory is not null && FileOrdering.PathComparer.Equals(currentDirectory.FilePath, Path.GetDirectoryName(path)))
        {
            RememberOpenedFile(ContentLocation.Local(path));
            if (reading.Current?.Location.Matches(ContentLocation.Local(path)) != true
                && !FileFormats.IsDocumentReadable(path) && (MacFileSystem.IsPackage(path) || !FileFormats.CanReadInternally(path) && !FileFormats.CanBrowseMedia(path)))
                await ShowUnsupportedFile(ContentLocation.Local(path));
        }
    }
    private async Task PickFolder()
    {
        if(!CanLeaveReader)return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "打开文件夹",
            SuggestedStartLocation = await pickerSession.GetStartLocationAsync(StorageProvider)
        });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null)
        {
            pickerSession.Remember(path);
            await OpenDirectory(path);
        }
        FocusPreview();
    }
    private void FileSelectionChanged(object? sender, EventArgs e)
    {
        UpdateMenuState();
        if (selectingReadingEntry)
        {
            UpdateBrowsingStatus();
            return;
        }
        if (FileList.SelectedEntries.Count > 1)
        {
            _ = PropertiesPanel.SelectAsync(null);
            UpdateBrowsingStatus();
            return;
        }
        _ = PropertiesPanel.SelectAsync(FileList.SelectedEntry?.Item);
        UpdateBrowsingStatus();
    }
    private string BrowsingStatus()
    {
        if (currentDirectory is null) return ProductIdentity.ReadyStatus;
        var summary = searchView ? searchViewSummary : currentEntries.Count == 0
            ? "文件夹为空（隐藏项目不显示）"
            : $"{currentEntries.Count(entry => entry.IsDirectory)} 个文件夹，{currentEntries.Count(entry => !entry.IsDirectory)} 个文件";
        var selected = FileList.SelectedEntries.Count;
        return selected > 0 ? $"{summary} · 已选中 {selected} 个项目" : summary;
    }
    private void SetBrowsingStatus()
    {
        if (searchView) SetSearchStatus(BrowsingStatus());
        else StatusText.Text = BrowsingStatus();
    }
    private void UpdateBrowsingStatus()
    {
        // Selection and sorting must not erase an in-flight search or page error.
        if (FileList.IsVisible && !fileOperationBusy && !searchBusy && searchInputCancellation is null)
            SetBrowsingStatus();
    }
    private void ShowFolderView()=>ShowFolderViewCore(force:false);
    private void ShowFolderViewCore(bool force)
    {
        if(!force&&!CanLeaveReader)return;
        var returningFromReading = ImageViewer.IsVisible;
        if (returningFromReading) RestoreWindowKeyboardFocus();
        CloseOffice();
        mixedGroupDirection = 1;
        CancelMixedNavigation();
        displayedSideLeaf = false;
        displayedDoublePage = false;
        VacantPage.IsVisible = false;
        readingArchiveLock.Clear();
        displayedPageNumbers = null;
        PausePlayback();
        pageCache?.Clear();
        CancelPageLoad();
        ClearAnimatedFrames();
        PageImage.Source = null;
        SecondPageImage.Source = null;
        SecondPageImage.IsVisible = false;
        bitmapLease?.Dispose(); bitmapLease = null; bitmap = null;
        secondBitmapLease?.Dispose(); secondBitmapLease = null; secondBitmap = null;
        ImageViewer.IsVisible = false;
        FileList.IsVisible = true;
        if (returningFromReading && directoryDirty)
            Dispatcher.UIThread.Post(() => _ = ApplyDirectoryChangesAsync());
        if (returningFromReading) _ = PropertiesPanel.SelectAsync(FileList.SelectedEntry?.Item);
        if (returningFromReading) FileList.RevealReturnedSelection();
        else if (!SearchInput.IsFocused) FocusPreview();
        WelcomePanel.IsVisible = false;
        SetBrowsingStatus();
        UpdateMenuState();
        if (returningFromReading) FocusReturnedFileList();
    }
    private async void FolderViewClick(object? sender, RoutedEventArgs e)
    {
        if (currentDirectory is not null) await ReturnFromReading();
    }
    private async Task OpenSelectedEntry()
    {
        if(!CanLeaveReader)return;
        officeCancellation?.Cancel();
        if (FileList.SelectedEntries.Count != 1) return;
        if (FileList.SelectedEntry is not FileEntry entry) return;
        if (entry.IsDirectory) await OpenDirectory(entry.Location);
        else if (searchView) await OpenFilePath(entry.Location.FilePath);
        else if (entry.Location.IsLocal && FileFormats.IsReadableArchive(entry.Name)) await OpenZip(entry.Location.FilePath);
        else if (entry.Location.IsLocal && !File.Exists(entry.Location.FilePath)
            && !(entry.Item.IsPackage && Directory.Exists(entry.Location.FilePath)))
            StatusText.Text = UnavailableFileNotice(entry.Location.FilePath);
        else
        {
            RememberOpenedFile(entry.Location);
            if (entry.Location.IsLocal && FileFormats.IsDocumentReadable(entry.Name)) await OpenOffice(entry.Location);
            else if (!entry.Item.IsPackage && (FileFormats.CanReadInternally(entry.Name) || !entry.Location.IsLocal
                || FileFormats.CanBrowseMedia(entry.Name) || reading.Pages.Any(item => item.Location.Matches(entry.Location))))
            {
                if (entry.Location.IsLocal && currentDirectory is { IsLocal: true } local && !reading.Pages.Any(item => item.Location.Matches(entry.Location)))
                    OpenFolderReadingSequence(local, OrderReadingItems(currentEntries.Select(item => item.Item)), entry.Location);
                if (reading.Select(entry.Location))
                {
                    if (reading.Index > 0) reading.RestartPairingAt(reading.Index);
                    ShowPage();
                }
            }
            else await ShowUnsupportedFile(entry.Location);
        }
    }
    private Task ShowUnsupportedFile(ContentLocation location)
    {
        if (location.IsLocal) ShowFileTypePage(location);
        else StatusText.Text = FileFormats.IsReadableArchive(location.MemberPath!) ? "请解压后预览" : "";
        return Task.CompletedTask;
    }

    private void ShowFileTypePage(ContentLocation location)
    {
        ShowFolderViewCore(force: true);
        var item = currentEntries.FirstOrDefault(entry => entry.Location.Matches(location))?.Item
            ?? new ContentItem(location, Path.GetFileName(location.FilePath), false, null);
        reading.OpenPlaceholder(currentDirectory ?? ContentLocation.Local(Path.GetDirectoryName(location.FilePath)!), item);
        ShowPage();
    }

    private void OpenExternalFile(ContentLocation location)
    {
        try
        {
            launcher.Open(location);
            StatusText.Text = "已请求默认应用打开";
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        { StatusText.Text = $"无法打开文件，请检查默认应用关联：{ex.Message}"; }
    }
    private async void OpenSelectedClick(object? sender, RoutedEventArgs e) => await OpenSelectedEntry();
    private async void FileListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || IsRenameSource(e.Source)) return;
        var open = e.Key == Key.Enter
            || OperatingSystem.IsMacOS() && e.Key == Key.Down && e.KeyModifiers == KeyModifiers.Meta;
        if (!open) return;
        e.Handled = true;
        await OpenSelectedEntry();
    }
    private async void ParentFolderClick(object? sender, RoutedEventArgs e)
        => await NavigateToParent();

    private NavigationState? CaptureNavigationState() => currentDirectory is { } location
        ? new(location, FileList.SelectedEntries.Select(entry => entry.Location).ToArray(), FileList.ScrollOffset,
            reading.Current?.Location, ImageViewer.IsVisible, zoomMode,
            IsEpub ? EpubBookmarkSource : IsPdf ? pdfBookmarkSource : TextView.Document?.Version ?? default,
            IsText ? TextView.Percent : null, IsText ? TextView.Document?.EncodingChoice : null,
            IsEpub ? EpubView.CapturePosition() : null) : null;

    private async void BackFolderClick(object? sender, RoutedEventArgs e) => await NavigateHistory(-1);
    private async void ForwardFolderClick(object? sender, RoutedEventArgs e) => await NavigateHistory(1);
    private async Task NavigateHistory(int direction)
    {
        if(!CanLeaveReader)return;
        var target = navigationIndex + direction;
        if (navigatingHistory || target < 0 || target >= navigationHistory.Count) return;
        navigatingHistory = true;
        UpdateMenuState();
        try { await OpenDirectory(navigationHistory[target].Location, historyTarget: target); }
        finally { navigatingHistory = false; UpdateMenuState(); }
    }

    private void InitializeNavigationIcons()
    {
        static void Center(Avalonia.Controls.Shapes.Path path)
        {
            if (path.Data is not { } geometry) return;
            // Centre the visible geometry, not only its layout box. Keep the pen
            // outside the geometry transform so every icon has the same stroke.
            var bounds = geometry.Bounds;
            var scale = 16 / Math.Max(bounds.Width, bounds.Height);
            geometry.Transform = new MatrixTransform(new Matrix(scale, 0, 0, scale,
                9 - bounds.Center.X * scale, 9 - bounds.Center.Y * scale));
            path.Width = path.Height = 18;
            path.Stretch = Stretch.None;
            path.StrokeThickness = 1.5;
            path.StrokeLineCap = PenLineCap.Round;
            path.StrokeJoin = PenLineJoin.Round;
            path.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
            path.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        }
        void Set(Button button, string name, string vector)
        {
            Avalonia.Automation.AutomationProperties.SetName(button, name);
            var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(vector) };
            path.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty,
                new Avalonia.Data.Binding("Foreground") { Source = button });
            Center(path);
            button.Content = path;
        }
        Set(BackFolderButton, "后退", "M 17,10 H 3 M 9,4 L 3,10 L 9,16");
        Set(ForwardFolderButton, "前进", "M 3,10 H 17 M 11,4 L 17,10 L 11,16");
        Set(ParentFolderButton, "上一级", "M 10,17 V 3 M 4,9 L 10,3 L 16,9");
        Set(RefreshFolderButton, "刷新", "M 17,8 A 7,7 0 0 0 4,6 M 17,3 V 8 H 12 M 3,12 A 7,7 0 0 0 16,14 M 3,17 V 12 H 8");
        foreach (var button in new[] { OpenFileButton, RotateLeftButton, RotateRightButton })
            if (button.Content is Avalonia.Controls.Shapes.Path path) Center(path);
        Center(DoublePageIcon);
        Center(SinglePageIcon);
    }

    private async Task NavigateToParent()
    {
        if(!CanLeaveReader)return;
        if (currentDirectory is null) return;
        var previous = currentDirectory;
        var parent = sources.Resolve(previous).GetParent(previous);
        if (parent is not null) await OpenDirectory(parent, !previous.IsLocal && previous.MemberPath == ""
            ? ContentLocation.Local(previous.FilePath) : previous, openSelectedInReader: false);
    }
    private async void RefreshFolderClick(object? sender, RoutedEventArgs e)
    {
        await RefreshCurrentDirectory();
    }

    private void SetSearchStatus(string message)
    {
        searchStatusMessage = message;
        StatusText.Text = message;
        UpdateSearchStatusVisibility();
    }
    private void UpdateSearchStatusVisibility() => StatusText.IsVisible = !LazyCatTurnNotice.IsVisible
        && searchStatusMessage is not null && StatusText.Text == searchStatusMessage;
    private void CancelSearch()
    {
        searchStatusMessage = null;
        StatusText.IsVisible = false;
        searchInputCancellation?.Cancel();
        searchInputCancellation = null;
        searchRequest++;
        searchCancellation?.Cancel();
        searchBusy = false;
    }
    private void SetSearchInput(string text)
    {
        observedSearchInput = text;
        SearchInput.Text = text;
    }
    private void ClearSearchClick(object? sender, RoutedEventArgs e)
    {
        SearchInput.Text = string.Empty;
        SearchInput.Focus();
    }
    private void SearchInputPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!searchView || string.IsNullOrEmpty(SearchInput.Text) || e.KeyModifiers != KeyModifiers.None
            || !e.GetCurrentPoint(SearchInput).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual visual && visual.GetVisualAncestors().Prepend(visual).Contains(ClearSearchButton)) return;
        SearchInput.Focus();
        SearchInput.SelectAll();
        e.Handled = true;
    }
    private async Task ReturnFromSearch()
    {
        CancelSearch();
        SetSearchInput("");
        if (searchView && currentDirectory is { } root)
        {
            searchView = false;
            activeSearchText = null;
            if (!await OpenDirectory(root) && lastDirectoryError is DirectoryNotFoundException)
                await RefreshCurrentDirectory();
        }
        UpdateMenuState();
    }

    private async Task SearchCurrentDirectory()
    {
        searchInputCancellation?.Cancel();
        searchInputCancellation = null;
        observedSearchInput = SearchInput.Text ?? "";
        if (currentDirectory is not { IsLocal: true } root) { SetSearchStatus("请先打开本地文件夹。"); return; }
        var text = SearchInput.Text?.Trim() ?? "";
        if (text.Length == 0) { await ReturnFromSearch(); return; }
        CancelSearch();
        directoryRequest++;
        directoryCancellation?.Cancel();
        var expected = ++searchRequest;
        var cancellation = new CancellationTokenSource();
        searchCancellation = cancellation;
        searchBusy = true;
        SetSearchStatus("正在搜索…");
        UpdateMenuState();
        var progress = new Progress<int>(count =>
        {
            if (expected == searchRequest && searchBusy) SetSearchStatus($"正在搜索 · 已检查 {count} 项");
        });
        try
        {
            var result = await searches.SearchAsync(root, text, cancellation.Token, progress);
            if (expected != searchRequest || cancellation.IsCancellationRequested || windowCancellation.IsCancellationRequested) return;
            var (_, entries, names, _) = await PrepareEntriesAsync(result.Items, cancellation.Token, root);
            if (expected != searchRequest || cancellation.IsCancellationRequested || windowCancellation.IsCancellationRequested)
            { foreach (var entry in entries) entry.Dispose(); return; }
            var selected = searchView ? FileList.SelectedEntries.Select(entry => entry.Location).ToArray() : Array.Empty<ContentLocation>();
            var offset = searchView ? FileList.ScrollOffset : default;
            thumbnailLoader.Clear();
            FileList.SetEntries(Array.Empty<FileEntry>());
            foreach (var entry in currentEntries) entry.Dispose();
            currentEntries = entries;
            reading.Clear();
            pageCache?.ResetSourceVersions();
            searchView = true;
            WatchDirectory(root, recursive: true);
            activeSearchText = text;
            FileList.SetEntries(currentEntries, names);
            await FileList.WaitForLayoutAsync();
            if (expected != searchRequest || cancellation.IsCancellationRequested || windowCancellation.IsCancellationRequested) return;
            _ = PropertiesPanel.SelectAsync(null);
            ShowFolderView();
            FileList.RestoreView(selected, offset);
            searchViewSummary = $"搜索结果：{entries.Count} 项"
                + (result.SkippedDirectories > 0 ? $" · 跳过 {result.SkippedDirectories} 个不可访问位置" : "")
                + (result.Truncated ? " · 结果过多，请缩小关键词" : "");
            SetBrowsingStatus();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            if (expected != searchRequest || windowCancellation.IsCancellationRequested) return;
            SetSearchStatus($"搜索失败：{ex.Message}");
            if (ex is UnauthorizedAccessException) await accessErrors.ShowAsync(this, root, ex);
            else if (ex is DirectoryNotFoundException && searchView)
            {
                searchView = false;
                activeSearchText = null;
                await RefreshCurrentDirectory();
            }
        }
        finally
        {
            cancellation.Dispose();
            if (ReferenceEquals(searchCancellation, cancellation))
            {
                searchCancellation = null;
                searchBusy = false;
                if (!windowCancellation.IsCancellationRequested) UpdateMenuState();
            }
        }
    }

    private async Task RefreshCurrentDirectory()
    {
        if(!CanLeaveReader)return;
        // Reading keeps its snapshot. Refresh explicitly after returning to preview.
        if (ImageViewer.IsVisible) return;
        if (currentDirectory is not { } location)
        {
            if (OperatingSystem.IsMacOS())
            {
                try
                {
                    await RefreshTreeAsync(windowCancellation.Token);
                    StatusText.Text = "已更新 Finder 收藏与位置";
                }
                catch (OperationCanceledException) { }
            }
            return;
        }
        if (FileList.IsVisible) thumbnailLoader.RefreshVisibleAvailability();
        if (searchView && activeSearchText is not null)
        { SetSearchInput(activeSearchText); await SearchCurrentDirectory(); return; }
        var expectedRequest = directoryRequest + 1;
        if (await OpenDirectory(location, preserveView: true) || directoryRequest != expectedRequest) return;
        if (lastDirectoryError is not (DirectoryNotFoundException or FileNotFoundException)) return;
        try
        {
            await RefreshTreeAsync(directoryCancellation!.Token);
            if (directoryRequest != expectedRequest) return;
            RestoreTreeSelection();
        }
        catch (OperationCanceledException) { return; }
        var parent = sources.Resolve(location).GetParent(location);
        while (parent is not null)
        {
            expectedRequest = directoryRequest + 1;
            if (await OpenDirectory(parent))
            { StatusText.Text = "原目录已不存在，已返回可访问的上级目录。"; return; }
            if (directoryRequest != expectedRequest || lastDirectoryError is not (DirectoryNotFoundException or FileNotFoundException)) return;
            parent = sources.Resolve(parent).GetParent(parent);
        }
    }

    private IEnumerable<FolderNode> LocationRoots => folderRoots.SelectMany(root =>
        root.IsSection ? root.Children : new[] { root });

    private void AddOpenedLocation(FolderNode node)
    {
        var section = folderRoots.FirstOrDefault(root => root.IsSection && root.Name == "已打开文件夹");
        if (section is null)
        {
            section = new FolderNode("已打开文件夹", ContentLocation.Local("/"), sources,
                windowCancellation.Token, section: true);
            folderRoots.Add(section);
        }
        section.SetSectionChildren(section.Children.Append(node).ToArray());
        section.IsExpanded = true;
    }

    private void UpdateLocationRoots(IReadOnlyList<BrowserLocation> locations)
    {
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows())
        {
            var existing = LocationRoots.ToArray();
            var groups = new List<FolderNode>();
            FolderNode Locate(BrowserLocation item) => existing.FirstOrDefault(root => root.Name == item.Name
                && FileOrdering.PathComparer.Equals(root.Location.FilePath, item.Path))
                ?? new FolderNode(item.Name, ContentLocation.Local(item.Path), sources, windowCancellation.Token);
            foreach (var group in locations.GroupBy(item => item.Section))
            {
                if (OperatingSystem.IsWindows() && group.Key.Length == 0)
                {
                    groups.AddRange(group.Select(Locate));
                    continue;
                }
                var section = folderRoots.FirstOrDefault(root => root.IsSection && root.Name == group.Key)
                    ?? new FolderNode(group.Key, ContentLocation.Local("/"), sources, windowCancellation.Token, section: true);
                section.SetSectionChildren(group.Select(Locate).ToArray());
                groups.Add(section);
            }
            if (OperatingSystem.IsWindows())
                groups.AddRange(folderRoots.Where(root => !root.IsSection && !root.IsDriveRoot
                    && !locations.Any(item => FileOrdering.PathComparer.Equals(item.Path, root.Location.FilePath))));
            else if (folderRoots.FirstOrDefault(root => root.IsSection && root.Name == "已打开文件夹") is { } opened)
            {
                opened.SetSectionChildren(opened.Children.Where(root => Directory.Exists(root.Location.FilePath)
                    && !locations.Any(item => FileOrdering.PathComparer.Equals(item.Path, root.Location.FilePath))).ToArray());
                if (opened.Children.Count > 0) groups.Add(opened);
            }
            // Retain the same node objects so loaded descendants and expanded states survive refresh.
            for (var i = 0; i < groups.Count; i++)
            {
                var old = folderRoots.IndexOf(groups[i]);
                if (old < 0) folderRoots.Insert(i, groups[i]);
                else if (old != i) folderRoots.Move(old, i);
            }
            while (folderRoots.Count > groups.Count) folderRoots.RemoveAt(folderRoots.Count - 1);
            return;
        }
        foreach (var location in locations)
            if (!folderRoots.Any(root => FileOrdering.PathComparer.Equals(root.Location.FilePath, location.Path)))
                folderRoots.Add(new FolderNode(location.Name, ContentLocation.Local(location.Path), sources, windowCancellation.Token));
    }

    private void ApplyDetectedLocations(IReadOnlyList<BrowserLocation> locations)
    {
        synchronizingTree = true;
        try { UpdateLocationRoots(locations); }
        finally { synchronizingTree = false; }
        RestoreTreeSelection();
    }

    private async Task RefreshTreeAsync(CancellationToken token)
    {
        var locations = await Task.Run(PlatformBrowserLocations.GetLocations, token);
        token.ThrowIfCancellationRequested();
        UpdateLocationRoots(locations);
        treeIcons.Refresh();
        await FolderNode.RefreshRootsAsync(folderRoots.ToArray(), token);
    }

    private void TreeIconAttached(object? sender, VisualTreeAttachmentEventArgs e) => UpdateTreeIcon(sender);
    private void TreeIconContextChanged(object? sender, EventArgs e) => UpdateTreeIcon(sender);
    private void UpdateTreeIcon(object? sender)
    {
        if (sender is not Image image) return;
        if (visibleTreeIcons.Contains(image) && image.GetVisualRoot() is not null
            && image.DataContext is FolderNode { IsSection: false, IsPlaceholder: false } node)
            treeIcons.Attach(image, node);
        else treeIcons.Detach(image);
    }
    private void TreeIconDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Image image) { visibleTreeIcons.Remove(image); treeIcons.Detach(image); }
    }
    private void TreeIconViewportChanged(object? sender, Avalonia.Layout.EffectiveViewportChangedEventArgs e)
    {
        if (sender is not Image image) return;
        if (image.IsEffectivelyVisible && e.EffectiveViewport.Intersects(new Rect(image.Bounds.Size))) visibleTreeIcons.Add(image);
        else visibleTreeIcons.Remove(image);
        UpdateTreeIcon(image);
    }

    private async Task<(IReadOnlyList<ContentItem> Items, List<FileEntry> Entries, Controls.FileGrid.PreparedNames Names, ViewOrdering View)> PrepareEntriesAsync(
        IReadOnlyList<ContentItem> source, CancellationToken token, ContentLocation? searchRoot = null, ContentLocation? viewLocation = null)
    {
        while (true)
        {
            var view = viewLocation is null ? CurrentViewOrdering : OrderingFor(viewLocation);
            var sorting = view.Sort;
            var grouping = view.Group;
            var descending = view.GroupDescending;
            var result = await Task.Run(async () =>
            {
                token.ThrowIfCancellationRequested();
                using var preparation = ResourceBudget.Shared.Reserve("directory-preparation", checked(source.Count * 512L));
                var sorted = sorting.Apply(source, token);
                IReadOnlyList<ContentItem> items = grouping == ContentGroupField.None ? sorted : ContentGrouping.Groups(sorted, grouping, descending: descending)
                    .SelectMany(group => group.Items).ToArray();
                token.ThrowIfCancellationRequested();
                var entries = new List<FileEntry>(items.Count);
                try
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var entry = new FileEntry(items[i]);
                        entries.Add(entry);
                        if (searchRoot is not null) entry.SetSearchRoot(searchRoot);
                        if ((i + 1) % 256 == 0) await Task.Yield();
                    }
                }
                catch { foreach (var entry in entries) entry.Dispose(); throw; }
                return (Items: items, Entries: entries);
            }, token);
            try
            {
                var names = await FileList.PrepareNamesAsync(result.Entries, token);
                if (!token.IsCancellationRequested && view == (viewLocation is null ? CurrentViewOrdering : OrderingFor(viewLocation)))
                    return (result.Items, result.Entries, names, view);
            }
            catch
            {
                foreach (var entry in result.Entries) entry.Dispose();
                throw;
            }
            foreach (var entry in result.Entries) entry.Dispose();
            token.ThrowIfCancellationRequested();
        }
    }

    private void ClearUnavailableDirectory()
    {
        ShowFolderView();
        reading.Clear();
        FileList.SetEntries(Array.Empty<FileEntry>());
        foreach (var entry in currentEntries) entry.Dispose();
        currentEntries.Clear();
        _ = PropertiesPanel.SelectAsync(null);
        UpdateMenuState();
    }

    private void RestoreTreeSelection()
    {
        FolderNode? Find(IEnumerable<FolderNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (!node.IsSection && node.Location == currentDirectory) return node;
                if (Find(node.Children.Where(child => !child.IsPlaceholder)) is { } found) return found;
            }
            return null;
        }
        synchronizingTree = true;
        try { FolderTree.SelectedItem = Find(folderRoots); }
        finally { synchronizingTree = false; }
    }

    private async Task LoadTreeNodeForUser(FolderNode node)
    {
        await node.LoadChildrenAsync();
        if (node.LoadException is { } error
            && (error is UnauthorizedAccessException || !node.Location.IsLocal && error is InvalidDataException)
            && reportedTreeFailures.GetValueOrDefault(node, -1) != node.LoadAttempt && !windowCancellation.IsCancellationRequested)
        {
            reportedTreeFailures[node] = node.LoadAttempt;
            if (!node.Location.IsLocal && error is InvalidDataException) await accessErrors.ShowArchiveAsync(this, node.Location, error);
            else await accessErrors.ShowAsync(this, node.Location, error);
        }
    }
    private void Move(int delta)=>ActiveReaderSession?.Move(delta);
    private void MoveImagePages(int delta)
    {
        PausePlayback();
        if (!ImageViewer.IsVisible) return;
        if (IsFixedPageStrip)
        {
            if (PageStrip.AdjacentPage(delta) is { } target) GoToReadingPage(target);
            return;
        }
        if (reading.DoublePage && reading.MixedLayout is not null) { _ = MoveMixedAsync(delta); return; }
        if (reading.MoveSpread(delta)) QueuePageTurn(delta);
    }
    private void FocusPreview()
    {
        if(ActiveReaderSession is { } session)session.Focus();
        else if(FileList.IsVisible)FileList.Focus();
        else ReaderArea.Focus();
    }
    private void SidebarSectionClick(object? sender, RoutedEventArgs e)
    {
        if (!ReaderInteraction.CanChangeLayout) return;
        SidebarTabs.SelectedIndex = ReferenceEquals(sender, SidebarContentsButton) ? 1
            : ReferenceEquals(sender, SidebarBookmarksButton) ? 2 : 0;
        sidebarVisible = true;
        floatingSidebarShown = sidebarFloating;
        UpdateSidebarLayout();
        UpdateMenuState();
        SaveWindowPreferences();
    }

    private void ToggleSidebar()
    {
        if (!ReaderInteraction.CanChangeLayout) return;
        var expand = !AnySidebarPanelVisible;
        sidebarVisible = expand;
        floatingSidebarShown = expand && sidebarFloating;
        if (!expand) floatingPropertiesShown = false;
        UpdateSidebarLayout();
        UpdateMenuState();
        SaveWindowPreferences();
    }

    private void UpdateSidebarLayout()
    {
        RememberSidebarSizes();
        SidebarShell.ColumnDefinitions[0].Width = new GridLength(SidebarRailWidth);
        var pinned = HasPinnedSidebar;
        ContentGrid.ColumnDefinitions[0].MinWidth = pinned ? MinimumSidebarWidth : SidebarRailWidth;
        ContentGrid.ColumnDefinitions[0].Width = new GridLength(pinned ? Math.Max(MinimumSidebarWidth, sidebarWidth) : SidebarRailWidth);
        ContentGrid.ColumnDefinitions[1].Width = new GridLength(pinned ? 5 : 0);
        SidebarSplitter.IsVisible = pinned;
        Sidebar.IsVisible = NavigationPanelVisible;
        PropertiesSidebar.IsVisible = PropertiesCard.IsVisible = PropertiesPanelVisible;
        SidebarHost.IsVisible = NavigationPanelVisible || PropertiesPanelVisible;
        ApplySidebarPresentation();
        SidebarExpandGlyph.Data = Geometry.Parse(AnySidebarPanelVisible
            ? "M 12,3 L 6,9 L 12,15 M 18,3 L 12,9 L 18,15"
            : "M 2,3 L 8,9 L 2,15 M 8,3 L 14,9 L 8,15");
        var action = AnySidebarPanelVisible ? "收起侧边栏面板" : "展开侧边栏面板";

        Avalonia.Automation.AutomationProperties.SetName(SidebarExpandButton, action);
        ConstrainSidebarRows();
        UpdateSidebarTabVisibility();
        UpdateReaderMinimumSize();
    }

    private void RememberSidebarSizes()
    {
        // Only take the actually reserved column, never a collapsed rail or a popup's stale bounds.
        if (SidebarSplitter.IsVisible && ContentGrid.ColumnDefinitions[0].ActualWidth > SidebarRailWidth)
            sidebarWidth = Math.Max(MinimumSidebarWidth, ContentGrid.ColumnDefinitions[0].Width.Value);
    }

    private void UpdateSidebarTabVisibility()
    {
        FolderTree.IsVisible = SidebarTabs.SelectedIndex == 0;
        var entries = new[] { SidebarFilesButton, SidebarContentsButton, SidebarBookmarksButton };
        for (var index = 0; index < entries.Length; index++)
            entries[index].Classes.Set("active", NavigationPanelVisible && SidebarTabs.SelectedIndex == index);
        SidebarPropertiesButton.Classes.Set("active", PropertiesPanelVisible);
        SidebarPanelTitle.Text = SidebarTabs.SelectedIndex == 1 ? "目录" : SidebarTabs.SelectedIndex == 2 ? "书签" : "文件";
        UpdateSidebarSelectionSeam();
        var revealEpubChapter = !epubContentsVisible && NavigationPanelVisible && SidebarTabs.SelectedIndex == 1;
        epubContentsVisible = NavigationPanelVisible && SidebarTabs.SelectedIndex == 1;
        _ = EnsureDocumentContentsAsync();
        if (revealEpubChapter) RefreshCurrentEpubChapter(reveal: true);
        if(sidebarVisible&&SidebarTabs.SelectedIndex==2){if(IsEpub)_=LoadEpubBookmarksAsync();else if(IsPdf)_=LoadPdfBookmarksAsync();else _=LoadTextBookmarksAsync();}
    }

    private void ConstrainSidebarRows() => UpdateSidebarPopupBounds();

    private void UpdateReaderMinimumSize()
    {
        var columns = ContentGrid.ColumnDefinitions;
        var reading = ImageViewer.IsVisible || IsText || IsEpub || IsSpreadsheet;
        StatusText.TextWrapping=reading?Avalonia.Media.TextWrapping.NoWrap:Avalonia.Media.TextWrapping.Wrap;
        StatusText.TextTrimming=reading?Avalonia.Media.TextTrimming.CharacterEllipsis:Avalonia.Media.TextTrimming.None;
        var sidebar = HasPinnedSidebar;
        var frame = Content is Control root ? new Size(Math.Max(0,Bounds.Width-root.Bounds.Width),Math.Max(0,Bounds.Height-root.Bounds.Height)) : default;
        // Keep the center usable while reserving visible side panels; the physical work area remains the upper limit.
        var availableCenter = Math.Max(1,MaxWidth-frame.Width-(sidebar?MinimumSidebarWidth+5:SidebarRailWidth));
        var actionsWidth = ReadingActions.IsVisible ? ReadingActions.Width + ReadingActions.Margin.Left + ReadingActions.Margin.Right : 0;
        columns[2].MinWidth = Math.Min(WindowLayoutMetrics.MinimumContentWidth + actionsWidth,availableCenter);
        var maximumSidebar = Math.Max(MinimumSidebarWidth,MaxWidth-frame.Width-columns[2].MinWidth-5);
        if(sidebar&&columns[0].Width.IsAbsolute&&columns[0].Width.Value>maximumSidebar)
            columns[0].Width=new GridLength(maximumSidebar);
        Grid.SetColumnSpan(StatusText, ReadingFooter.IsVisible ? 1 : 2);
        var footerWidth = Math.Max(640, PageNavigationControls.DesiredSize.Width + 84 + 24);
        var statusWidth = ReadingFooter.IsVisible ? 220 + 12 + footerWidth + 16 : 0;
        MinWidth = Math.Min(MaxWidth, Math.Ceiling(frame.Width+Math.Max(Math.Max(820, statusWidth), columns[2].MinWidth
            + (sidebar ? columns[0].Width.Value + 5 : SidebarRailWidth))));
        static double VisibleHeight(Control control) => control.IsVisible
            ? control.Bounds.Height + control.Margin.Top + control.Margin.Bottom : 0;
        var readerHeight = WindowLayoutMetrics.MinimumContentHeight + VisibleHeight(MainMenu) + VisibleHeight(NavigationBar) + VisibleHeight(NavigationSeparator)
            + VisibleHeight(StatusBar) + frame.Height;
        MinHeight = Math.Min(MaxHeight, Math.Ceiling(readerHeight));
    }

    private void UpdateMenuState()
    {
        ReadingRetryButton.IsVisible=IsEpub&&EpubView.CanRetryPage;
        UpdateTextBookmarks();
        UpdateReadingConstraint(ActiveReaderSession);
        ReadingActions.IsVisible = TextBookmarkButton.IsVisible;
        UpdateReaderMinimumSize();
        TextFindSeparator.IsVisible = TextFindMenu.IsVisible = Controls.TextReaderView.FindEnabled;
        TextFindMenu.IsEnabled = Controls.TextReaderView.FindEnabled && IsText && TextView.Document is not null;
        UpdatePlaybackControls();
        UpdateAdjacentFolderMenu();
        foreach (var item in ThumbnailSizeMenu.Items.OfType<MenuItem>())
            item.IsChecked = item.Tag is ThumbnailSize size && size == FileList.ThumbnailSize;
        var readingMode = ImageViewer.IsVisible;
        var single = FileList.SelectedEntries.Count == 1;
        FolderViewMenu.IsEnabled = currentDirectory is not null;
        RefreshFolderButton.IsEnabled = RefreshMenu.IsEnabled = currentDirectory is not null || OperatingSystem.IsMacOS();
        BackFolderButton.IsEnabled = !navigatingHistory && navigationHistory.CanBack;
        ForwardFolderButton.IsEnabled = !navigatingHistory && navigationHistory.CanForward;
        ParentFolderButton.IsEnabled = currentDirectory is not null
            && sources.Resolve(currentDirectory).GetParent(currentDirectory) is not null;
        FolderViewMenu.IsChecked = FileList.IsVisible;
        ReadingViewMenu.IsChecked = readingMode;
        ReadingViewMenu.IsEnabled = !readingMode && single && FileList.SelectedEntry is { IsDirectory: false } entry
            && !entry.Item.IsPackage;
        PreviousPageMenu.IsEnabled = FirstPageButton.IsEnabled = readingMode && reading.CanMovePrevious;
        NextPageMenu.IsEnabled = LastPageButton.IsEnabled = readingMode && reading.CanMoveNext;
        PageJumpButton.IsEnabled = readingMode && reading.Pages.Count > 0;
        PageJumpInput.IsEnabled = PageJumpButton.IsEnabled;
        if (!readingMode) { PageJumpInput.Text = string.Empty; PageJumpError.IsVisible = false; }
        ReadingFooter.IsVisible = readingMode;
        PageJumpInput.IsVisible = PageJumpButton.IsVisible = true;
        ReadingDirectionMenu.IsVisible = !IsMarkdown;
        PageNumberText.MinWidth = 120;
        if (!IsEpub)
            PageNumberText.Text = !readingMode ? "0 / 0" : reading.Current is null ? $"页码：— / {reading.Pages.Count}"
                : reading.SpreadStart == reading.SpreadEnd ? $"页码：{reading.Index + 1} / {reading.Pages.Count}"
                    : $"页码：{reading.SpreadStart + 1}–{reading.SpreadEnd + 1} / {reading.Pages.Count}";
        PageLayoutMenu.IsEnabled = ReadingDirectionMenu.IsEnabled = readingMode;
        PageLayoutButton.IsEnabled = readingMode;
        var wideLayout = IsText ? TextView.Wide : IsEpub ? EpubView.DisplayPages == 2 : reading.DoublePage;
        DoublePageIcon.IsVisible = wideLayout;
        SinglePageIcon.IsVisible = !wideLayout;
        var currentLayout = wideLayout ? "双页" : "单页";
        var layoutStatus = IsMarkdown ? $"当前纸面：{currentLayout}尺寸" : $"当前布局：{currentLayout}";
        ToolTip.SetTip(PageLayoutButton, layoutStatus);
        Avalonia.Automation.AutomationProperties.SetName(PageLayoutButton, layoutStatus);
        var layoutTarget = reading.DoublePage ? "单页" : "双页";
        PageLayoutMenu.Header = IsMarkdown ? $"纸面尺寸：{layoutTarget}" : $"页面布局：{layoutTarget}";
        NextShortcutText.Text = FixedPagesLeftward ? "← / 鼠标右键" : "→ / 鼠标左键";
        PreviousShortcutText.Text = FixedPagesLeftward ? "→ / 鼠标左键" : "← / 鼠标右键";
        FitHeightMenu.IsEnabled = FitWidthMenu.IsEnabled = FitMenu.IsEnabled = ActualSizeMenu.IsEnabled = readingMode && !IsMediaReading && !IsFixedPageStrip;
        RotateLeftMenu.IsEnabled = RotateRightMenu.IsEnabled = RotateHalfMenu.IsEnabled = CanRotatePage;
        RotateLeftButton.IsEnabled = RotateRightButton.IsEnabled = CanRotatePage;
        FlipHorizontalMenu.IsEnabled = FlipVerticalMenu.IsEnabled = CanRotatePage;
        ResetRotationMenu.IsEnabled = CanRotatePage && (pageRotation != 0 || pageFlipHorizontal || pageFlipVertical);
        FitHeightMenu.IsChecked = readingMode && displayedZoomMode == ReadingZoomMode.FitHeight;
        FitWidthMenu.IsChecked = readingMode && displayedZoomMode == ReadingZoomMode.FitWidth;
        FitMenu.IsChecked = readingMode && displayedZoomMode == ReadingZoomMode.FitWindow;
        ActualSizeMenu.IsChecked = readingMode && displayedZoomMode == ReadingZoomMode.ActualSize;
        UpdateZoomPercent();
        FullscreenMenu.IsChecked = WindowState == WindowState.FullScreen;
        SearchInput.IsEnabled = currentDirectory is { IsLocal: true };
        var folderName = currentDirectory is null ? null : Path.GetFileName(Path.TrimEndingDirectorySeparator(currentDirectory.FilePath));
        SearchInput.Watermark = currentDirectory is { IsLocal: false } ? "包内搜索尚未实现" : currentDirectory is null ? "打开文件夹后搜索"
            : $"在 {(string.IsNullOrEmpty(folderName) ? currentDirectory.DisplayPath : folderName)} 中搜索";
        UpdateOfficeMenuState();
        if(IsMediaReading||IsStaticMediaReading||IsFixedPageStrip)ApplyReaderCapabilities(PageSession);
        UpdateReaderInteraction();
    }

    private void TogglePropertiesClick(object? sender, RoutedEventArgs e)
    {
        if (!ReaderInteraction.CanChangeLayout) return;
        if (propertiesFloating)
        {
            floatingPropertiesShown = !PropertiesPanelVisible;
            PropertiesPanel.IsVisible = true;
        }
        else PropertiesPanel.IsVisible = !sidebarVisible || !PropertiesPanel.IsVisible;
        sidebarVisible = true;
        UpdateSidebarLayout(); UpdateMenuState(); SaveWindowPreferences();
    }

    private MenuItem DisabledItem(string text) => new() { Header = text, IsEnabled = false };

    private void UpdateThumbnailResolution() =>
        thumbnailLoader.SetPixelSide((int)Math.Ceiling(Math.Max(FileList.ThumbnailWidth, FileList.ThumbnailHeight) * RenderScaling));

    private void PopulateThumbnailSizeMenu(MenuItem menu)
    {
        foreach (var (size, label) in new[] { (ThumbnailSize.Small, "小"), (ThumbnailSize.Large, "大") })
        {
            var item = new MenuItem { Header = label, Tag = size, ToggleType = MenuItemToggleType.Radio,
                IsChecked = size == FileList.ThumbnailSize };
            item.Click += (_, _) =>
            {
                FileList.SetThumbnailSize(size);
                UpdateThumbnailResolution();
                foreach (var sibling in menu.Items.OfType<MenuItem>()) sibling.IsChecked = Equals(sibling.Tag, size);
                UpdateMenuState();
                try { thumbnailSettings.Save(size); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                { StatusText.Text = "缩略图尺寸在本次运行生效，但无法保存到本机。"; }
            };
            menu.Items.Add(item);
        }
    }

    private void PopulateSortMenu(MenuItem menu)
    {
        menu.Items.Clear();
        void Add(string label, bool selected, Action action)
        {
            var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.CheckBox, IsChecked = selected };
            item.Click += (_, _) => { action(); ApplySort(); };
            menu.Items.Add(item);
        }
        foreach (var (field, label) in new[] { (ContentSortField.Name, "名称"), (ContentSortField.Modified, "修改时间"),
            (ContentSortField.Size, "大小"), (ContentSortField.Type, "类型") })
            Add(label, sortOptions.Field == field, () => sortOptions = sortOptions with { Field = field });
        menu.Items.Add(new Separator());
        Add("升序", !sortOptions.Descending, () => sortOptions = sortOptions with { Descending = false });
        Add("降序", sortOptions.Descending, () => sortOptions = sortOptions with { Descending = true });
        menu.Items.Add(new Separator());
        Add("文件夹参与排序", sortOptions.MixDirectories, () =>
        {
            mixDirectories = !mixDirectories;
            sortOptions = sortOptions with { MixDirectories = mixDirectories };
            try { sortSettings.SaveMixDirectories(mixDirectories); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            { StatusText.Text = "文件夹参与排序在本次运行生效，但无法保存到本机。"; }
        });
    }

    private int sortRequest;
    private CancellationTokenSource? sortCancellation;
    private readonly SemaphoreSlim sortSlot = new(1);
    private async void ApplySort()
    {
        if (currentDirectory is { } location) RememberOrdering(location, CurrentViewOrdering);
        _ = RefreshAdjacentFoldersAsync();
        var request = ++sortRequest;
        var directory = directoryRequest;
        var source = currentEntries;
        var sorting = sortOptions;
        var grouping = groupField;
        var descending = groupDescending;
        sortCancellation?.Cancel();
        FileList.CancelPendingLayout();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(windowCancellation.Token);
        sortCancellation = cancellation;
        var token = cancellation.Token;
        var entered = false;
        try
        {
            (ContentItem[] Items, List<FileEntry> Entries) Sort()
            {
                var ordered = ContentGrouping.Groups(sorting.Apply(source.Select(entry =>
                    { token.ThrowIfCancellationRequested(); return entry.Item; })), grouping, descending: descending)
                    .SelectMany(group => group.Items).ToArray();
                token.ThrowIfCancellationRequested();
                var byItem = source.ToDictionary(entry => entry.Item);
                return (Items: ordered, Entries: ordered.Select(item => byItem[item]).ToList());
            }
            await sortSlot.WaitAsync(token);
            entered = true;
            var result = source.Count <= 128 ? Sort() : await Task.Run(Sort, token);
            if (token.IsCancellationRequested || request != sortRequest || directory != directoryRequest || !ReferenceEquals(source, currentEntries)) return;
            currentEntries = result.Entries;
            FileList.ReorderEntries(currentEntries);
            await FileList.WaitForLayoutAsync();
            if (token.IsCancellationRequested || request != sortRequest || directory != directoryRequest
                || !ReferenceEquals(currentEntries, result.Entries)) return;
            var currentPage = reading.Current?.Location;
            if (currentDirectory is not null) OpenFolderReadingSequence(currentDirectory,
                currentDirectory.IsLocal ? result.Items : OrderReadingItems(directoryReadingItems), currentPage);
            if (ImageViewer.IsVisible)
            {
                if (!PageStrip.IsVisible && !reading.DoublePage && displayedPageNumbers is not null && !PageTurnEffect.IsVisible && !ReadingLoadingIndicator.IsVisible)
                {
                    // A settled single image is unchanged by sorting; only its
                    // position in the new sequence needs to be remapped.
                    displayedPageNumbers = (reading.Index, reading.SpreadStart, reading.SpreadEnd, reading.Pages.Count);
                    PageJumpInput.Text = (reading.Index + 1).ToString();
                }
                else ShowPageCore(true); // Re-resolve paired or pending content in the new sequence.
            }
            PopulateSortMenu(SortMenu);
            PopulateGroupMenu(GroupMenu);
            UpdateMenuState();
            UpdateBrowsingStatus();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (entered) sortSlot.Release();
            if (ReferenceEquals(sortCancellation, cancellation)) sortCancellation = null;
        }
    }

    private void PopulateGroupMenu(MenuItem menu, bool hideUnavailable = false)
    {
        menu.Items.Clear();
        foreach (var (field, label) in new[] { (ContentGroupField.None, "不分组"), (ContentGroupField.Name, "名称"),
            (ContentGroupField.Type, "类型"), (ContentGroupField.Modified, "修改日期"), (ContentGroupField.Size, "大小") })
        {
            var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.CheckBox, IsChecked = groupField == field };
            item.Click += (_, _) =>
            {
                groupField = field;
                FileList.SetGrouping(field, groupDescending, reflow: false);
                ApplySort();
            };
            menu.Items.Add(item);
        }
        if (hideUnavailable && groupField == ContentGroupField.None) return;
        menu.Items.Add(new Separator());
        foreach (var descending in new[] { false, true })
        {
            var direction = new MenuItem { Header = descending ? "降序" : "升序", ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = groupDescending == descending, IsEnabled = groupField != ContentGroupField.None };
            direction.Click += (_, _) =>
            {
                groupDescending = descending;
                FileList.SetGrouping(groupField, groupDescending, reflow: false);
                ApplySort();
            };
            menu.Items.Add(direction);
        }
    }

    private void ShowFileContextMenu(Control host, FileEntry? target) => ShowFileContextMenuAt(host, target, null);
    private void ShowFileContextMenuAt(Control host, FileEntry? target, Point? anchor)
    {
        var items = new List<object>();
        MenuItem ActionItem(string label, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }
        var readingView = ImageViewer.IsVisible;
        var canRefresh = !readingView && CanLeaveReader && (currentDirectory is not null || OperatingSystem.IsMacOS());
        var refresh = ActionItem("刷新", () => RefreshFolderClick(null, new RoutedEventArgs()), canRefresh);
        MenuItem? extraction = null;
        MenuItem? textCopy = null;
        var webDocument = CurrentWebFindSource;
        string? webSelection = null;
        if (target is null)
        {
            items.Add(refresh);
            var thumbnailMenu = new MenuItem { Header = "缩略图大小" };
            PopulateThumbnailSizeMenu(thumbnailMenu);
            items.Add(thumbnailMenu);
            var contextGroup = new MenuItem { Header = "分组" };
            PopulateGroupMenu(contextGroup, hideUnavailable: true);
            items.Add(contextGroup);
            var contextSort = new MenuItem { Header = "排序" };
            PopulateSortMenu(contextSort);
            items.Add(contextSort);
        }
        else
        {
            var single = readingView || FileList.SelectedEntries.Count == 1;
            items.Add(ActionItem("打开", () => OpenSelectedClick(null, new RoutedEventArgs()), single && !readingView && CanLeaveReader));
            items.Add(ActionItem("使用默认应用打开", () => OpenExternalFile(target.Location), single && target.Location.IsLocal));
            items.Add(ActionItem(OperatingSystem.IsMacOS() ? "在 Finder 中显示" : "在资源管理器中显示",
                () => RevealInSystem(target.Location), single && target.Location.IsLocal));
            items.Add(refresh);
            items.Add(new Separator());
            var canSelectText = ActiveReaderSession?.Capabilities.HasFlag(ReaderCapabilities.TextSelection) == true;
            if (canSelectText)
                items.Add(ActionItem(ReaderTextSelectionActive ? "退出文字识别" : "文字识别",
                    () => _ = ToggleReaderTextSelectionAsync(anchor), ReaderInteraction.CanNavigate
                        && (ReaderTextSelectionActive || officePages is not null || !CanSelectPageText || FindImageTextPage(anchor) is not null)));
            if (readingView && IsText)
                items.Add(ActionItem("页面内查找", () =>
                {
                    readerFocusWork.Cancel();
                    TextView.ShowFind();
                }, TextView.CanFind));
            if (IsMarkdown || IsEpub)
                items.Add(ActionItem("页面内查找", () => { readerFocusWork.Cancel(); ShowWebFind(); }, CanUseWebFind));
            if (canSelectText)
            {
                textCopy = ActionItem("复制", () => _ = CopyReaderSelectionAsync(webSelection, webDocument), CanCopyReaderSelection);
                items.Add(textCopy);
            }
            if (readingView && ActiveReaderSession?.Capabilities.HasFlag(ReaderCapabilities.FitZoom) == true
                && ReaderInteraction.CanChangeLayout)
            {
                var zoom = new MenuItem { Header = "缩放" };
                foreach (var (label, mode) in new[]
                {
                    ("适合高度", ReadingZoomMode.FitHeight), ("适合宽度", ReadingZoomMode.FitWidth),
                    ("原始尺寸", ReadingZoomMode.ActualSize), ("适合窗口", ReadingZoomMode.FitWindow)
                })
                {
                    var option = ActionItem(label, () => SelectZoomMode(mode));
                    option.ToggleType = MenuItemToggleType.Radio;
                    option.IsChecked = zoomMode == mode;
                    zoom.Items.Add(option);
                }
                items.Add(zoom);
            }
            AddPlaybackMenuItems(items);
            if (currentDirectory is { IsLocal: false }) extraction = CreateExtractionMenu(target);
            if (readingView && extraction is not null) items.Add(extraction);
            items.Add(CreateTransferMenu(target, move: false));
            items.Add(CreateTransferMenu(target, move: true));
            items.Add(new Separator());
            if (!readingView && extraction is not null) items.Add(extraction);
            if (!readingView && target.Location.IsLocal)
                items.Add(ActionItem("重命名", () => { _ = RenameTargetAsync(target); }, CanRename(target)));
            items.Add(ActionItem(OperatingSystem.IsMacOS() ? "移动到废纸篓" : "移动到回收站",
                () => { _ = DeleteTargetAsync(target); }, CanDelete(target)));
        }
        activeContextMenu?.Close();
        host.ContextMenu?.Close();
        var menu = new ContextMenu { ItemsSource = VisibleContextItems(items, textCopy), Placement = PlacementMode.Pointer };
        void ExtractionAvailabilityChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == IsEnabledProperty)
                menu.ItemsSource = VisibleContextItems(items, textCopy);
        }
        if (extraction is not null) extraction.PropertyChanged += ExtractionAvailabilityChanged;
        if (anchor is { } point)
        {
            // Native mouse events don't update Avalonia's last pointer location.
            menu.Placement = PlacementMode.AnchorAndGravity;
            menu.PlacementRect = new Rect(point, new Size(1, 1));
            menu.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft;
            menu.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight;
        }
        var readingFocus=ImageViewer.IsVisible?CaptureReaderFocus():null;
        menu.Closed+=(_,_)=>
        {
            if (extraction is not null)
            {
                extraction.PropertyChanged -= ExtractionAvailabilityChanged;
                CancelExtractionMenuProbe(extraction);
            }
            var pending=readingFocus;readingFocus=null;
            _=RestoreReaderFocusAsync(pending);
        };
        activeContextMenu = menu;
        host.ContextMenu = menu;
        if (textCopy is { } copy && webDocument is not null && (ReaderTextSelectionActive || webFindPopup.IsOpen))
            _ = OpenWithWebSelectionAsync(copy);
        else menu.Open(host);

        async Task OpenWithWebSelectionAsync(MenuItem copy)
        {
            // A native WebView may clear its DOM selection when the menu takes focus.
            var text = await ReadWebReaderSelectionAsync(anchor);
            if (windowCancellation.IsCancellationRequested || !ReferenceEquals(activeContextMenu, menu)
                || !ReferenceEquals(host.ContextMenu, menu) || !ReferenceEquals(CurrentWebFindSource, webDocument)) return;
            webSelection = text;
            copy.IsEnabled = !string.IsNullOrEmpty(text);
            menu.Open(host);
        }
    }

    private static List<object> VisibleContextItems(IEnumerable<object> items, MenuItem? keepDisabled)
    {
        var visible = new List<object>();
        Separator? pending = null;
        foreach (var item in items)
        {
            if (item is Separator separator)
                pending = separator;
            else if (item is MenuItem menu && (menu.IsEnabled || ReferenceEquals(menu, keepDisabled)))
            {
                if (pending is not null && visible.Count > 0) visible.Add(pending);
                pending = null;
                visible.Add(item);
            }
        }
        return visible;
    }

    private static FileEntry? ContextTarget(object? source)
    {
        if (source is not Visual visual) return null;
        return visual.GetVisualAncestors().Prepend(visual).OfType<Control>()
            .Select(control => control.DataContext).OfType<FileEntry>().FirstOrDefault();
    }

    private async void RevealInSystem(ContentLocation location)
    {
        try
        {
            await launcher.RevealAsync(location);
            if (!windowCancellation.IsCancellationRequested) StatusText.Text = "已请求系统定位";
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        { if (!windowCancellation.IsCancellationRequested) StatusText.Text = $"无法在系统中定位：{ex.Message}"; }
    }

    private void JumpPageClick(object? sender, RoutedEventArgs e)
    {
        if(!ReaderInteraction.CanNavigate)return;
        if (IsEpub) { JumpEpubChapter(); return; }
        if (IsText) { JumpTextPage(); return; }
        if (!ImageViewer.IsVisible || reading.Pages.Count == 0) return;
        if (!int.TryParse(PageJumpInput.Text, out var page) || page < 1 || page > reading.Pages.Count)
        {
            PageJumpError.Text = $"请输入 1—{reading.Pages.Count} 之间的整数。";
            PageJumpError.IsVisible = true;
            PageJumpInput.Focus();
            PageJumpInput.SelectAll();
            return;
        }
        PageJumpError.IsVisible = false;
        GoToReadingPage(page - 1);
        PageJumpInput.Text = (reading.Index + 1).ToString();
        FocusPreview();
    }

    private void PageJumpInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; JumpPageClick(sender, e); }
    }
    private Task ShowInformation(string title, string message) => ShowInformation(title,
        new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });

    private async Task ShowInformation(string title, Control content, bool showCloseButton = true)
    {
        var layout = new StackPanel { Margin = new Thickness(20), Spacing = 18, Children = { content } };
        var dialog = new Window { Title = title, Width = 460, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = layout };
        if (showCloseButton)
        {
            var close = new Button { Content = "关闭", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
            close.Click += (_, _) => dialog.Close();
            layout.Children.Add(close);
        }
        dialog.KeyDown += (_, args) => { if (args.Key == Key.Escape) { args.Handled = true; dialog.Close(); } };
        if (OperatingSystem.IsMacOS()) dialog.Classes.Add("mac");
        await dialog.ShowDialog(this);
        FocusPreview();
    }
    private async void AppreciationClick(object? sender, RoutedEventArgs e)
    {
        using var stream = AssetLoader.Open(new Uri("avares://LazyCat/Assets/AppreciationCode.jpg"));
        using var artwork = new Bitmap(stream);
        var image = new Image { Source = artwork, Height = 420, Stretch = Stretch.Uniform };
        Avalonia.Automation.AutomationProperties.SetName(image, "赏赞码");
        await ShowInformation("赏赞", image, showCloseButton: false);
    }
    private async void VersionClick(object? sender, RoutedEventArgs e) => await ShowInformation("版本说明",
        new Controls.ProductBrand { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center }, showCloseButton: false);
    private async void AboutClick(object? sender, RoutedEventArgs e) => await ShowInformation(ProductIdentity.About,
        ProductIdentity.Name + "\n以漫画和图片阅读为核心，附带部分文件浏览与管理功能。\n使用 .NET 10 与 Avalonia；Windows 与 Mac 共用源码。");
    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (MediaTransportOwnsKey(e)) return;
        if (sidebarSettingsWindow is { IsVisible: true }) return;
        if (IsRenameSource(e.Source)) return;
        if (e.Handled) return;
        var command = (e.KeyModifiers & (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) != 0;
        if (command && e.Key is Key.O or Key.D)
        {
            e.Handled = true;
            if (e.Key == Key.O) await PickFile();
            else await PickFolder();
            return;
        }
        if(PlaybackMenuOpen)return;
        if(IsEpub&&e.Key is not (Key.F5 or Key.F11 or Key.Tab))return; // EPUB navigation has one managed/native route.
        if (IsText && e.Key is not (Key.F5 or Key.F11 or Key.Tab)) return;
        if (IsMarkdown && e.Key is not (Key.F5 or Key.F11 or Key.Tab)) return;
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (IsSpreadsheet && e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End) return;
        // The file grid owns selection keys; page navigation only applies in reading mode.
        if (!ImageViewer.IsVisible && e.Key is Key.Left or Key.Right or Key.Home or Key.End) return;
        switch (e.Key)
        {
            case Key.Right: MovePhysical(1); break;
            case Key.Left: MovePhysical(-1); break;
            case Key.Home: FirstClick(null, e); break;
            case Key.End: LastClick(null, e); break;
            case Key.F11: FullscreenClick(null, e); break;
            case Key.Tab: ToggleSidebar(); break;
            case Key.F5: await RefreshCurrentDirectory(); break;
            default: return;
        }
        e.Handled = true;
    }
    private async void OnGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        if(IsTextBookmarkKey(e))return;
        if (sidebarSettingsWindow is { IsVisible: true }) return;
        if (!e.Handled && IsMediaReading && !PlaybackMenuOpen && e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && e.Source is not TextBox)
        { mediaPreview?.TogglePlayback(); e.Handled = true; return; }
        if (MediaTransportOwnsKey(e)) return;
        if (HandleQuickLook(e)) return;
        if (e.Key == Key.Escape && fileOperationWaitingCancellation is { } waiting)
        { waiting.Cancel(); e.Handled = true; return; }
        if (PlaybackMenuOpen || HandleWebFindKey(e)) return;
        if (await HandleReaderTextSelectionKeyAsync(e)) return;
        if (IsPageLayoutShortcut(e))
        {
            e.Handled = true;
            if (ReaderInteraction.CanChangeLayout)
            {
                PausePlayback();
                await TogglePageLayoutAsync();
            }
            return;
        }
        if (HandleEpubKey(e) || HandleTextKey(e) || HandlePageStripKey(e)) return;
        if (autoPlaying && e.Key == Key.Escape && e.Source is not TextBox && (!IsLocalFilePreview || !CanLeaveReader))
        { PausePlayback(); e.Handled = true; return; }
        if (e.Key is not (Key.Escape or Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt)) PausePlayback();
        if (IsRenameSource(e.Source)) return;
        if (ReferenceEquals(e.Source, ZoomPercentInput) && e.Key is not (Key.F5 or Key.F11)) return;
        if (HandleFileOperationKey(e)) return;
        if (e.Key == Key.Escape && FileList.IsSelectingRectangle) return;
        if ((ReferenceEquals(e.Source, PageJumpInput) || ReferenceEquals(e.Source, SearchInput) || ReferenceEquals(e.Source, ZoomPercentInput))
            && e.Key is Key.Back or Key.Left or Key.Right or Key.Home or Key.End or Key.Enter) return;
        if (e.Key == Key.Escape && (searchBusy || searchView || searchInputCancellation is not null))
        { e.Handled = true; await ReturnFromSearch(); return; }
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            await RefreshCurrentDirectory();
        }
        else if (e.Key == Key.F11)
        {
            e.Handled = true;
            FullscreenClick(null, e);
        }
        else if (e.Key == Key.Back)
        {
            e.Handled = true;
            await HandleBackspaceAsync();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (ImageViewer.IsVisible) await ReturnFromReading();
            else if (WelcomePanel.IsVisible && currentDirectory is not null) ShowFolderView();
            else if (WindowState == WindowState.FullScreen) WindowState = WindowState.Normal;
            FocusPreview();
        }
    }
    private bool IsPageLayoutShortcut(KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Space || e.KeyModifiers != KeyModifiers.None || !SupportsPageLayout
            || IsMediaReading || fileOperationBusy || fileOperationDialogOpen || e.Source is not Visual source) return false;
        foreach (var control in source.GetVisualAncestors().Prepend(source))
        {
            if (control is TextBox or Button or ComboBox or MenuItem or TreeView or ListBox) return false;
            if (ReferenceEquals(control, ReaderArea)) return true;
        }
        return false;
    }

    private async void OpenFileClick(object? s, RoutedEventArgs e) => await PickFile();
    private async void OpenFolderClick(object? s, RoutedEventArgs e) => await PickFolder();
    private void ExitClick(object? s, RoutedEventArgs e) => Close();
    private void ToggleSidebarClick(object? s, RoutedEventArgs e) => ToggleSidebar();
    private void FullscreenClick(object? s, RoutedEventArgs e) => WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
    private void FitClick(object? s, RoutedEventArgs e) => SelectZoomMode(ReadingZoomMode.FitWindow);
    private void ActualSizeClick(object? s, RoutedEventArgs e) => SelectZoomMode(ReadingZoomMode.ActualSize);
    private void PreviousClick(object? s, RoutedEventArgs e) => Move(-1);
    private void NextClick(object? s, RoutedEventArgs e) => Move(1);
    private void FirstClick(object? s, RoutedEventArgs e)=>ActiveReaderSession?.First();
    private void LastClick(object? s, RoutedEventArgs e)=>ActiveReaderSession?.Last();
    private void HelpClick(object? s, RoutedEventArgs e) => WelcomePanel.IsVisible = !WelcomePanel.IsVisible;
}
