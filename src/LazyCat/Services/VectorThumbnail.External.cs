using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using LazyCat.Core;
using SkiaSharp;

namespace LazyCat.Services;

internal static partial class VectorThumbnail
{
    private static readonly ResourceLoadGate externalRender = new(1);

    internal static async Task<Bitmap?> TryExternalAsync(string path, int side, CancellationToken token)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var cad = extension is ".dwg" or ".dxf";
        if (!cad && extension is not (".eps" or ".epsi" or ".epsf")) return null;
        var executable = FindExternalRenderer(path);
        if (executable is null) return null;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(cad ? 15 : 8));
        var request = deadline.Token;
        try
        {
            using var slot = await externalRender.EnterAsync(request).ConfigureAwait(false);
            var directory = ProjectStorage.CreateTemporaryDirectory("LazyCat-vector-");
            try
            {
                var input = Path.Combine(directory.FullName, "source" + extension);
                var output = Path.Combine(directory.FullName, "preview.png");
                using (var original = BackgroundFileRead.Open(path))
                {
                    var remaining = original.Length;
                    if (remaining is <= 0 or > PreviewWorkPolicy.LargeSourceBytes) return null;
                    using var staged = new FileStream(input, FileMode.CreateNew, FileAccess.Write);
                    var buffer = new byte[65536];
                    while (remaining > 0)
                    {
                        var chunk = buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining));
                        await original.ReadExactlyAsync(chunk, request).ConfigureAwait(false);
                        await staged.WriteAsync(chunk, request).ConfigureAwait(false);
                        remaining -= chunk.Length;
                    }
                }
                var start = new ProcessStartInfo(executable)
                {
                    WorkingDirectory = directory.FullName,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                if (cad)
                {
                    foreach (var argument in new[] { input, "--output", output, "--format", "png",
                        "--width", side.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "--height", side.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "--layer-visibility", "screen" })
                        start.ArgumentList.Add(argument);
                }
                else
                {
                    start.Environment.Remove("GS_OPTIONS");
                    start.Environment.Remove("GS_LIB");
                    start.Environment.Remove("GS_FONTPATH");
                    foreach (var argument in new[] { "-q", "-dSAFER", "-dBATCH", "-dNOPAUSE", "-dNOPROMPT",
                        "-dFirstPage=1", "-dLastPage=1", "-dEPSFitPage", "-dTextAlphaBits=4", "-dGraphicsAlphaBits=4",
                        "-sDEVICE=pngalpha", $"-g{side}x{side}", "-r72", $"-sOutputFile={output}", "-f", input })
                        start.ArgumentList.Add(argument);
                }
                request.ThrowIfCancellationRequested();
                using var child = Process.Start(start);
                if (child is null) return null;
                var stdout = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null, request);
                var stderr = child.StandardError.BaseStream.CopyToAsync(Stream.Null, request);
                try { await child.WaitForExitAsync(request).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    try { child.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (child.HasExited) { }
                    await child.WaitForExitAsync().ConfigureAwait(false);
                    throw;
                }
                finally { await Task.WhenAll(stdout, stderr).ConfigureAwait(false); }
                request.ThrowIfCancellationRequested();
                if (child.ExitCode != 0 || new FileInfo(output) is not { Exists: true, Length: > 0 and <= MaxPayload }) return null;
                using var pixels = await ImageReadGate.EnterPreviewAsync(request).ConfigureAwait(false);
                return ReadNonemptyPng(output, side, request);
            }
            finally
            {
                try { directory.Delete(recursive: true); }
                catch (IOException error) { Trace.WriteLine(error.Message); }
                catch (UnauthorizedAccessException error) { Trace.WriteLine(error.Message); }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception)
        { Trace.WriteLine($"Vector preview unavailable: {error.Message}"); return null; }
    }

    private static unsafe Bitmap? ReadNonemptyPng(string output, int side, CancellationToken token)
    {
        using var raster = File.OpenRead(output);
        using var codec = SKCodec.Create(raster);
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png) return null;
        var info = codec.Info.WithColorType(SKColorType.Bgra8888).WithAlphaType(SKAlphaType.Premul);
        if (info.Width < 1 || info.Height < 1 || info.Width > side || info.Height > side) return null;
        using var budget = ResourceBudget.Shared.Reserve("vector-preview-pixels", (long)info.Width * info.Height * 8);
        using var pixels = new SKBitmap(info);
        if (pixels.GetPixels() == IntPtr.Zero || codec.GetPixels(info, pixels.GetPixels()) != SKCodecResult.Success) return null;
        var first = *(uint*)pixels.GetPixels();
        var blank = first is 0x00000000 or 0xffffffff;
        for (var y = 0; y < info.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = new ReadOnlySpan<uint>((void*)(pixels.GetPixels() + y * pixels.RowBytes), info.Width);
            if (!blank || row.IndexOfAnyExcept(first) >= 0)
                return new Bitmap(Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul,
                    pixels.GetPixels(), new Avalonia.PixelSize(info.Width, info.Height), new Avalonia.Vector(96, 96), pixels.RowBytes);
        }
        return null; // A blank renderer result must not replace a saved preview.
    }

    internal static string? FindExternalRenderer(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var cad = extension is ".dwg" or ".dxf";
        if (!cad && extension is not (".eps" or ".epsi" or ".epsf")) return null;
        // Only invoke an already installed command line renderer. Never launch
        // the document's default application during browsing.
        var name = cad ? "cad-to-image" : "gs";
        if (OperatingSystem.IsWindows()) name = cad ? "cad-to-image.exe" : "gswin64c.exe";
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathFullyQualified);
        if (OperatingSystem.IsMacOS()) paths = paths.Concat(new[] { "/opt/homebrew/bin", "/usr/local/bin", "/opt/local/bin" });
        if (cad) paths = paths.Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools"));
        foreach (var directory in paths)
        {
            var candidate = Path.Combine(directory, name);
            if (File.Exists(candidate)) return candidate;
        }
        if (!cad && OperatingSystem.IsWindows())
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "gs");
            try
            {
                if (Directory.Exists(root))
                    return Directory.EnumerateDirectories(root, "gs*")
                        .Where(directory => Version.TryParse(Path.GetFileName(directory).AsSpan(2), out _))
                        .OrderByDescending(directory => Version.Parse(Path.GetFileName(directory).AsSpan(2)))
                        .Select(directory => Path.Combine(directory, "bin", name)).FirstOrDefault(File.Exists);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Trace.WriteLine(error.Message); }
        }
        return null;
    }
}
