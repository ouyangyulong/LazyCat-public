using Avalonia.Controls;
using System.Runtime.InteropServices;

namespace LazyCat.Services;

internal static class WindowActivation
{
    public static Action CreateHandler(Window window)
    {
        var restoreState = window.WindowState;
        window.PropertyChanged += (_, change) =>
        {
            if (change.Property == Window.WindowStateProperty && window.WindowState != WindowState.Minimized)
                restoreState = window.WindowState;
        };
        return () => BringToFront(window, restoreState);
    }

    private static void BringToFront(Window window, WindowState restoreState)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = restoreState;
        window.Show();
        window.Activate();
        var target = window.OwnedWindows.LastOrDefault(w => w.IsVisible) ?? window;
        target.Activate();
        if (OperatingSystem.IsWindows() && target.TryGetPlatformHandle() is { } handle)
        {
            // Native pickers are owned native windows rather than Avalonia OwnedWindows.
            var popup = GetLastActivePopup(handle.Handle);
            SetForegroundWindow(popup != IntPtr.Zero && IsWindowVisible(popup) ? popup : handle.Handle);
        }
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
}
