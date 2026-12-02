using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace LazyCat.Services;

// PDFium asks for byte ranges. Never copy or pin an entire local PDF.
// All callbacks run inside OfficeDocumentPages' native lock; exceptions stay in managed code.
internal sealed class PdfFileReader : IDisposable
{
    private readonly Stream file;
    private readonly Delegate callback;
    private CancellationToken token;
    private ExceptionDispatchInfo? failure;
    private readonly DateTime modified;
    private readonly string sourcePath;
    private readonly bool backgroundSafe;
    public long Length { get; }
    public long BytesRead { get; private set; }

    public PdfFileReader(string path)
    {
        sourcePath = path;
        backgroundSafe = LazyCat.Core.BackgroundFileRead.Active;
        file = LazyCat.Core.BackgroundFileRead.Active ? LazyCat.Core.BackgroundFileRead.Open(path)
            : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 1, FileOptions.RandomAccess);
        Length = file.Length;
        modified = LazyCat.Core.WindowsBackgroundRead.LastWriteTime(file);
        callback = OperatingSystem.IsWindows() ? new Read32((_, position, buffer, size) => Read(position, buffer, size))
            : new Read64((_, position, buffer, size) => Read(position, buffer, size));
    }

    public void Begin(CancellationToken cancellation)
    {
        token = cancellation; failure = null; cancellation.ThrowIfCancellationRequested();
        Validate();
    }
    private void Validate()
    {
        if (file.Length != Length || LazyCat.Core.WindowsBackgroundRead.LastWriteTime(file) != modified)
            throw new ContentSourceChangedException();
    }
    public void ThrowIfFailed() { failure?.Throw(); token.ThrowIfCancellationRequested(); Validate(); }

    public IntPtr Load(string? password)
    {
        var pointer = Marshal.GetFunctionPointerForDelegate(callback);
        if (OperatingSystem.IsWindows())
        {
            // The SDK's unsigned long byte offsets are 32-bit on Windows.
            if (Length > uint.MaxValue) throw new NotSupportedException("当前 Windows PDF 读取接口无法寻址超过 4 GiB 的文件。");
            var access = new Access32 { Length = (uint)Length, Read = pointer };
            return Load32(ref access, password);
        }
        var wide = new Access64 { Length = (ulong)Length, Read = pointer };
        return Load64(ref wide, password);
    }

    private unsafe int Read(ulong position, IntPtr buffer, ulong size)
    {
        if (failure is not null) return 0;
        try
        {
            // A foreground PDF can later receive background prefetch requests.
            // Borrow a protected read handle for this callback without reopening
            // foreground access or accidentally mixing a replaced source file.
            using var guarded = OperatingSystem.IsWindows() && LazyCat.Core.BackgroundFileRead.Active && !backgroundSafe
                ? LazyCat.Core.BackgroundFileRead.Open(sourcePath) : null;
            if (guarded is not null && !LazyCat.Core.WindowsBackgroundRead.SameFile(file, guarded))
                throw new ContentSourceChangedException();
            var input = guarded ?? file;
            if (position > (ulong)Length || size > (ulong)Length - position) throw new EndOfStreamException("PDF 读取范围无效。");
            while (size != 0)
            {
                // A canceled UI request is not an I/O failure. PDFium may retain failed
                // object/image parses in the document; returning zero here poisons later pages.
                // Finish this native byte-range request, then cancel at its API boundary.
                var chunk = (int)Math.Min(size, 65536UL);
                input.Position = (long)position;
                var read = input.Read(new Span<byte>((void*)buffer, chunk));
                if (read == 0) throw new EndOfStreamException("PDF 数据已改变或未完整读取，请刷新后重试。");
                BytesRead += read;
                buffer += read; position += (uint)read; size -= (uint)read;
            }
            return 1;
        }
        catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); return 0; }
    }

    public void Dispose() { file.Dispose(); GC.KeepAlive(callback); }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Read32(IntPtr parameter, uint position, IntPtr buffer, uint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Read64(IntPtr parameter, ulong position, IntPtr buffer, ulong size);
    [StructLayout(LayoutKind.Sequential)] private struct Access32 { public uint Length; public IntPtr Read; public IntPtr Parameter; }
    [StructLayout(LayoutKind.Sequential)] private struct Access64 { public ulong Length; public IntPtr Read; public IntPtr Parameter; }
    [DllImport("pdfium", EntryPoint = "FPDF_LoadCustomDocument", CallingConvention = CallingConvention.Winapi)]
    private static extern IntPtr Load32(ref Access32 access, [MarshalAs(UnmanagedType.LPUTF8Str)] string? password);
    [DllImport("pdfium", EntryPoint = "FPDF_LoadCustomDocument", CallingConvention = CallingConvention.Winapi)]
    private static extern IntPtr Load64(ref Access64 access, [MarshalAs(UnmanagedType.LPUTF8Str)] string? password);
}
