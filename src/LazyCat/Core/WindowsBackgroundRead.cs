using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LazyCat.Core;

// Background reads open the reparse point itself first, without triggering recall.
// Fully resident cloud data is read under a Cloud Files protected oplock reference.
internal static class WindowsBackgroundRead
{
    internal static FileStream OpenForNativePreview(string path)
    {
        var stream = Open(path, FileShare.Read);
        if (stream is FileStream file) return file;
        stream.Dispose();
        throw new IOException("云文件只使用已有系统缩略图，已跳过不受控的原生内容读取。");
    }

    internal static bool SameFile(Stream left, Stream right) => WithHandle(left, firstHandle => WithHandle(right, secondHandle =>
        GetFileInformationByHandle(firstHandle, out var first) && GetFileInformationByHandle(secondHandle, out var second)
        && first.Volume == second.Volume && first.IndexHigh == second.IndexHigh && first.IndexLow == second.IndexLow));
    internal static DateTime LastWriteTime(Stream stream) => WithHandle(stream, File.GetLastWriteTimeUtc);
    private static T WithHandle<T>(Stream stream, Func<SafeFileHandle, T> read) => stream switch
    {
        FileStream file => read(file.SafeFileHandle),
        CloudStream cloud => cloud.WithHandle(read),
        _ => throw new IOException("读取来源没有可验证的文件身份。")
    };
    public static Stream Open(string path, FileShare share)
    {
        if (!WindowsVolumes.CanReadInBackground(path))
            throw new IOException("此挂载位置无法验证本地驻留状态，后台读取已跳过。");
        var file = CreateFileW(path, 0x80000000, (uint)(share & ~FileShare.Write), IntPtr.Zero, 3, 0x00300000, IntPtr.Zero);
        if (file.IsInvalid) { var code = Marshal.GetLastWin32Error(); file.Dispose(); throw new IOException("无法安全读取后台文件。", new Win32Exception(code)); }
        try
        {
            if (!GetFileInformationByHandleEx(file, 9, out var tags, 8)) throw new IOException("无法确认后台文件状态。");
            if ((tags.Attributes & (0x1000u | 0x40000u | 0x400000u)) != 0)
                throw new IOException("文件需要取回数据，后台读取已跳过。");
            if ((tags.Attributes & 0x400) == 0)
            {
                var stream = new FileStream(file, FileAccess.Read);
                file = null!;
                return stream;
            }
            if (!FileAvailability.Classify(tags.Attributes, tags.Tag, CfGetPlaceholderStateFromAttributeTag(tags.Attributes, tags.Tag)).CanPreview)
                throw new IOException("文件未在本地就绪，后台读取已跳过。");
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        { throw new IOException("系统无法保护云文件后台读取，已跳过。", error); }
        finally { file?.Dispose(); }
        return OpenCloud(path);
    }

    internal static Stream OpenCloud(string path)
    {
        IntPtr protectedHandle = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(CfOpenFileWithOplock(path, 1, out protectedHandle));
            if (!CfReferenceProtectedHandle(protectedHandle)) throw new IOException("云文件正在变化，后台读取已跳过。");
            var referenced = protectedHandle;
            try
            {
                var handle = new SafeFileHandle(CfGetWin32HandleFromProtectedHandle(protectedHandle), ownsHandle: false);
                var length = RandomAccess.GetLength(handle);
                var result = new CloudStream(handle, protectedHandle, length);
                protectedHandle = IntPtr.Zero;
                return result;
            }
            finally { CfReleaseProtectedHandle(referenced); }
        }
        catch (Exception error) when (error is COMException or DllNotFoundException or EntryPointNotFoundException)
        { throw new IOException("无法保护云文件后台读取，已跳过。", error); }
        finally { if (protectedHandle != IntPtr.Zero) CfCloseHandle(protectedHandle); }
    }

    private sealed class CloudStream(SafeFileHandle handle, IntPtr protectedHandle, long length) : Stream
    {
        ~CloudStream() { Dispose(false); }
        private long position;
        private IntPtr cloud = protectedHandle;
        public override bool CanRead => cloud != IntPtr.Zero;
        public override bool CanSeek => CanRead;
        public override bool CanWrite => false;
        internal T WithHandle<T>(Func<SafeFileHandle, T> read)
        {
            if (cloud == IntPtr.Zero || !CfReferenceProtectedHandle(cloud)) throw new IOException("云文件后台句柄已失效。");
            try { return read(handle); }
            finally { CfReleaseProtectedHandle(cloud); }
        }
        public override long Length => length;
        public override long Position { get => position; set => position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value)); }
        public override long Seek(long offset, SeekOrigin origin) => Position = checked((origin switch
        { SeekOrigin.Begin => 0, SeekOrigin.Current => position, SeekOrigin.End => length, _ => throw new ArgumentOutOfRangeException(nameof(origin)) }) + offset);
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (cloud == IntPtr.Zero || !CfReferenceProtectedHandle(cloud)) throw new IOException("云文件后台读取已失效。");
            try
            {
                var count = (int)Math.Min(buffer.Length, Math.Max(0, length - position));
                if (count == 0) return 0;
                var range = new FileRange();
                if (CfGetPlaceholderRangeInfo(handle, 1, position, count, out range, 16, out var returned) < 0
                    || returned != 16 || range.Offset < 0 || range.Length < 0 || range.Offset > position || range.Length < position - range.Offset + count)
                    throw new IOException("读取范围未在本地就绪，后台读取已跳过。");
                // CldApi already owns the handle's completion-port binding. Use
                // a private overlapped event rather than binding it to .NET's pool.
                var read = ReadProtected(handle, buffer[..count], position);
                position += read;
                return read;
            }
            finally { CfReleaseProtectedHandle(cloud); }
        }
        public override int ReadByte() { Span<byte> value = stackalloc byte[1]; return Read(value) == 0 ? -1 : value[0]; }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            Task.Run(() => { token.ThrowIfCancellationRequested(); return Read(buffer, offset, count); }, token);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            new(Task.Run(() => { token.ThrowIfCancellationRequested(); return Read(buffer.Span); }, token));
        public override void CopyTo(Stream destination, int bufferSize)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);
            using var budget = ResourceBudget.Shared.Reserve("background-copy-buffer", Math.Min(bufferSize, 65536));
            var buffer = new byte[Math.Min(bufferSize, 65536)];
            int read;
            while ((read = Read(buffer, 0, buffer.Length)) > 0) destination.Write(buffer, 0, read);
        }
        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);
            using var budget = ResourceBudget.Shared.Reserve("background-copy-buffer", Math.Min(bufferSize, 65536));
            var buffer = new byte[Math.Min(bufferSize, 65536)];
            int read;
            while ((read = await ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
                await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
        }
        protected override void Dispose(bool disposing)
        { try { base.Dispose(disposing); } finally { var old = Interlocked.Exchange(ref cloud, IntPtr.Zero); if (old != IntPtr.Zero) CfCloseHandle(old); handle.Dispose(); } }
        public override ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    [StructLayout(LayoutKind.Sequential)] private struct AttributeTag { public uint Attributes, Tag; }
    [StructLayout(LayoutKind.Sequential)] private struct FileInfo
    { public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }
    [StructLayout(LayoutKind.Sequential)] private struct FileRange { public long Offset, Length; }
    [StructLayout(LayoutKind.Sequential)] private struct OverlappedRead
    { public IntPtr Internal, InternalHigh; public uint Offset, OffsetHigh; public IntPtr Event; }
    internal static unsafe int ReadProtected(SafeFileHandle file, Span<byte> buffer, long offset)
    {
        using var completed = CreateEventW(IntPtr.Zero, true, false, null);
        if (completed.IsInvalid) throw new IOException("无法保护云文件读取完成事件。", new Win32Exception(Marshal.GetLastWin32Error()));
        // The low event bit suppresses completion packets on CldApi's port.
        var request = new OverlappedRead { Offset = (uint)offset, OffsetHigh = (uint)((ulong)offset >> 32),
            Event = completed.DangerousGetHandle() | 1 };
        fixed (byte* target = buffer)
        {
            if (!ReadFile(file, target, (uint)buffer.Length, out var read, ref request))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != 997 || !GetOverlappedResult(file, ref request, out read, true))
                    throw new IOException("云文件本地数据读取失败。", new Win32Exception(error == 997 ? Marshal.GetLastWin32Error() : error));
            }
            return checked((int)read);
        }
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateEventW(IntPtr security, [MarshalAs(UnmanagedType.Bool)] bool manual,
        [MarshalAs(UnmanagedType.Bool)] bool initial, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool ReadFile(SafeFileHandle file, byte* buffer, uint count, out uint read, ref OverlappedRead request);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOverlappedResult(SafeFileHandle file, ref OverlappedRead request, out uint read, [MarshalAs(UnmanagedType.Bool)] bool wait);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out AttributeTag info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfo info);
    [DllImport("cldapi.dll")] private static extern uint CfGetPlaceholderStateFromAttributeTag(uint attributes, uint tag);
    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)] private static extern int CfOpenFileWithOplock(string path, uint flags, out IntPtr handle);
    [DllImport("cldapi.dll")] [return: MarshalAs(UnmanagedType.U1)] private static extern bool CfReferenceProtectedHandle(IntPtr handle);
    [DllImport("cldapi.dll")] private static extern void CfReleaseProtectedHandle(IntPtr handle);
    [DllImport("cldapi.dll")] private static extern IntPtr CfGetWin32HandleFromProtectedHandle(IntPtr handle);
    [DllImport("cldapi.dll")] private static extern void CfCloseHandle(IntPtr handle);
    [DllImport("cldapi.dll")] private static extern int CfGetPlaceholderRangeInfo(SafeFileHandle handle, int kind, long offset, long length,
        out FileRange range, int size, out int returned);
}
