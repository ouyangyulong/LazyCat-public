using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace LazyCat.Services;

// SKManagedStream rents the entire native read size. This bridge copies in fixed chunks instead.
// Failures must be returned to managed code, never thrown through a reverse native callback.
internal sealed class BoundedSkiaStream(Stream stream, CancellationToken token) : SKAbstractManagedStream
{
    private byte[] buffer = new byte[64 * 1024];
    private ExceptionDispatchInfo? failure;
    public void ThrowIfFailed()
    { failure?.Throw(); token.ThrowIfCancellationRequested(); }

    protected override IntPtr OnRead(IntPtr destination, IntPtr size)
    {
        if (failure is not null) return IntPtr.Zero;
        try
        {
            token.ThrowIfCancellationRequested();
            var count = size.ToInt64();
            if (count < 0) throw new IOException("图片读取请求过大。");
            long read = 0;
            while (read < count)
            {
                token.ThrowIfCancellationRequested();
                var take = (int)Math.Min(buffer.Length, count - read);
                var actual = stream.Read(buffer, 0, take);
                if (actual == 0) break;
                if (destination != IntPtr.Zero)
                    Marshal.Copy(buffer, 0, new IntPtr(checked(destination.ToInt64() + read)), actual);
                read += actual;
            }
            return new IntPtr(read);
        }
        catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); return IntPtr.Zero; }
    }

    private T Guard<T>(Func<T> action, T fallback)
    {
        if (failure is not null) return fallback;
        try { token.ThrowIfCancellationRequested(); return action(); }
        catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); return fallback; }
    }

    protected override IntPtr OnPeek(IntPtr destination, IntPtr size) => Guard(() =>
    {
        var position = stream.Position;
        try { return OnRead(destination, size); }
        finally { stream.Position = position; }
    }, IntPtr.Zero);
    protected override bool OnIsAtEnd() => Guard(() => stream.Position >= stream.Length, true);
    protected override bool OnHasPosition() => stream.CanSeek;
    protected override bool OnHasLength() => stream.CanSeek;
    protected override IntPtr OnGetPosition() => Guard(() => new IntPtr(stream.Position), IntPtr.Zero);
    protected override IntPtr OnGetLength() => Guard(() => new IntPtr(stream.Length), IntPtr.Zero);
    protected override bool OnRewind() => OnSeek(IntPtr.Zero);
    protected override bool OnSeek(IntPtr position) => Guard(() =>
    {
        var target = position.ToInt64();
        if (target < 0 || target > stream.Length) return false;
        stream.Position = target; return true;
    }, false);
    protected override bool OnMove(int offset) => Guard(() => OnSeek(new IntPtr(checked(stream.Position + offset))), false);
    protected override IntPtr OnCreateNew() => IntPtr.Zero;
    protected override IntPtr OnDuplicate() => IntPtr.Zero;
    protected override IntPtr OnFork() => IntPtr.Zero;
    protected override void DisposeManaged() { buffer = Array.Empty<byte>(); base.DisposeManaged(); }
}
