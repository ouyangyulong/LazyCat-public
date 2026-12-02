using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using LazyCat.Services;
using LazyCat.Core;

namespace LazyCat.Controls;

public sealed partial class TextReaderView : Grid
{
    private readonly Grid paper = new() { Background = Brushes.White,UseLayoutRounding=false,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ReadingScrollBar scrollbar = new() { Minimum = 0, Maximum = 100, SmallChange = .1, LargeChange = 1 };
    public TextReadingSurface Surface { get; } = new();
    private readonly ReadingNavigationController textNavigation;
    public TextDocument? Document => Surface.Document;
    public double Percent => Surface.Percent;
    private bool preferredWide;
    public bool Wide { get; private set; }
    public bool Continuous => Surface.Continuous;
    public bool Scrolls => Continuous || Surface.ScrollPages;
    public double Zoom => Surface.Zoom;
    public ReadingDirectionPolicy Direction => ReadingDirectionPolicy.ForFlow(!Continuous && Surface.Appearance.Vertical,
        Surface.PreferPageLeft);
    internal double ScrollViewportLength => Surface.ScrollHorizontally ? Surface.Bounds.Width : Surface.Bounds.Height;
    public Task TurnPhysicalAsync(int direction)=>TurnAsync(Direction.LogicalFromPhysical(direction));
    private readonly ReadingPresentation<ReadingPageNumbers> pagePresentation=new();
    public ReadingPageNumbers DisplayPageNumbers=>pagePresentation.Current(new(Surface.CurrentPage,Surface.LastVisiblePage,Surface.TotalPages));
    public event Action? ViewChanged;
    public event Action<string>? Notice;
    public event Action<TextAppearanceSettings>? AppearanceChanged;
    // TXT search is opened from the reading context menu.
    public static bool FindEnabled => false;

    public TextReaderView()
    {
        Surface.FindSelectionInputAllowed = () => Interaction.CanNavigate;
        ViewChanged += Surface.RefreshFindCursor;
        ViewChanged+=()=>scrollbar.IsEnabled=Interaction.CanNavigate;
        textNavigation=new(()=>{ClearTextTurnRequests();CancelTextTurn();},async token=>
        {await Surface.PreparePagesAsync();token.ThrowIfCancellationRequested();});
        InitializeTextTurns();
        var area = new Grid { ColumnDefinitions = new("*,Auto") }; Children.Add(area); area.Children.Add(paper);
        paper.Children.Add(Surface);paper.Children.Add(textTurnLayer); Grid.SetColumn(scrollbar, 1); area.Children.Add(scrollbar);
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (IsFindSource(e.Source)) return;
            if (Scrolls && e.KeyModifiers == KeyModifiers.None)
            {
                var delta = Surface.ScrollHorizontally && Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y)
                    ? Direction.LogicalFromPhysical(1) * e.Delta.X : e.Delta.Y;
                Scroll(-delta * Surface.FontSize * 3);
            }
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ActualThemeVariantChanged += (_, _) => {CancelTextTurn();paper.Background = Wide||Surface.ScrollPages?Brushes.Transparent:Surface.CurrentPaperBrush;};
        AttachedToVisualTree += (_, _) => paper.Background = Wide||Surface.ScrollPages?Brushes.Transparent:Surface.CurrentPaperBrush;
        area.SizeChanged += (_, _) => ResizePaper(area.Bounds.Size);
        Surface.ViewChanged += () =>
        {
            scrollbar.Synchronize(Percent);
            ViewChanged?.Invoke();
        };
        Surface.Notice += message => Notice?.Invoke(message);
        scrollbar.NavigationRequested += value => _ = JumpAsync(value);
        InitializeFind();
    }
    public Task OpenAsync(TextDocument document, bool wide, double percent, CancellationToken token) =>
        OpenAtSourceAsync(document, wide, document.PositionAt(percent), token, tail: percent >= 100);

    internal async Task OpenAtSourceAsync(TextDocument document, bool wide, long position, CancellationToken token, bool tail = false)
    {
        Clear();
        var actual = Math.Clamp(position, document.PreambleBytes, document.Length);
        Surface.SetDocument(document, actual, tail);
        ApplyWide(wide, trackFormatting: false);
        await Surface.NavigateAsync(actual, tail, token: token);
    }
    public void SetWide(bool wide)
    {
        if(!Interaction.CanChangeLayout)return;
        ApplyWide(wide,trackFormatting:true);
    }
    private void ApplyWide(bool wide,bool trackFormatting)
    {
        if(trackFormatting)formatting=Document is not null;
        preferredWide = wide;
        CancelTextTurn(); Wide = wide && !Continuous; Surface.SetDoublePage(Wide);
        paper.Background=Wide||Surface.ScrollPages?Brushes.Transparent:Surface.CurrentPaperBrush;
        if (paper.Parent is Grid area) ResizePaper(area.Bounds.Size);
        if(trackFormatting)TrackFormatting();
    }
    private void ResizePaper(Size available)
    {
        var scrollWidth = scrollbar.ReservedWidth;
        var viewport = new ReadingViewportGeometry(available.Width, available.Height).Inset(scrollWidth, 0).Inset(16, 16);
        var geometry=viewport.FitPaper(new(210,297),Wide,TextReadingSurface.PaperGap);
        if(Math.Abs(paper.Width-geometry.Width)>.5||Math.Abs(paper.Height-geometry.Height)>.5)CancelTextTurn();
        Surface.SetScrollPaperSize(new Size(geometry.Width, geometry.Height));
        paper.Width = Surface.ScrollHorizontally ? Math.Max(1, available.Width - scrollWidth) : geometry.Width;
        paper.Height = Scrolls ? Math.Max(1, available.Height - (Continuous ? 32 : 0)) : geometry.Height;
    }
    internal Task SetReadingModeAsync(bool continuous, bool scrollPages, bool horizontal = false, bool? leftward = null)
    {
        horizontal &= scrollPages;
        var preferLeft = !continuous && (!scrollPages || horizontal) && leftward == true;
        if (Continuous == continuous && Surface.ScrollPages == scrollPages && Surface.ScrollHorizontally == horizontal
            && Surface.PreferPageLeft == preferLeft) return Task.CompletedTask;
        ClearTextTurnRequests();
        CancelTextTurn();
        if (Document is not null) formatting = true;
        Surface.SetScrollPages(scrollPages, horizontal, preferLeft);
        var changed = Surface.SetContinuous(continuous);
        ApplyWide(preferredWide, trackFormatting: false);
        if (Document is null) return Task.CompletedTask;
        paper.UpdateLayout();
        TrackFormatting(changed ? Surface.RestoreReadingModeAsync() : null);
        return layoutTransition;
    }

    private Task NavigateTextAsync(Func<TextDocument,CancellationToken,Task> target,CancellationToken token=default)
    {
        var document=Document;
        if(document is null||!Interaction.CanNavigate)return Task.CompletedTask;
        return textNavigation.NavigateAsync(async pending=>
        {
            if(!ReferenceEquals(Document,document))return;
            await target(document,pending);
        },token);
    }
    public Task JumpAsync(double percent)=>NavigateTextAsync((doc,token)=>Surface.NavigateAsync(doc.PositionAt(percent),percent>=100,token));
    public Task JumpToSourceAsync(long position,CancellationToken token=default)=>NavigateTextAsync((_,pending)=>
    {Surface.Highlight=null;return Surface.NavigateAsync(position,false,pending);},token);
    public Task JumpToPageAsync(int page,CancellationToken token=default)=>NavigateTextAsync((_,pending)=>
    {Surface.Highlight=null;return Surface.NavigateToPageAsync(page,pending);},token);
    public void SetZoom(double zoom) { if(!Interaction.CanChangeLayout)return;formatting=Document is not null;CancelTextTurn(); Surface.SetZoom(zoom);TrackFormatting(); }
    public void SetAppearance(TextAppearanceSettings settings)
    {
        if(!Interaction.CanAdjustAppearance)return;
        var before=Surface.Appearance;
        if(before == settings)return;
        if(before with { UseSourcePageLabels = settings.UseSourcePageLabels } == settings)
        {
            Surface.SetAppearance(settings);
            AppearanceChanged?.Invoke(Surface.Appearance);
            return;
        }
        formatting=Document is not null;CancelTextTurn();Surface.SetAppearance(settings);
        paper.Background = Wide||Surface.ScrollPages?Brushes.Transparent:Surface.CurrentPaperBrush;
        TrackFormatting();if(before!=Surface.Appearance)AppearanceChanged?.Invoke(Surface.Appearance);
    }
    public void SetVertical(bool vertical)
    {
        if(Document is null||!Interaction.CanChangeLayout)return;
        SetAppearance(Surface.Appearance with{Vertical=vertical});
    }
    public void Scroll(double pixels) { if (!Scrolls || Interaction.CanTurn) Surface.Scroll(pixels); }
    public void Clear()
    {
        ResetInteraction();
        textNavigation.Cancel();ClearTextTurnRequests();CancelTextTurn();
        findPanel.IsVisible = false;
        Surface.Clear();
        ResetFind();
        FindInput.Text = "";
    }
}

// The surface owns bounded source windows for both reading modes.
public sealed partial class TextReadingSurface : Control
{
    private string? resourceError;
    internal string? ReadError => resourceError;
    private bool reflowQueued;
    private int layoutGeneration;
    private CancellationTokenSource? loading;
    private bool atTail;
    private bool isLoading;
    private int request;
    private double MarginSize => (double)Appearance.PageMargin;
    public TextDocument? Document { get; private set; }
    public long Position { get; private set; }
    public double Percent => Document is null ? 0 : atTail ? 100 : Document.PercentAt(Position);
    public double Zoom { get; private set; } = 1;
    public TextAppearanceSettings Appearance { get; private set; } = new();
    public double FontSize => (double)Appearance.Size * Zoom;
    private (long Position, bool Tail)? appearanceAnchor;
    private IBrush? customPaper,customDarkPaper;
    internal IBrush CurrentPaperBrush => DarkPaper?customDarkPaper??darkPaper:customPaper??Brushes.White;
    private bool DarkPaper => ActualThemeVariant == ThemeVariant.Dark;
    public int RetainedCharacters => PagedRetainedCharacters;
    public bool IsLoading => isLoading||reflowQueued;
    private long? HighlightEndByte;
    public void SetSearchHighlight(long position,int length,long endByte)
    {highlight=(position,length);HighlightEndByte=endByte;RefreshSearchHighlight();}
    private (long Position, int Length)? highlight;
    public (long Position, int Length)? Highlight
    {
        get => highlight;
        set { if (highlight == value) return; highlight = value; HighlightEndByte=null;RefreshSearchHighlight(); }
    }
    private void RefreshSearchHighlight()
    {
        if (Continuous) RebuildScrollHighlight(); else RebuildPageHighlights();
        InvalidateVisual();
    }
    private static readonly IBrush darkPaper = new SolidColorBrush(Color.Parse(ReadingPaperColors.DarkDefault));
    private static readonly IBrush darkInk = new SolidColorBrush(Color.Parse(ReadingPaperColors.DarkInk));
    private static readonly IBrush matchBackground = new SolidColorBrush(Color.Parse(ReadingPaperColors.FindMatchBackground));
    internal static IBrush PaperBrush(ThemeVariant variant) => variant == ThemeVariant.Dark ? darkPaper : Brushes.White;
    public event Action? ViewChanged;
    public event Action<string>? Notice;
    public TextReadingSurface()
    {
        Focusable = true; ClipToBounds = true; UseLayoutRounding=false;
        InitializeFindSelection();
        SizeChanged += (_, _) => QueuePagedReflow();
        ActualThemeVariantChanged += (_, _) => { if (Continuous) QueuePagedReflow(); else RebuildPageHighlights(); InvalidateVisual(); };
        PointerWheelChanged += (_, e) => e.Handled=true;
        PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) Focus(); };
    }
    internal void SetDocument(TextDocument document, long position, bool tail)
    {
        Document = document;
        sourceInvalid = false;
        Position = position;
        atTail = tail;
    }
    public void SetZoom(double factor)
    {
        var next = Math.Clamp(factor, .5, 3);
        if (Zoom == next) return;
        Zoom = next; QueuePagedReflow();ViewChanged?.Invoke();
    }
    public void BeginAppearanceEdit() => appearanceAnchor = (Position, atTail);
    public void EndAppearanceEdit() { Reflow(); appearanceAnchor = null; }
    public void SetAppearance(TextAppearanceSettings settings)
    {
        settings = settings with { Size = Math.Clamp(settings.Size, TextAppearanceSettings.MinimumFontSize, TextAppearanceSettings.MaximumFontSize),
            LetterSpacing = Math.Clamp(settings.LetterSpacing, 0, 10), LineSpacing = Math.Clamp(settings.LineSpacing, 1, 3),
            PageMargin = Math.Clamp(settings.PageMargin,TextAppearanceSettings.MinimumTextPageMargin,96) };
        if (Appearance == settings) return;
        var numberingOnly = Appearance with { UseSourcePageLabels = settings.UseSourcePageLabels } == settings;
        Appearance = settings;
        if (numberingOnly) return;
        customPaper = ReadingPaperColors.Normalize(settings.Background,false) is { } color ? Brush.Parse(color) : null;
        customDarkPaper = ReadingPaperColors.Normalize(settings.DarkBackground,true) is { } darkColor ? Brush.Parse(darkColor) : null;
        QueuePagedReflow(); InvalidateVisual();ViewChanged?.Invoke();
    }
    private void Reflow() => QueuePagedReflow();
    public Task NavigateAsync(long position, bool tail, CancellationToken token = default) => Continuous ? navigationTask = LoadScrollWindowAsync(position, tail, token) : NavigatePagedAsync(position,tail,token);
    public void Scroll(double pixels)
    {
        if (Continuous) ScrollContinuous(pixels);
        else if (ScrollPages) _ = ScrollPagedAsync(pixels);
        else if (pixels != 0) RequestPagedTurn(Math.Sign(pixels));
    }
    public override void Render(DrawingContext context) { base.Render(context); if (Continuous) RenderContinuous(context); else if (ScrollPages) RenderPageStrip(context); else RenderPaged(context); }
    private IReadOnlyList<Rect> HighlightRectangles() => PagedHighlightRectangles();
    public void Clear()
    {
        ClearFindSelection();
        pagedReflows.Cancel();ClearPageNumbers();ClearPaged();ClearScrollWindow(); HighlightText=null;
        layoutGeneration++; reflowQueued=false;
        request++; loading?.Cancel(); loading?.Dispose(); loading=null;
        Document?.Dispose(); Document=null; highlight=null;HighlightEndByte=null;
        Position=0; atTail=false; appearanceAnchor=null; isLoading=false; Zoom=1; resourceError=null; InvalidateVisual();
    }
}
