using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LazyCat.Core;

internal static class WindowsVolumes
{
    internal static bool IsMounted(DriveInfo drive) => drive.DriveType is DriveType.Network or DriveType.Ram
        || drive.DriveType is DriveType.Fixed && !IsDiskDevice(drive.Name);

    internal static bool CanReadInBackground(string path)
    {
        var root = Path.GetPathRoot(path);
        if (root is { Length: 7 } && root.StartsWith(@"\\?\", StringComparison.Ordinal)) root = root[4..];
        if (root is not { Length: 3 } || root[1] != ':') return false;
        var drive = new DriveInfo(root);
        return drive.DriveType is DriveType.Removable or DriveType.CDRom
            || drive.DriveType == DriveType.Fixed && IsDiskDevice(root);
    }

    internal static unsafe bool IsExternal(DriveInfo drive)
    {
        if (drive.DriveType == DriveType.Removable) return true;
        using var volume = CreateFileW(@"\\.\" + drive.Name[..2], 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (volume.IsInvalid) return false;

        byte* hotplug = stackalloc byte[8]; // STORAGE_HOTPLUG_INFO
        const uint getHotplugInfo = 0x2d0c14;
        if (DeviceIoControl(volume, getHotplugInfo, null, 0, hotplug, 8, out var bytes, IntPtr.Zero)
            && bytes >= 8 && (hotplug[5] != 0 || hotplug[6] != 0)) return true;

        Span<byte> query = stackalloc byte[12]; // StorageDeviceProperty, PropertyStandardQuery
        query.Clear();
        Span<byte> descriptor = stackalloc byte[1024];
        fixed (byte* input = query, output = descriptor)
        {
            const uint queryStorageProperty = 0x2d1400;
            return DeviceIoControl(volume, queryStorageProperty, input, query.Length, output, descriptor.Length, out bytes, IntPtr.Zero)
                && bytes >= 32 && BinaryPrimitives.ReadInt32LittleEndian(descriptor[28..]) is 4 or 7 or 12 or 13; // 1394, USB, SD, MMC
        }
    }

    private static unsafe bool IsDiskDevice(string root)
    {
        Span<char> target = stackalloc char[1024];
        fixed (char* buffer = target)
        {
            var size = QueryDosDeviceW(root[..2], buffer, target.Length);
            return size != 0 && ((ReadOnlySpan<char>)target).StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern unsafe uint QueryDosDeviceW(string name, char* target, int capacity);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool DeviceIoControl(SafeFileHandle device, uint code, void* input, int inputSize,
        void* output, int outputSize, out uint bytesReturned, IntPtr overlapped);
}
