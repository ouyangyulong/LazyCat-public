using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LazyCat.Core;

namespace LazyCat;

public partial class MainWindow
{
    private readonly PlaybackSettingsStore playbackSettings;
    private readonly DispatcherTimer playbackTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private bool autoPlaying;
    private int playbackSeconds;
    private long? playbackReadyAt;
    private bool playbackPageFailed;
    private bool PlaybackImageView => ImageViewer.IsVisible && officeOriginal is null && !IsFixedPageStrip
        && IsPlaybackImage(reading.Current) && IsPlaybackImage(reading.Pages[reading.SpreadEnd]);
    private bool PlaybackReady => PlaybackImageView && bitmap is not null && !ReadingLoadingIndicator.IsVisible
        && !PageTurnEffect.IsVisible && !turnWaitingForQuiet && !windowCancellation.IsCancellationRequested;
    private bool HasPlaybackNext
    {
        get
        {
            if (!reading.CanMoveNext) return false;
            var group = reading.GroupAt(reading.SpreadEnd + 1);
            return IsPlaybackImage(reading.Pages[group.Start]) && IsPlaybackImage(reading.Pages[group.End]);
        }
    }
    private static bool IsPlaybackImage(ContentItem? page) => page is not null && FileFormats.CanReadInternally(page.Name);
    private bool PlaybackMenuOpen => MainMenu.IsOpen || nativeMenus?.IsOpen == true
        || activeContextMenu?.IsOpen == true || CurrentPath.IsMenuOpen;

    private void InitializePlayback()
    {
        playbackSeconds = playbackSettings.Load();
        playbackTimer.Tick += PlaybackTick;
        Deactivated += (_, _) => PausePlayback();
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty && WindowState == WindowState.Minimized) PausePlayback(); };
        Closed += (_, _) => { autoPlaying = false; playbackTimer.Stop(); playbackTimer.Tick -= PlaybackTick; };
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!autoPlaying || e.Source is not Visual source) return;
            var controls = source.GetVisualAncestors().Prepend(source).ToArray();
            if (controls.Contains(AutoPlayButton) || controls.Contains(MainMenu) || controls.Any(control => control is MenuItem)) return;
            if (e.GetCurrentPoint(ReaderArea).Properties.IsRightButtonPressed && controls.Contains(ReaderArea)) return;
            PausePlayback();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        MainMenu.AddHandler(MenuItem.ClickEvent, (_, e) =>
        {
            if (e.Source is MenuItem) PausePlayback();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        foreach (var input in new[] { PageJumpInput, ZoomPercentInput, SearchInput })
            input.GotFocus += (_, _) => PausePlayback();
        UpdatePlaybackControls();
    }

    private void UpdatePlaybackControls()
    {
        // Loading/animation is transient and must not flash the toolbar into its
        // disabled colours. The click handler still waits for a ready page.
        AutoPlayButton.IsVisible = PlaybackImageView;
        AutoPlayButton.IsEnabled = autoPlaying || PlaybackImageView && bitmap is not null && HasPlaybackNext && !playbackPageFailed;
        AutomationProperties.SetName(AutoPlayButton, PlaybackActionLabel);
        AutoPlayGlyph.Data = Geometry.Parse(autoPlaying ? "M2,1 L2,13 M9,1 L9,13" : "M1,0 L11,7 L1,14 Z");
    }

    private string PlaybackActionLabel => autoPlaying ? "暂停自动播放" : "自动播放";

    private void AddPlaybackMenuItems(List<object> items)
    {
        if (ActiveReaderSession?.Capabilities.HasFlag(ReaderCapabilities.AutoPlay) != true) return;
        var toggle = new MenuItem { Header = PlaybackActionLabel,
            IsEnabled = autoPlaying || PlaybackReady && HasPlaybackNext && !playbackPageFailed };
        toggle.Click += AutoPlayClick;
        var speed = new MenuItem { Header = "播放速度" };
        foreach (var seconds in new[] { 1, 3, 5 })
        {
            var option = new MenuItem { Header = $"{seconds} 秒", ToggleType = MenuItemToggleType.Radio, IsChecked = seconds == playbackSeconds };
            option.Click += (_, _) => SetPlaybackSpeed(seconds);
            speed.Items.Add(option);
        }
        items.Add(toggle);
        items.Add(speed);
        items.Add(new Separator());
    }

    private void PausePlayback()
    {
        if (!autoPlaying) return;
        autoPlaying = false;
        playbackReadyAt = null;
        playbackTimer.Stop();
        UpdatePlaybackControls();
    }

    private void AutoPlayClick(object? sender, RoutedEventArgs e)
    {
        if (autoPlaying) { PausePlayback(); return; }
        if (!PlaybackReady || !HasPlaybackNext || playbackPageFailed) return;
        autoPlaying = true;
        playbackReadyAt = Stopwatch.GetTimestamp();
        playbackTimer.Start();
        UpdatePlaybackControls();
        FocusPreview();
    }

    private void SetPlaybackSpeed(int seconds)
    {
        if (!PlaybackImageView) return;
        playbackSeconds = seconds;
        playbackReadyAt = null;
        UpdatePlaybackControls();
        try { playbackSettings.Save(playbackSeconds); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        { StatusText.Text = "播放速度已切换，但无法保存到本机。"; }
    }

    private void PlaybackPageReady(bool failed)
    {
        playbackPageFailed = failed;
        if (failed || !PlaybackImageView || !HasPlaybackNext) PausePlayback();
        playbackReadyAt = autoPlaying && !failed ? Stopwatch.GetTimestamp() : null;
        UpdatePlaybackControls();
    }

    private void PlaybackTick(object? sender, EventArgs e)
    {
        if (!autoPlaying) return;
        if (!PlaybackImageView || windowCancellation.IsCancellationRequested) { PausePlayback(); return; }
        if (!PlaybackReady || PlaybackMenuOpen || pagePress is not null) { playbackReadyAt = null; return; }
        if (!HasPlaybackNext) { PausePlayback(); return; }
        playbackReadyAt ??= Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(playbackReadyAt.Value).TotalSeconds < playbackSeconds) return;
        playbackReadyAt = null;
        if (reading.DoublePage && reading.MixedLayout is not null) _ = MoveMixedAsync(1);
        else if (reading.MoveSpread(1)) QueuePageTurn(1);
        else PausePlayback();
    }
}
