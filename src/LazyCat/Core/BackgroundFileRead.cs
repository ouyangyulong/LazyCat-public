using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LazyCat.Core;

// Logical request scope flows across awaits; native thread policy never does.
// Apply the latter only around synchronous I/O, restoring it on the same thread.
public static class BackgroundFileRead
{
    private static readonly AsyncLocal<int> depth = new();
    private static readonly IDisposable noOp = new Scope(null);
    private static bool workerRestricted;
    public static bool Active => workerRestricted || depth.Value > 0;
    public static IDisposable Enter()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) return noOp;
        var previous = depth.Value; depth.Value = previous + 1;
        return new Scope(() => depth.Value = previous);
    }
    public static void RequireResident(string path)
    {
        if (Active && !FileAvailability.CanPreviewPath(path))
            throw new IOException("文件未在本地就绪，后台读取已跳过。请主动打开文件后重试。");
    }
    public static IDisposable DenyHydration(bool always = false)
    {
        if (OperatingSystem.IsWindows()) return always ? Enter() : noOp;
        if (!OperatingSystem.IsMacOS() || !always && !Active) return noOp;
        // Darwin resource.h: MATERIALIZE_DATALESS_FILES=3, THREAD=1, OFF=1.
        var previous = getiopolicy_np(3, 1);
        if (previous < 0 || setiopolicy_np(3, 1, 1) != 0)
            throw new IOException("无法禁止后台下载，已跳过内容读取。");
        return new Scope(() =>
        {
            if (setiopolicy_np(3, 1, previous) != 0)
                System.Diagnostics.Trace.WriteLine("Failed to restore Darwin materialization policy; thread remains restricted.");
        });
    }
    public static void DenyWorkerHydration()
    {
        if (OperatingSystem.IsWindows()) workerRestricted = true;
        if (OperatingSystem.IsMacOS() && setiopolicy_np(3, 0, 1) != 0)
            throw new IOException("无法禁止预览工作进程下载，已跳过预览。");
    }
    public static Stream Open(string path, FileShare share = FileShare.ReadWrite | FileShare.Delete) => Active
        ? OperatingSystem.IsWindows() ? WindowsBackgroundRead.Open(path, share)
            : new MacResidentReadStream(path, share)
        : new FileStream(path, FileMode.Open, FileAccess.Read, share);

    private sealed class Scope(Action? restore) : IDisposable
    { private Action? restore = restore; public void Dispose() => Interlocked.Exchange(ref restore, null)?.Invoke(); }
    [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)] private static extern int getiopolicy_np(int type, int scope);
    [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)] private static extern int setiopolicy_np(int type, int scope, int policy);
}

// Capture request intent at open, so a stream cannot start hydrating after an
// await or after an external eviction between the metadata check and the read.
internal class MacResidentReadStream : FileStream
{
    private readonly bool restricted;
    public MacResidentReadStream(string path, FileShare share = FileShare.ReadWrite | FileShare.Delete) : base(OpenHandle(path, share), FileAccess.Read) => restricted = OperatingSystem.IsMacOS() && BackgroundFileRead.Active;
    private static SafeFileHandle OpenHandle(string path, FileShare share)
    {
        BackgroundFileRead.RequireResident(path);
        using var policy = BackgroundFileRead.DenyHydration();
        return File.OpenHandle(path, FileMode.Open, FileAccess.Read, share);
    }
    public override int Read(byte[] buffer, int offset, int count)
    { using var policy = BackgroundFileRead.DenyHydration(restricted); return base.Read(buffer, offset, count); }
    public override int Read(Span<byte> buffer)
    { using var policy = BackgroundFileRead.DenyHydration(restricted); return base.Read(buffer); }
    public override int ReadByte()
    { using var policy = BackgroundFileRead.DenyHydration(restricted); return base.ReadByte(); }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        restricted ? Task.Run(() => { token.ThrowIfCancellationRequested(); return Read(buffer, offset, count); }, token)
            : base.ReadAsync(buffer, offset, count, token);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
        restricted ? new(Task.Run(() => { token.ThrowIfCancellationRequested(); return Read(buffer.Span); }, token))
            : base.ReadAsync(buffer, token);
}

// Cancellation-aware archive/property adapters share the same platform-safe open.
public class ResidentReadStream(string path, FileShare share = FileShare.ReadWrite | FileShare.Delete) : Stream
{
    private readonly Stream input = BackgroundFileRead.Open(path, share);
    public override bool CanRead => input.CanRead;
    public override bool CanSeek => input.CanSeek;
    public override bool CanWrite => false;
    public override long Length => input.Length;
    public override long Position { get => input.Position; set => input.Position = value; }
    public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => input.Read(buffer);
    public override int ReadByte() => input.ReadByte();
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => input.ReadAsync(buffer, offset, count, token);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => input.ReadAsync(buffer, token);
    public override long Seek(long offset, SeekOrigin origin) => input.Seek(offset, origin);
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) input.Dispose(); base.Dispose(disposing); }
}
