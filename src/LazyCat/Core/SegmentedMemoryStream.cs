namespace LazyCat.Core;

// Seekable ZIP member storage without a contiguous, full-file large-object-heap allocation.
internal sealed class SegmentedMemoryStream : Stream
{
    internal const int BlockSize = 64 * 1024;
    private readonly List<byte[]> blocks = new();
    private readonly List<IDisposable> reservations = new();
    private void AllocateBlock()
    {
        var reservation = ResourceBudget.Shared.Reserve("archive-members", BlockSize);
        try { blocks.Add(new byte[BlockSize]); reservations.Add(reservation); }
        catch { reservation.Dispose(); throw; }
    }
    private long length;
    private long position;
    private bool disposed;
    public override bool CanRead => !disposed;
    public override bool CanSeek => !disposed;
    public override bool CanWrite => !disposed;
    public override long Length { get { ThrowIfDisposed(); return length; } }
    public override long Position
    {
        get { ThrowIfDisposed(); return position; }
        set { ThrowIfDisposed(); ArgumentOutOfRangeException.ThrowIfNegative(value); position = value; }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
    public override void Flush() => ThrowIfDisposed();
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        ThrowIfDisposed();
        var count = (int)Math.Min(buffer.Length, Math.Max(0, length - position));
        var copied = 0;
        while (copied < count)
        {
            var offset = (int)(position % BlockSize);
            var take = Math.Min(count - copied, BlockSize - offset);
            blocks[(int)(position / BlockSize)].AsSpan(offset, take).CopyTo(buffer[copied..]);
            position += take; copied += take;
        }
        return count;
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ThrowIfDisposed();
        var end = checked(position + buffer.Length);
        while ((long)blocks.Count * BlockSize < end) AllocateBlock();
        // New blocks are zero initialized; zero any gap exposed after a previous truncation.
        if (position > length) Clear(length, position);
        var copied = 0;
        while (copied < buffer.Length)
        {
            var offset = (int)(position % BlockSize);
            var take = Math.Min(buffer.Length - copied, BlockSize - offset);
            buffer.Slice(copied, take).CopyTo(blocks[(int)(position / BlockSize)].AsSpan(offset, take));
            position += take; copied += take;
        }
        length = Math.Max(length, position);
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
    { token.ThrowIfCancellationRequested(); Write(buffer.Span); return ValueTask.CompletedTask; }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = checked((origin switch
        { SeekOrigin.Begin => 0, SeekOrigin.Current => position, SeekOrigin.End => length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)) }) + offset);
        return position;
    }

    public override void SetLength(long value)
    {
        ThrowIfDisposed(); ArgumentOutOfRangeException.ThrowIfNegative(value);
        while ((long)blocks.Count * BlockSize < value) AllocateBlock();
        if (value > length) Clear(length, value);
        length = value;
    }

    private void Clear(long from, long to)
    {
        while (from < to)
        {
            var offset = (int)(from % BlockSize);
            var take = (int)Math.Min(to - from, BlockSize - offset);
            blocks[(int)(from / BlockSize)].AsSpan(offset, take).Clear();
            from += take;
        }
    }

    protected override void Dispose(bool disposing)
    {
        disposed = true;
        blocks.Clear(); length = position = 0;
        foreach (var reservation in reservations) reservation.Dispose();
        reservations.Clear();
        base.Dispose(disposing);
    }
}
