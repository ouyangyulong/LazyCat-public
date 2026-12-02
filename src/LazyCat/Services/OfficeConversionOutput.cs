using LazyCat.Core;

namespace LazyCat.Services;

// Bounded streaming output: reject before allocating the next chunk, rather than
// asking the converter to create an unlimited byte[] and checking afterwards.
internal sealed class OfficeConversionOutput(CancellationToken token, long maximum = OfficeInput.MaximumBytes) : Stream
{
    private readonly SegmentedMemoryStream bytes = new();
    public byte[] ToArray()
    {
        token.ThrowIfCancellationRequested();
        var result = new byte[checked((int)bytes.Length)];
        bytes.Position = 0;
        try { bytes.ReadExactly(result); return result; }
        finally { bytes.Position = bytes.Length; }
    }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => bytes.CanWrite;
    public override long Length => bytes.Length;
    public override long Position { get => bytes.Length; set => throw new NotSupportedException(); }
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        token.ThrowIfCancellationRequested();
        if (buffer.Length > maximum - bytes.Length) throw new NotSupportedException("Office 转换页面数据超过当前 64 MiB 阅读限制。");
        bytes.Write(buffer);
    }
    public override void WriteByte(byte value) { Span<byte> one = stackalloc byte[1]; one[0] = value; Write(one); }
    public override void Flush() => token.ThrowIfCancellationRequested();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) bytes.Dispose(); base.Dispose(disposing); }
}
