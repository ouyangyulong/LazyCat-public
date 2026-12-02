using System.Runtime.InteropServices;

namespace LazyCat.Core;

internal static class WindowsShellFileInfo
{
    internal static string? ReadFolderDisplayName(DirectoryInfo directory)
    {
        if (!OperatingSystem.IsWindows()) return null;
        const FileAttributes customized = FileAttributes.ReadOnly | FileAttributes.System;
        const FileAttributes recall = FileAttributes.Offline | (FileAttributes)0x440000;
        try
        {
            var attributes = directory.Attributes;
            if ((attributes & customized) == 0 || (attributes & recall) != 0) return null;
            var settings = Path.Combine(directory.FullName, "desktop.ini");
            if (!File.Exists(settings)) return null;
            // Keep the local customization file stable while Shell resolves its label.
            using var resident = WindowsBackgroundRead.OpenForNativePreview(settings);
            var initialized = CoInitializeEx(IntPtr.Zero, 2);
            if (initialized < 0 && initialized != unchecked((int)0x80010106)) return null;
            try
            {
                const uint displayName = 0x200; // SHGFI_DISPLAYNAME
                var info = new ShellFileInfo();
                if (SHGetFileInfoW(directory.FullName, 0, ref info, (uint)Marshal.SizeOf<ShellFileInfo>(), displayName) == IntPtr.Zero
                    || string.IsNullOrWhiteSpace(info.DisplayName) || info.DisplayName == directory.Name) return null;
                return info.DisplayName;
            }
            finally { if (initialized >= 0) CoUninitialize(); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException)
        { return null; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ShellFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string? DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string? TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern IntPtr SHGetFileInfoW(string path, uint attributes, ref ShellFileInfo info, uint size, uint flags);

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
}
