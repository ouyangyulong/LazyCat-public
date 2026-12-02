using System.Runtime.InteropServices;
using System.Text;

namespace LazyCat.Core;

public static unsafe partial class UnrarReader
{
    // The official Unix SDK uses packed structures too, but wchar_t is UTF-32.
    // Keep the Windows UTF-16 layout separate rather than reusing its offsets.
    private static nint AllocateMacString(string value)
    {
        var bytes = Encoding.UTF32.GetBytes(value + '\0');
        var buffer = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, buffer, bytes.Length);
        return buffer;
    }

    private static void WriteMacPassword(nint destination, nint capacity, string password)
    {
        var bytes = Encoding.UTF32.GetBytes(password);
        if ((long)capacity <= bytes.Length / sizeof(uint)) throw new NotSupportedException("密码过长。");
        Marshal.Copy(bytes, 0, destination, bytes.Length);
        ((uint*)destination)[bytes.Length / sizeof(uint)] = 0;
    }

    private sealed partial class Session
    {
        private Entry? NextMac()
        {
            token.ThrowIfCancellationRequested();
            var header = new MacHeader { FileNameEx = memberName, FileNameExCapacity = NameCapacity };
            var name = new Span<uint>((void*)memberName, NameCapacity);
            name.Clear();
            var code = native.ReadHeader(handle, &header);
            if (code == 10) { Check(0); return null; }
            Check(code);
            if ((header.Flags & 3) != 0) throw new NotSupportedException("暂不支持分卷 RAR，请先提取后阅读。");
            var length = name.IndexOf(0u);
            if (length < 0 || length == NameCapacity - 1) throw new NotSupportedException("RAR 包内路径过长。");
            return new(Encoding.UTF32.GetString(new ReadOnlySpan<byte>((void*)memberName, length * sizeof(uint))),
                ((ulong)header.SizeHigh << 32) | header.Size, header.Flags, (long)header.Dictionary * 1024,
                header.RedirType != 0, header.Attributes);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct MacHeader
    {
        public fixed byte ArchiveName[1024];
        public fixed uint ArchiveNameW[1024];
        public fixed byte FileName[1024];
        public fixed uint FileNameW[1024];
        public uint Flags, PackSize, PackSizeHigh, Size, SizeHigh, Host, Crc, Time, Version, Method, Attributes;
        public nint Comment;
        public uint CommentCapacity, CommentSize, CommentState, Dictionary, HashType;
        public fixed byte Hash[32];
        public uint RedirType;
        public nint RedirName;
        public uint RedirCapacity, DirTarget, MtimeLow, MtimeHigh, CtimeLow, CtimeHigh, AtimeLow, AtimeHigh;
        public nint ArchiveNameEx;
        public uint ArchiveNameExCapacity;
        public nint FileNameEx;
        public uint FileNameExCapacity;
        public fixed uint Reserved[982];
    }
}
