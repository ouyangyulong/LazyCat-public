using System.Runtime.InteropServices;

namespace LazyCat.Core;

public enum FileResidence { Local, Pinned, Cloud, Unknown }
public readonly record struct FileAvailability(FileResidence Residence, bool CanPreview, bool Syncing = false, bool Managed = false)
{
    public static FileAvailability Read(string path)
    {
        if (OperatingSystem.IsMacOS()) return MacFileSystem.ReadAvailability(path);
        if (!OperatingSystem.IsWindows()) return new(FileResidence.Local, true);
        if (FileOrdering.PathComparer.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path) ?? ""))) return new(FileResidence.Local, true);
        var handle = FindFirstFile(path, out var data);
        if (handle == new IntPtr(-1)) return new(FileResidence.Unknown, false);
        FindClose(handle);
        uint state = 0;
        try { state = CfGetPlaceholderStateFromAttributeTag(data.Attributes, data.Tag); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        var availability = Classify(data.Attributes, data.Tag, state);
        return availability.Managed || !IsInWindowsSyncRoot(path) ? availability : availability with { Managed = true };
    }
    // Pure classification, independent of provider name and installed applications.
    public static FileAvailability Classify(uint attributes, uint tag, uint state, uint transfer = 0)
    {
        var syncing = (transfer & 4) != 0;
        var cloud = (tag & 0xffff0fff) == 0x9000001a || (state != uint.MaxValue && (state & 1) != 0);
        // Ordinary files and SMB shares can carry pin/offline flags too.
        var managed = cloud;
        if ((attributes & (0x1000 | 0x40000 | 0x400000)) != 0 || state != uint.MaxValue && (state & 0x30) != 0)
            return new(FileResidence.Cloud, false, syncing, managed);
        if (state == uint.MaxValue || (attributes & 0x400) != 0 && !cloud)
            return new(FileResidence.Unknown, false, syncing, managed);
        return new((attributes & 0x80000) != 0 ? FileResidence.Pinned : FileResidence.Local, true, syncing, managed);
    }
    public static bool CanPreviewPath(string path) => Read(path).CanPreview;

    internal static bool IsInWindowsSyncRoot(string path)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return CfGetSyncRootInfoByPath(path, 0, out _, sizeof(long), IntPtr.Zero) == 0; }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint SizeHigh, SizeLow, Tag, Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AlternateName;
    }
    [DllImport("kernel32.dll", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFile(string path, out FindData data);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool FindClose(IntPtr handle);
    [DllImport("cldapi.dll")] private static extern uint CfGetPlaceholderStateFromAttributeTag(uint attributes, uint tag);
    [DllImport("cldapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CfGetSyncRootInfoByPath(string path, int infoClass, out long syncRootFileId, uint size, IntPtr returnedLength);
}
