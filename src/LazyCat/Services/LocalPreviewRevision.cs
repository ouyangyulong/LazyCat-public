using System.Runtime.InteropServices;
using LazyCat.Core;

namespace LazyCat.Services;

// Use the volume UUID rather than the device number assigned at mount time.
internal readonly record struct MacPreviewRevision(Guid VolumeId, ulong FileId, long Length,
    long CreatedSeconds, long CreatedNanoseconds, long ModifiedSeconds, long ModifiedNanoseconds,
    long ChangedSeconds, long ChangedNanoseconds);

// Local source change evidence. NTFS includes the volume and journal identity
// needed by the Windows disk cache. APFS evidence is used within a session.
internal readonly partial record struct LocalPreviewRevision(uint Device, ulong FileId, long Length,
    long ModifiedSeconds, long ModifiedNanoseconds, long ChangedSeconds, long ChangedNanoseconds,
    ulong JournalId = 0, Guid VolumeId = default)
{
    public static LocalPreviewRevision? Capture(string path)
    {
        if (OperatingSystem.IsWindows()) return CaptureWindows(path);
        if (!OperatingSystem.IsMacOS()) return null;
        // Public Darwin getattrlist ABI: four-byte-packed fields, in bitmap
        // order. ATTR_CMN_DEVID/MODTIME/CHGTIME/FILEID + ATTR_FILE_DATALENGTH.
        var attributes = new AttributeList { Count = 5, Common = 0x02000c02, File = 0x00000200 };
        var buffer = new byte[56];
        if (getattrlist(path, ref attributes, buffer, (nuint)buffer.Length, 0) != 0 || BitConverter.ToUInt32(buffer, 0) != buffer.Length)
            return null;
        // Do not rely on coarse timestamps or remote server metadata. In
        // particular, HFS/FAT and network paths keep the full-content fallback.
        var volume = new AttributeList { Count = 5, Volume = 0x80104000 }; // INFO/MOUNTFLAGS/FSTYPENAME
        var mount = new byte[128];
        if (getattrlist(path, ref volume, mount, (nuint)mount.Length, 0) != 0) return null;
        var returned = BitConverter.ToUInt32(mount, 0);
        if (returned < 16 || returned > mount.Length || (BitConverter.ToUInt32(mount, 4) & 0x1000) == 0) return null;
        var offset = (long)BitConverter.ToInt32(mount, 8) + 8;
        var length = BitConverter.ToUInt32(mount, 12);
        if (offset < 16 || length != 5 || offset + length > returned || !mount.AsSpan((int)offset, 5).SequenceEqual("apfs\0"u8)) return null;
        var result = new LocalPreviewRevision(BitConverter.ToUInt32(buffer, 4), BitConverter.ToUInt64(buffer, 40), BitConverter.ToInt64(buffer, 48),
            BitConverter.ToInt64(buffer, 8), BitConverter.ToInt64(buffer, 16), BitConverter.ToInt64(buffer, 24), BitConverter.ToInt64(buffer, 32));
        return result.FileId != 0 && result.Length >= 0 && result.ChangedSeconds > 0
            && result.ChangedNanoseconds is >= 0 and < 1000000000 && result.ModifiedNanoseconds is >= 0 and < 1000000000 ? result : null;
    }

    internal static MacPreviewRevision? CapturePersistentMac(string path, Func<ContentLocation, FileAvailability> readAvailability)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        // Resolve ancestor and file links before checking for a File Provider root.
        var resolved = realpath(path, IntPtr.Zero);
        if (resolved == IntPtr.Zero) return null;
        try { path = Marshal.PtrToStringUTF8(resolved)!; }
        finally { free(resolved); }
        var availability = readAvailability(ContentLocation.Local(path));
        if (availability.Residence != FileResidence.Local || !availability.CanPreview || availability.Managed) return null;

        var volume = new AttributeList { Count = 5, Volume = 0x80144000 }; // INFO/MOUNTFLAGS/UUID/FSTYPENAME
        var mount = new byte[128];
        if (getattrlist(path, ref volume, mount, (nuint)mount.Length, 0) != 0) return null;
        var returned = BitConverter.ToUInt32(mount, 0);
        var flags = BitConverter.ToUInt32(mount, 4);
        const uint local = 0x1000, readOnly = 1, snapshot = 0x40000000;
        if (returned < 32 || returned > mount.Length || (flags & (local | readOnly | snapshot)) != local) return null;
        var volumeId = new Guid(mount.AsSpan(8, 16), bigEndian: true);
        var offset = (long)BitConverter.ToInt32(mount, 24) + 24;
        var length = BitConverter.ToUInt32(mount, 28);
        if (volumeId == Guid.Empty || offset < 32 || length != 5 || offset + length > returned
            || !mount.AsSpan((int)offset, 5).SequenceEqual("apfs\0"u8)) return null;

        // OBJTYPE/CRTIME/MODTIME/CHGTIME/FLAGS/FILEID + DATALENGTH, four-byte packed.
        var attributes = new AttributeList { Count = 5, Common = 0x02040e08, File = 0x00000200 };
        var file = new byte[76];
        if (getattrlist(path, ref attributes, file, (nuint)file.Length, 0) != 0
            || BitConverter.ToUInt32(file, 0) != file.Length || BitConverter.ToUInt32(file, 4) != 1 // VREG
            || (BitConverter.ToUInt32(file, 56) & 0x40000000) != 0) return null; // SF_DATALESS
        var revision = new MacPreviewRevision(volumeId, BitConverter.ToUInt64(file, 60), BitConverter.ToInt64(file, 68),
            BitConverter.ToInt64(file, 8), BitConverter.ToInt64(file, 16), BitConverter.ToInt64(file, 24),
            BitConverter.ToInt64(file, 32), BitConverter.ToInt64(file, 40), BitConverter.ToInt64(file, 48));
        return revision.FileId != 0 && revision.Length >= 0 && revision.CreatedSeconds > 0 && revision.ChangedSeconds > 0
            && revision.CreatedNanoseconds is >= 0 and < 1000000000 && revision.ModifiedNanoseconds is >= 0 and < 1000000000
            && revision.ChangedNanoseconds is >= 0 and < 1000000000 ? revision : null;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeList
    { public ushort Count, Reserved; public uint Common, Volume, Directory, File, Fork; }
    [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)]
    private static extern int getattrlist([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ref AttributeList attributes,
        [Out] byte[] buffer, nuint size, nuint options);
    [DllImport("/usr/lib/libSystem.B.dylib")]
    private static extern IntPtr realpath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr resolved);
    [DllImport("/usr/lib/libSystem.B.dylib")]
    private static extern void free(IntPtr pointer);
}
