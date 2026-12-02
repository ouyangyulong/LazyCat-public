using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using LazyCat.Core;
using System.Runtime.InteropServices;

namespace LazyCat;

public partial class MainWindow
{
    private readonly WindowSettingsStore? windowSettings;
    private WindowSettings normalWindow = new();
    private bool windowPreferencesReady;
    private bool fittingWindow;
    private bool windowPreferencesClosed;
    private bool restoreNormalWindowPending;
    private WindowState rememberedWindowState;

    private void InitializeWindowPreferences()
    {
        // Injected/test windows opt in with an isolated store; only the application
        // constructor uses the current user's persistent window preferences.
        if (windowSettings is null) return;
        normalWindow = windowSettings.Load(new WindowSettings(TreeWidth: sidebarWidth));
        // Start with Files expanded; old hide preferences must not hide the new rail.
        sidebarVisible = true;
        SidebarTabs.SelectedIndex = 0;
        propertiesFloating = normalWindow.PropertiesFloating;
        sidebarFloating = normalWindow.SidebarFloating && propertiesFloating;
        sidebarIconsOnly = normalWindow.SidebarIconsOnly;
        sidebarWidth = Math.Max(MinimumSidebarWidth, normalWindow.TreeWidth);
        // Apply the new height once to every legacy layout, including old non-default values.
        // Future user resizing belongs to the current layout and must still be restored.
        propertiesHeight = normalWindow.SidebarLayoutVersion < 1 ? 320 : normalWindow.PropertiesHeight;
        PropertiesPanel.IsVisible = normalWindow.PropertiesVisible;
        UpdateSidebarLayout();
        Width = normalWindow.Width; Height = normalWindow.Height;
        if (normalWindow.X is { } x && normalWindow.Y is { } y) Position = new PixelPoint(x, y);
        ConstrainWindow();
        if (normalWindow.Maximized) WindowState = WindowState.Maximized;
        rememberedWindowState = WindowState;
        if (OperatingSystem.IsWindows()) PropertyChanged += (_, e) =>
        {
            if (e.Property != WindowStateProperty) return;
            var previous = rememberedWindowState;
            rememberedWindowState = WindowState;
            if (!windowPreferencesReady || WindowState != WindowState.Normal || previous == WindowState.Normal
                || restoreNormalWindowPending) return;
            restoreNormalWindowPending = true;
            Dispatcher.UIThread.Post(() =>
            {
                restoreNormalWindowPending = false;
                if (windowPreferencesClosed || WindowState != WindowState.Normal) return;
                // Apply the saved bounds after Win32 finishes restoring the window.
                fittingWindow = true;
                try
                {
                    Width = normalWindow.Width; Height = normalWindow.Height;
                    if (normalWindow.X is { } x && normalWindow.Y is { } y) Position = new PixelPoint(x, y);
                }
                finally { fittingWindow = false; }
                ConstrainWindow();
            });
        };
        Opened += (_, _) =>
        {
            ConstrainWindow();
            windowPreferencesReady = true;
            RememberNormalWindow();
        };
        PositionChanged += (_, _) =>
        {
            if (!windowPreferencesReady || fittingWindow) return;
            if (WindowsNormalBoundsUnavailable()) return;
            ConstrainWindow(reposition: false);
            RememberNormalWindow();
        };
        SizeChanged += (_, _) => RememberNormalWindow();
        Closing += (_, _) => RememberNormalWindow();
        Screens.Changed += WindowScreensChanged;
        ScalingChanged += WindowScreensChanged;
        Closed += (_, _) =>
        {
            windowPreferencesClosed = true;
            Screens.Changed -= WindowScreensChanged;
            ScalingChanged -= WindowScreensChanged;
            SaveWindowPreferences();
        };
    }

    private void RememberNormalWindow()
    {
        if (!windowPreferencesReady || fittingWindow || WindowState != WindowState.Normal || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        if (WindowsNormalBoundsUnavailable()) return;
        normalWindow = normalWindow with { Width = ClientSize.Width, Height = ClientSize.Height, X = Position.X, Y = Position.Y };
    }

    private bool WindowsNormalBoundsUnavailable() => OperatingSystem.IsWindows()
        && (restoreNormalWindowPending || rememberedWindowState != WindowState.Normal
            // Win32 can publish the new geometry before Avalonia's WindowState changes.
            || TryGetPlatformHandle() is { Handle: var handle } && (IsZoomed(handle) || IsIconic(handle)));

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    private void WindowScreensChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (windowPreferencesClosed) return;
        ConstrainWindow(); RememberNormalWindow();
    });

    private void ConstrainWindow(bool reposition = true)
    {
        var screen = Screens.ScreenFromPoint(Position) ?? Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is null) return;
        var scale = OperatingSystem.IsMacOS() ? DesktopScaling : screen.Scaling;
        FitWindowToWorkArea(screen.WorkingArea, scale, reposition);
    }

    private void FitWindowToWorkArea(PixelRect area, double scale, bool reposition)
    {
        if (fittingWindow || area.Width <= 0 || area.Height <= 0 || scale <= 0) return;
        fittingWindow = true;
        try
        {
            var chrome = FrameSize is { } frame ? new Size(Math.Max(0, frame.Width - ClientSize.Width), Math.Max(0, frame.Height - ClientSize.Height)) : default;
            var availableWidth = Math.Max(1, area.Width / scale - chrome.Width);
            var availableHeight = Math.Max(1, area.Height / scale - chrome.Height);
            // Release old limits before applying smaller monitor constraints.
            MinWidth = Math.Min(MinWidth, availableWidth); MinHeight = Math.Min(MinHeight, availableHeight);
            MaxWidth = availableWidth; MaxHeight = availableHeight;
            UpdateReaderMinimumSize();
            if (WindowState != WindowState.Normal) return;
            Width = Math.Clamp(double.IsFinite(Width) ? Width : normalWindow.Width, MinWidth, availableWidth);
            Height = Math.Clamp(double.IsFinite(Height) ? Height : normalWindow.Height, MinHeight, availableHeight);
            if (reposition)
            {
                var right = Math.Max(area.X, area.Right - (int)Math.Ceiling((Width + chrome.Width) * scale));
                var bottom = Math.Max(area.Y, area.Bottom - (int)Math.Ceiling((Height + chrome.Height) * scale));
                Position = new PixelPoint(Math.Clamp(Position.X, area.X, right), Math.Clamp(Position.Y, area.Y, bottom));
            }
        }
        finally { fittingWindow = false; }
    }

    private void SaveWindowPreferences()
    {
        if (windowSettings is null) return;
        RememberSidebarSizes();
        var value = normalWindow with { TreeVisible = sidebarVisible, PropertiesVisible = PropertiesPanel.IsVisible,
            TreeWidth = sidebarWidth, PropertiesHeight = propertiesHeight, SidebarLayoutVersion = 1,
            SidebarFloating = sidebarFloating, PropertiesFloating = propertiesFloating, SidebarIconsOnly = sidebarIconsOnly,
            Maximized = WindowState == WindowState.Maximized };
        try { windowSettings.Save(value); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        { StatusText.Text = "窗口设置无法保存到本机。"; }
    }
}
