using System.Runtime.InteropServices;

namespace LazyCat.Services;

public sealed partial class FileTransfer
{
    private static bool TargetExists(string path) => File.Exists(path) || Directory.Exists(path)
        || new FileInfo(path).LinkTarget is not null;

    private static IEnumerable<string> MacDuplicateDestinations(string path, bool directory, CancellationToken token)
    {
        yield return path;
        var name = Path.GetFileName(path);
        var extension = directory || name.StartsWith('.') && name.LastIndexOf('.') == 0 ? "" : Path.GetExtension(path);
        var stem = path[..^extension.Length];
        for (long number = 1; ; number++)
        {
            token.ThrowIfCancellationRequested();
            yield return stem + "_副本" + (number == 1 ? "" : number.ToString(System.Globalization.CultureInfo.InvariantCulture)) + extension;
        }
    }

    // Darwin RENAME_EXCL refuses an existing target atomically, including directory targets.
    // A preflight Exists check plus ordinary rename could overwrite a concurrently-created item.
    private static int MacMoveExclusive(string source, string destination) =>
        RenameExclusive(source, destination, 0x00000004) == 0 ? 0 : Marshal.GetLastPInvokeError();
    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "renamex_np", SetLastError = true)]
    private static extern int RenameExclusive([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string destination, uint flags);
}
