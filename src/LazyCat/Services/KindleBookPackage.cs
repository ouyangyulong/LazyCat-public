using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using LazyCat.Core;

namespace LazyCat.Services;

// The reader uses the original file for identity and a private EPUB package for content.
internal sealed class KindleBookPackage(string directory, SourceVersion source) : IDisposable
{
    private const long MaxInputBytes = 128L << 20;
    private const long MaxPackageBytes = 192L << 20;
    private const long MaxCoverBytes = 32L << 20;
    private const string InputName = "book.mobi";
    private const string PackageName = "book.epub";

    private readonly string directory = directory;
    public SourceVersion Source { get; } = source;

    public ZipArchive Open()
    {
        var stream = File.Open(Path.Combine(directory, PackageName), FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete);
        try { return new ZipArchive(stream, ZipArchiveMode.Read); }
        catch { stream.Dispose(); throw; }
    }

    public void Dispose()
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (DirectoryNotFoundException) { }
        catch (IOException error) { Trace.WriteLine(error.Message); }
        catch (UnauthorizedAccessException error) { Trace.WriteLine(error.Message); }
    }

    public static async Task<KindleBookPackage> ConvertAsync(string path, CancellationToken token)
    {
        var package = await RunAsync(path, coverOnly: false, token).ConfigureAwait(false);
        return package ?? throw new InvalidDataException("Kindle 电子书没有可读正文。");
    }

    public static async Task<EpubCover?> ReadCoverAsync(string path, CancellationToken token)
    {
        using var package = await RunAsync(path, coverOnly: true, token).ConfigureAwait(false);
        if (package is null) return null;
        var cover = Directory.EnumerateFiles(package.directory, "book_cover.*").Single();
        var size = new FileInfo(cover).Length;
        if (size is <= 0 or > MaxCoverBytes)
            throw new ContentReadLimitException("Kindle 封面超过读取限制或为空。");
        var lease = ResourceLease<byte[]>.Create(() => File.ReadAllBytes(cover), _ => {},
            "kindle-cover-input", size * 3 + 32768);
        try
        {
            token.ThrowIfCancellationRequested();
            if (SourceVersion.Capture(path) != package.Source) throw new ContentSourceChangedException();
            return new EpubCover(Path.GetFileName(cover), lease);
        }
        catch { lease.Dispose(); throw; }
    }

    private static Task<KindleBookPackage?> RunAsync(string path, bool coverOnly, CancellationToken token) =>
        Task.Run(async () =>
    {
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(
            coverOnly ? ContentWorkLane.PreviewArchive : ContentWorkLane.DocumentWorker, token).ConfigureAwait(false);
        var version = SourceVersion.Capture(path);
        if (!version.Exists) throw new FileNotFoundException("Kindle 电子书不可访问。", path);
        if (version.Length > MaxInputBytes)
            throw new ContentReadLimitException("Kindle 电子书超过当前转换大小限制（128 MiB）。");
        ValidateSource(path, version.Length);

        // libmobi loads the record table and data in its own process.
        using var budget = ResourceBudget.Shared.Reserve("kindle-worker-estimate",
            (coverOnly ? version.Length * 2 + (8L << 20) : version.Length * 4 + (32L << 20)));
        var package = new KindleBookPackage(ProjectStorage.CreateTemporaryDirectory("LazyCat-Kindle-").FullName, version);
        try
        {
            var input = Path.Combine(package.directory, InputName);
            if (OperatingSystem.IsWindows())
            {
                // The upstream worker uses narrow paths on Windows. Its working
                // directory can be Unicode, and its argument is always ASCII.
                await using var source = BackgroundFileRead.Open(path);
                await using var target = File.Create(input);
                await source.CopyToAsync(target, token).ConfigureAwait(false);
            }
            else File.CreateSymbolicLink(input, Path.GetFullPath(path));

            var (code, output) = await RunWorkerAsync(package.directory, coverOnly, token).ConfigureAwait(false);
            File.Delete(input);
            token.ThrowIfCancellationRequested();
            if (SourceVersion.Capture(path) != version) throw new ContentSourceChangedException();
            if (output.Contains("Document is encrypted", StringComparison.Ordinal) ||
                output.Contains("DRM support not included", StringComparison.Ordinal))
                throw new NotSupportedException("此 Kindle 电子书使用 DRM。");
            if (coverOnly && code != 0 && output.Contains("Cover not found", StringComparison.Ordinal))
            {
                package.Dispose();
                return null;
            }
            if (code != 0)
            {
                Trace.WriteLine($"Kindle conversion exited with code {code}: {output}");
                throw new InvalidDataException("无法解析 Kindle 电子书的记录或资源。");
            }
            if (!coverOnly)
            {
                var result = new FileInfo(Path.Combine(package.directory, PackageName));
                if (!result.Exists || result.Length == 0)
                    throw new NotSupportedException("此 Kindle 变体无法作为流式或固定版式电子书打开。");
                if (result.Length > MaxPackageBytes)
                    throw new ContentReadLimitException("Kindle 电子书重建后的内容超过当前转换限制（192 MiB）。");
            }
            return package;
        }
        catch { package.Dispose(); throw; }
    }, token);

    private static void ValidateSource(string path, long length)
    {
        using var stream = BackgroundFileRead.Open(path);
        Span<byte> header = stackalloc byte[86];
        if (length < header.Length)
            throw new InvalidDataException("Kindle 文件头不完整。");
        stream.ReadExactly(header);
        if (!header.Slice(60, 8).SequenceEqual("BOOKMOBI"u8))
            throw new NotSupportedException("此文件不是受支持的 MOBI 或 KF8 电子书。");
        var records = BinaryPrimitives.ReadUInt16BigEndian(header[76..]);
        var first = BinaryPrimitives.ReadUInt32BigEndian(header[78..]);
        if (records == 0 || first < 78 + 8 * records || first + 40L > length)
            throw new InvalidDataException("Kindle 电子书记录表无效。");
        stream.Position = first;
        Span<byte> record = stackalloc byte[20];
        stream.ReadExactly(record);
        if (!record[16..].SequenceEqual("MOBI"u8))
            throw new InvalidDataException("Kindle 电子书缺少 MOBI 主头。");
        if (BinaryPrimitives.ReadUInt16BigEndian(record[12..]) != 0)
            throw new NotSupportedException("此 Kindle 电子书使用 DRM。");
    }

    private static async Task<(int Code, string Output)> RunWorkerAsync(string directory, bool coverOnly,
        CancellationToken token)
    {
        var platform = OperatingSystem.IsMacOS() ? "osx"
            : OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "win-x64"
            : throw new NotSupportedException("此平台没有 Kindle 电子书解析组件。");
        var worker = Path.Combine(AppContext.BaseDirectory, "runtimes", platform, "native",
            OperatingSystem.IsWindows() ? "mobitool.exe" : "mobitool");
        if (!File.Exists(worker)) throw new NotSupportedException("缺少 Kindle 电子书解析组件。");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(coverOnly ? 12 : 60));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(worker)
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { coverOnly ? "-c" : "-e", "-o", ".", InputName }
            }
        };
        timeout.Token.ThrowIfCancellationRequested();
        process.Start();
        var output = ReadDiagnosticsAsync(process.StandardOutput);
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("Kindle 电子书解析超时。");
        }
        finally { await Task.WhenAll(output, errors).ConfigureAwait(false); }
        return (process.ExitCode, await output.ConfigureAwait(false));
    }

    private static async Task<string> ReadDiagnosticsAsync(StreamReader reader)
    {
        var kept = new StringBuilder();
        var buffer = new char[1024];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
            kept.Append(buffer, 0, Math.Min(count, 8192 - kept.Length));
        return kept.ToString();
    }
}
