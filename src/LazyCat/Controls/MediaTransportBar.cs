using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace LazyCat.Controls;

// Both platforms place the transport beside the native video view.
internal sealed class MediaTransportBar : UserControl
{
    private readonly Window owner;
    private readonly Func<bool> canHandleInput;
    private readonly Action<Key> navigate;
    private bool stopped, updating, seeking;
    internal event Action? PlayRequested, LoopRequested;
    internal event Action<double>? RateRequested, VolumeRequested, SeekRequested;
    internal double SelectedRate => speed.SelectedIndex >= 0 ? PlaybackRates[speed.SelectedIndex] : 1;
    internal bool VolumeHasFocus => volume.IsKeyboardFocusWithin;
    private const double TitleHeight = 24, ControlsHeight = 36;
    internal const double TotalHeight = TitleHeight + ControlsHeight;
    private static readonly Geometry PlayShape = Geometry.Parse("M 3,2 L 13,8 L 3,14 Z");
    private static readonly Geometry PauseShape = Geometry.Parse("M 3,2 L 5,2 L 5,14 L 3,14 Z M 11,2 L 13,2 L 13,14 L 11,14 Z");
    private static readonly Geometry LoopShape = Geometry.Parse("M 12,3 A 6,6 0 1 0 14,8 M 12,0 L 12,4 L 8,4");
    private static readonly Geometry LoopOffShape = Geometry.Parse("M 12,3 A 6,6 0 1 0 14,8 M 12,0 L 12,4 L 8,4 M 1,1 L 15,15");
    private static readonly Geometry SoundShape = Geometry.Parse("M 1,6 L 4,6 L 8,3 L 8,13 L 4,10 L 1,10 Z M 10,5 Q 13,8 10,11 M 12,3 Q 17,8 12,13");
    private readonly Popup volumePopup;
    private readonly Border title, bar;
    private readonly Button play = new() { Width = 40, Height = 30, Background = Brushes.Transparent, Foreground = Brushes.White, BorderThickness = new Thickness(0) };
    private readonly Button loop = new() { Width = 32, Height = 30 };
    private readonly Button volumeButton = new() { Width = 28, Height = 30 };
    private readonly ComboBox speed = new() { MinHeight = 30, Height = 30, FontSize = 12, Padding = new Thickness(4, 0), HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
    internal static readonly double[] PlaybackRates = [0.5, 1, 1.2, 1.5, 1.7, 2, 2.5];
    private readonly Avalonia.Controls.Shapes.Path loopGlyph = Glyph();
    private readonly Avalonia.Controls.Shapes.Path playGlyph = Glyph(), muteGlyph = Glyph();
    private readonly Slider seek = new() { Minimum = 0, Maximum = 1, MinWidth = 24, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly Slider volume = new() { Minimum = 0, Maximum = 1, Value = 1, Orientation = Avalonia.Layout.Orientation.Vertical, Width = 32, Height = 104 };
    private readonly TextBlock elapsed = Label();
    private readonly TextBlock fileName = new() { Foreground = Brushes.White, FontSize = 12, TextAlignment = TextAlignment.Center };
    private readonly ScrollViewer titleScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        ClipToBounds = true, Focusable = false, IsHitTestVisible = false
    };
    private readonly DispatcherTimer titleTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private long titleStarted;

    internal MediaTransportBar(Window owner, string path, double playbackRate, Func<bool> canHandleInput, Action<Key> navigate)
    {
        this.owner = owner;
        this.canHandleInput = canHandleInput;
        this.navigate = navigate;
        Focusable = false;
        var resources = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://LazyCat/Controls/MediaTransportResources.axaml"));
        play.Theme = loop.Theme = volumeButton.Theme = (ControlTheme)resources["MediaTransportButton"]!;
        speed.Theme = (ControlTheme)resources["MediaSpeedSelector"]!;
        play.Content = playGlyph; loop.Content = loopGlyph;
        loopGlyph.Data = LoopOffShape;
        speed.ItemsSource = PlaybackRates.Select(rate => rate.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "×").ToArray();
        speed.SelectedIndex = Array.IndexOf(PlaybackRates, playbackRate);
        foreach (var slider in new[] { seek, volume })
        {
            slider.Resources["SliderThumbCornerRadius"] = new CornerRadius(6);
            slider.Resources["SliderPreContentMargin"] = new GridLength(1, GridUnitType.Star);
            slider.Resources["SliderPostContentMargin"] = new GridLength(1, GridUnitType.Star);
        }
        seek.Height = 32;
        seek.Resources["SliderHorizontalThumbWidth"] = 12d;
        seek.Resources["SliderHorizontalThumbHeight"] = 12d;
        volume.Resources["SliderVerticalThumbWidth"] = 12d;
        volume.Resources["SliderVerticalThumbHeight"] = 12d;
        play.Width = loop.Width = speed.Width = 28;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("28,28,*,Auto,28,28"), ColumnSpacing = 8, Height = 32, UseLayoutRounding = false };
        Control[] controls = [play, loop, seek, elapsed, speed, volumeButton];
        for (var i = 0; i < controls.Length; i++)
        {
            controls[i].VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            Grid.SetColumn(controls[i], i); grid.Children.Add(controls[i]);
        }
        muteGlyph.Data = SoundShape;
        volumeButton.Content = muteGlyph;
        volumePopup = new Popup
        {
            PlacementTarget = volumeButton, Placement = PlacementMode.Top, VerticalOffset = -4,
            IsLightDismissEnabled = true, WindowManagerAddShadowHint = false, TakesFocusFromNativeControl = false,
            Child = new ThemeVariantScope { RequestedThemeVariant = ThemeVariant.Dark, Child = new Border
                { Background = new SolidColorBrush(Color.Parse("#292929")), Padding = new Thickness(2, 8), CornerRadius = new CornerRadius(3), Child = volume } }
        };
        bar = new Border { Background = new SolidColorBrush(Color.Parse("#292929")), Padding = new Thickness(8, 2),
            Height = ControlsHeight, IsVisible = false, IsEnabled = false, UseLayoutRounding = false,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            Child = new ThemeVariantScope { RequestedThemeVariant = ThemeVariant.Dark, Child = new Viewbox
            { Child = grid, StretchDirection = StretchDirection.DownOnly } } };
        bar.SizeChanged += (_, e) => grid.Width = Math.Max(290, e.NewSize.Width - bar.Padding.Left - bar.Padding.Right);
        fileName.Text = Path.GetFileName(path);
        titleScroll.Content = fileName;
        titleScroll.ScrollChanged += (_, e) =>
        {
            if (e.ExtentDelta != default || e.ViewportDelta != default) RestartTitleScroll();
        };
        titleTimer.Tick += (_, _) => ScrollTitle();
        title = new Border { Background = new SolidColorBrush(Color.Parse("#333333")), Child = titleScroll, Padding = new Thickness(8, 0),
            Height = TitleHeight, IsVisible = false, UseLayoutRounding = false,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto") };
        layout.Children.Add(title); Grid.SetRow(bar, 1); layout.Children.Add(bar);
        Content = layout;
        LogicalChildren.Add(volumePopup);
        AutomationProperties.SetName(play, "暂停播放"); AutomationProperties.SetName(loop, "循环播放：关闭");
        AutomationProperties.SetName(speed, "播放倍速");
        AutomationProperties.SetName(seek, "播放进度"); AutomationProperties.SetName(volume, "音量");
        AutomationProperties.SetName(volumeButton, "调整音量");
        play.Click += (_, _) => PlayRequested?.Invoke();
        loop.Click += (_, _) => LoopRequested?.Invoke();
        volumeButton.Click += (_, _) => volumePopup.IsOpen = !volumePopup.IsOpen;
        speed.DropDownOpened += (_, _) => volumePopup.IsOpen = false;
        volume.AddHandler(KeyDownEvent, VolumeKey, RoutingStrategies.Tunnel);
        speed.SelectionChanged += (_, _) =>
        {
            if (updating || !bar.IsEnabled || speed.SelectedIndex < 0) return;
            RateRequested?.Invoke(SelectedRate);
        };
        volume.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty && !updating) VolumeRequested?.Invoke(volume.Value); };
        seek.AddHandler(PointerPressedEvent, (_, _) => seeking = true, RoutingStrategies.Tunnel);
        seek.AddHandler(PointerReleasedEvent, (_, _) => CommitSeek(), RoutingStrategies.Bubble, handledEventsToo: true);
        seek.PointerCaptureLost += (_, _) => { if (seeking) CommitSeek(); };
        seek.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty && !updating && !seeking) SeekRequested?.Invoke(seek.Value); };
        bar.AddHandler(KeyDownEvent, TransportKey, RoutingStrategies.Tunnel);
        owner.Activated += OwnerActivated;
        owner.Deactivated += OwnerDeactivated;
    }

    internal void SetReady(bool ready)
    {
        title.IsVisible = bar.IsVisible = ready;
        SetEnabled(ready);
        if (!ready) OwnerDeactivated(null, EventArgs.Empty);
    }

    internal void SetEnabled(bool enabled) => bar.IsEnabled = enabled && canHandleInput();

    internal void SetVideoWidth(double left, double width)
    {
        title.Margin = bar.Margin = new Thickness(left, 0, 0, 0);
        title.Width = bar.Width = width;
    }

    internal void Stop()
    {
        if (stopped) return;
        stopped = true;
        SetReady(false);
        owner.Activated -= OwnerActivated;
        owner.Deactivated -= OwnerDeactivated;
    }

    private void OwnerActivated(object? sender, EventArgs e) => RestartTitleScroll();
    private void OwnerDeactivated(object? sender, EventArgs e)
    {
        titleTimer.Stop();
        DismissPopups();
    }

    internal bool DismissPopups()
    {
        var open = speed.IsDropDownOpen || volumePopup.IsOpen;
        speed.IsDropDownOpen = volumePopup.IsOpen = false;
        return open;
    }

    private void RestartTitleScroll()
    {
        titleTimer.Stop();
        titleScroll.Offset = default;
        if (stopped || !owner.IsActive || titleScroll.Extent.Width - titleScroll.Viewport.Width <= 1) return;
        titleStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        titleTimer.Start();
    }

    private void ScrollTitle()
    {
        const double pauseSeconds = 1.2, pixelsPerSecond = 32;
        var distance = titleScroll.Extent.Width - titleScroll.Viewport.Width;
        if (distance <= 1) { RestartTitleScroll(); return; }
        var elapsedSeconds = System.Diagnostics.Stopwatch.GetElapsedTime(titleStarted).TotalSeconds;
        if (elapsedSeconds >= distance / pixelsPerSecond + 2 * pauseSeconds) { RestartTitleScroll(); return; }
        titleScroll.Offset = new Vector(Math.Clamp((elapsedSeconds - pauseSeconds) * pixelsPerSecond, 0, distance), 0);
    }
    private static TextBlock Label() => new() { Foreground = Brushes.White, FontSize = 11, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
    private static Avalonia.Controls.Shapes.Path Glyph() => new() { Width = 16, Height = 16, Stretch = Stretch.Uniform,
        Fill = null, Stroke = new SolidColorBrush(Color.Parse("#DDDDDD")), StrokeThickness = 1,
        StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
    private void CommitSeek()
    {
        if (!seeking) return;
        seeking = false; SeekRequested?.Invoke(seek.Value);
    }
    private void TransportKey(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && canHandleInput())
        { PlayRequested?.Invoke(); e.Handled = true; return; }
        if (OwnsPopupInput(e.Source)) return;
        if (e.KeyModifiers != KeyModifiers.None || !canHandleInput()) return;
        if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.Escape or Key.Back or Key.F11)
        { navigate(e.Key); e.Handled = true; }
        else if (e.Key is Key.Up or Key.Down) e.Handled = true;
    }
    private void VolumeKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || !volumePopup.IsOpen) return;
        if (e.Key == Key.Space && canHandleInput()) PlayRequested?.Invoke();
        else if (e.Key == Key.Escape) { volumePopup.IsOpen = false; volumeButton.Focus(); }
        else return;
        e.Handled = true;
    }
    internal bool OwnsPopupInput(object? source)
    {
        return speed.IsDropDownOpen || source is Visual visual
            && visual.GetVisualAncestors().Prepend(visual).Any(control => ReferenceEquals(control, speed) || ReferenceEquals(control, volume));
    }
    internal void UpdateState(bool ready, double duration, double position, bool paused, bool looping, double level)
    {
        if (stopped) return;
        updating = true;
        try
        {
            seek.IsEnabled = ready && double.IsFinite(duration) && duration > 0;
            seek.Maximum = seek.IsEnabled ? duration : 1;
            if (!seeking) seek.Value = double.IsFinite(position) ? Math.Max(0, position) : 0;
            elapsed.Text = Time(position) + " / " + Time(duration);
            playGlyph.Data = paused ? PlayShape : PauseShape;
            AutomationProperties.SetName(play, paused ? "播放" : "暂停播放");
            loopGlyph.Data = looping ? LoopShape : LoopOffShape;
            AutomationProperties.SetName(loop, looping ? "循环播放：开启" : "循环播放：关闭");
            volume.Value = level;
        }
        finally { updating = false; }
    }
    private static string Time(double seconds) => !double.IsFinite(seconds) || seconds < 0 ? "00:00"
        : seconds >= 3600 ? TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss") : TimeSpan.FromSeconds(seconds).ToString(@"mm\:ss");
}
