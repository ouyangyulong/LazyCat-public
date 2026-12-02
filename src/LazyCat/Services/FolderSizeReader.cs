using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using LazyCat.Core;

namespace LazyCat.Services;

internal static class FolderSizeReader
{
    private const string Incomplete = "统计未完成";

    // The operating system supplies the aggregate. On macOS the system script
    // disables File Provider materialization before asking Standard Additions.
    private const string MacScript = """
        function run(args) {
            ObjC.import("Foundation");
            ObjC.bindFunction("setiopolicy_np", ["int", ["int", "int", "int"]]);
            // MATERIALIZE_DATALESS_FILES, SCOPE_PROCESS, OFF
            if ($.setiopolicy_np(3, 0, 1) !== 0) throw Error("Cannot disable materialization");
            var app = Application.currentApplication();
            app.includeStandardAdditions = true;
            return app.infoFor(Path(args[0]), {size: true}).size;
        }
        """;

    private const string WindowsCommand = """
        $ErrorActionPreference = 'Stop'
        $fileSystem = New-Object -ComObject Scripting.FileSystemObject
        $size = $fileSystem.GetFolder($env:LAZYCAT_FOLDER_SIZE_PATH).Size
        [Console]::Write($size.ToString([Globalization.CultureInfo]::InvariantCulture))
        """;

    internal static async Task<string?> ReadAsync(string path, CancellationToken token)
    {
        // Wait for the selection to settle before requesting a system calculation.
        await Task.Delay(350, token).ConfigureAwait(false);
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(
            ContentWorkLane.Directory, token, ContentWorkPriority.Background).ConfigureAwait(false);
        return await Read(path, token).ConfigureAwait(false);
    }

    internal static async Task<string?> Read(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var folder = new DirectoryInfo(path);
            path = Path.TrimEndingDirectorySeparator(folder.FullName);
            if (FileOrdering.PathComparer.Equals(path, Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path)!))
                || DriveInfo.GetDrives().Any(drive => FileOrdering.PathComparer.Equals(
                    path, Path.TrimEndingDirectorySeparator(drive.RootDirectory.FullName)))) return null;
            if (!folder.Exists) return null;

            var availability = FileAvailability.Read(path);
            if (availability.Managed || availability.Residence == FileResidence.Cloud
                || OperatingSystem.IsWindows() && !WindowsVolumes.CanReadInBackground(path)) return Incomplete;
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            if (!availability.CanPreview) return Incomplete;

            var start = new ProcessStartInfo
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            if (OperatingSystem.IsMacOS())
            {
                start.FileName = "/usr/bin/osascript";
                foreach (var argument in new[] { "-l", "JavaScript", "-e", MacScript, "--", path })
                    start.ArgumentList.Add(argument);
            }
            else if (OperatingSystem.IsWindows())
            {
                start.FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", WindowsCommand })
                    start.ArgumentList.Add(argument);
                start.Environment["LAZYCAT_FOLDER_SIZE_PATH"] = path;
            }
            else return null;

            var size = await ReadSystemSizeAsync(start, token).ConfigureAwait(false);
            return size is { } bytes ? FilePropertyReader.FormatBytes(bytes) : Incomplete;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or Win32Exception)
        { return Incomplete; }
    }

    private static async Task<long?> ReadSystemSizeAsync(ProcessStartInfo start, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start);
        if (process is null) return null;
        var output = process.StandardOutput.ReadToEndAsync(token);
        var diagnostic = process.StandardError.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            await Task.WhenAll(output, diagnostic).WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // The macOS scripting bridge represents sizes as JavaScript numbers.
            const long maxExactSize = 9_007_199_254_740_991;
            return process.ExitCode == 0 && decimal.TryParse((await output.ConfigureAwait(false)).Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= maxExactSize
                && decimal.Truncate(value) == value ? (long)value : null;
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { /* The process exited before cancellation. */ }
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
                catch (TimeoutException) { Trace.WriteLine("Folder size system process did not exit after cancellation."); }
            }
        }
    }
}
