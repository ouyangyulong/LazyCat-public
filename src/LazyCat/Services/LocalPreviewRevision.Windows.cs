using System.Runtime.InteropServices;
using System.Text;
using LazyCat.Core;
using Microsoft.Win32.SafeHandles;

namespace LazyCat.Services;

internal readonly partial record struct LocalPreviewRevision
{
    private static LocalPreviewRevision? CaptureWindows(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (root is null || !WindowsVolumes.CanReadInBackground(path) || new DriveInfo(root).DriveType != DriveType.Fixed) return null;
            // Deny concurrent writers while observing USN; never follow placeholders or links.
            using var file = CreateFileW(path, 0x80000000, 5, IntPtr.Zero, 3, 0x00300000, IntPtr.Zero);
            if (file.IsInvalid || !GetFileInformationByHandle(file, out var info)
                || (info.Attributes & (0x400u | 0x1000u | 0x40000u | 0x400000u | 0x10u)) != 0) return null;
            var fs = new StringBuilder(32);
            if (!GetVolumeInformationByHandleW(file, null, 0, out _, out _, out _, fs, fs.Capacity)
                || fs.ToString() != "NTFS") return null;
            // Files that predate the active journal can legitimately have USN 0.
            // Include the journal epoch so deleting/recreating the journal never
            // lets an old proof survive a reset of the file's USN.
            // A root directory handle permits an unprivileged read-only query;
            // opening the volume device itself would require elevated access.
            // Resolve the underlying volume from the open file. A path can
            // cross a junction into a different volume beneath the drive root.
            var finalPath = new StringBuilder(512);
            var finalLength = GetFinalPathNameByHandleW(file, finalPath, (uint)finalPath.Capacity, 9); // GUID | FILE_NAME_OPENED
            if (finalLength == 0 || finalLength >= finalPath.Capacity) return null;
            var resolved = finalPath.ToString();
            if (!resolved.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) || resolved.Length < 49
                || resolved[48] != '\\' || !Guid.TryParse(resolved.AsSpan(10, 38), out var volumeId) || volumeId == Guid.Empty) return null;
            using var volume = CreateFileW(resolved[..49], 0, 7, IntPtr.Zero, 3, 0x02300000, IntPtr.Zero);
            var journal = new byte[128];
            if (volume.IsInvalid || !GetFileInformationByHandle(volume, out var volumeInfo) || volumeInfo.Volume != info.Volume
                || !DeviceIoControl(volume, 0x000900f4, IntPtr.Zero, 0,
                journal, journal.Length, out var journalBytes, IntPtr.Zero) || journalBytes < 56) return null;
            var journalId = BitConverter.ToUInt64(journal, 0);
            if (journalId == 0) return null;
            if (!GetFileInformationByHandleEx(file, 0, out var basic, Marshal.SizeOf<BasicInfo>())) return null;
            var record = new byte[1024];
            // FSCTL_READ_FILE_USN_DATA, V2 only (NTFS 64-bit file references).
            if (!DeviceIoControl(file, 0x000900eb, IntPtr.Zero, 0, record, record.Length, out var returned, IntPtr.Zero)
                || returned < 60 || BitConverter.ToUInt16(record, 4) != 2) return null;
            var id = ((ulong)info.IndexHigh << 32) | info.IndexLow;
            var usn = BitConverter.ToInt64(record, 24);
            if (id == 0 || BitConverter.ToUInt64(record, 8) != id || usn < 0 || basic.ChangeTime <= 0) return null;
            return new(info.Volume, id, ((long)info.SizeHigh << 32) | info.SizeLow,
                basic.LastWriteTime, basic.CreationTime, basic.ChangeTime, usn, journalId, volumeId);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }
    [StructLayout(LayoutKind.Sequential)] private struct ByHandleInfo
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [StructLayout(LayoutKind.Sequential)] private struct BasicInfo
    { public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime; public uint Attributes; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleInfo info);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out BasicInfo info, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle file, StringBuilder? label, int labelSize,
        out uint serial, out uint component, out uint flags, StringBuilder fileSystem, int size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint control, IntPtr input, int inputSize,
        [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
