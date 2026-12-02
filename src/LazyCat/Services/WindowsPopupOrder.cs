using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace LazyCat.Services;

internal static class WindowsPopupOrder
{
    internal static void FollowOwner(Popup popup)
    {
        if (!OperatingSystem.IsWindows()) return;
        popup.Opened += (_, _) =>
        {
            if (popup.Child is not { } child || TopLevel.GetTopLevel(child) is not PopupRoot root
                || root.TryGetPlatformHandle() is not { } handle) return;
            const uint ownerWindow = 4; // GW_OWNER
            const int extendedStyle = -20; // GWL_EXSTYLE
            const int topmost = 8; // WS_EX_TOPMOST
            var owner = GetWindow(handle.Handle, ownerWindow);
            if (owner == IntPtr.Zero || (GetWindowLongW(owner, extendedStyle) & topmost) != 0) return;

            // Win32 popups are created topmost by Avalonia. An owned window stays
            // above its owner even after it is removed from the topmost band.
            var notTopmost = new IntPtr(-2); // HWND_NOTOPMOST
            const uint keepSize = 1, keepPosition = 2, noActivate = 0x10, keepOwnerOrder = 0x200;
            if (!SetWindowPos(handle.Handle, notTopmost, 0, 0, 0, 0, keepSize | keepPosition | noActivate | keepOwnerOrder))
                System.Diagnostics.Trace.WriteLine($"Cannot update popup order: {Marshal.GetLastWin32Error()}");
        };
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(IntPtr window, int index);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
