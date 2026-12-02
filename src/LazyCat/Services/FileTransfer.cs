using System.ComponentModel;
using System.Runtime.InteropServices;
using LazyCat.Core;

namespace LazyCat.Services;

public sealed record TransferEntry(string Source, string Destination, bool IsDirectory);
public sealed class TransferReport(IReadOnlyList<TransferEntry> entries, IReadOnlyList<string>? watchedPaths = null)
{
    private readonly Dictionary<string, TransferEntry> roots = entries.ToDictionary(entry => entry.Source, FileOrdering.PathComparer);
    private readonly HashSet<string> copiedRoots = new(FileOrdering.PathComparer);
    private readonly HashSet<string> movedPaths = new(FileOrdering.PathComparer);
    private readonly List<TransferEntry> actualEntries = entries.ToList();
    public IReadOnlyList<TransferEntry> Entries => actualEntries;
    public List<FileChange> Changes { get; } = new();
    public HashSet<string> Completed { get; } = new(FileOrdering.PathComparer);
    public List<string> Errors { get; } = new();
    public bool Cancelled { get; set; }
    public int ErrorCount { get; private set; }
    public TransferEntry? RootFor(string path)
    {
        for (string? parent = path; parent is not null; parent = Path.GetDirectoryName(parent))
            if (roots.TryGetValue(parent, out var root)) return root;
        return null;
    }
    public bool TracksMove(string path) => roots.ContainsKey(path)
        || (watchedPaths?.Any(watched => FileTransfer.Within(watched, path)) ?? false);
    internal void Retarget(string source, string destination)
    {
        var actual = roots[source] with { Destination = destination };
        roots[source] = actual;
        actualEntries[actualEntries.FindIndex(entry => FileOrdering.PathComparer.Equals(entry.Source, source))] = actual;
        for (var i = 0; i < Changes.Count; i++)
            if (Changes[i].IsCopy && FileOrdering.PathComparer.Equals(Changes[i].Before, source))
                Changes[i] = Changes[i] with { After = destination };
    }
    public void Record(FileChange change)
    {
        if (change.IsCopy)
        {
            var root = RootFor(change.Before);
            if (root is null || !copiedRoots.Add(root.Source)) return;
            Changes.Add(new(root.Source, root.Destination, root.IsDirectory, true));
            return;
        }
        if (!TracksMove(change.Before)) return;
        if (!movedPaths.Add(change.Before)) return;
        if (change.IsDirectory) Changes.RemoveAll(existing => !existing.IsCopy && FileTransfer.Within(existing.Before, change.Before));
        Changes.Add(change);
    }
    public void Error(string path, string message)
    { ErrorCount++; if (Errors.Count < 100) Errors.Add($"{path}\n{message}"); }
}

public sealed partial class FileTransfer(bool useNative = true, bool showNativeDialogs = true)
{
    public bool UsesFinder => OperatingSystem.IsMacOS() && useNative && showNativeDialogs;
    public IntPtr OwnerWindow { get; set; }
    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    public static bool Within(string path, string directory) => FileOrdering.PathComparer.Equals(path, directory)
        || path.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // Resolve existing ancestor links too: a destination alias must not bypass
    // self/descendant checks. This does not enumerate any directory's contents.
    internal static string Physical(string path)
    {
        path = Normalize(path);
        var root = Path.GetPathRoot(path)!;
        var result = root;
        foreach (var part in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            result = Path.Combine(result, part);
            if (Directory.Exists(result) && (File.GetAttributes(result) & FileAttributes.ReparsePoint) != 0)
                result = new DirectoryInfo(result).ResolveLinkTarget(true)?.FullName ?? throw new IOException("无法解析目标链接。");
        }
        return Normalize(result);
    }

    public static TransferEntry[] Plan(IEnumerable<ContentLocation> selection, string destination)
    {
        destination = Normalize(destination);
        if (!Directory.Exists(destination))
            throw new DirectoryNotFoundException("目标文件夹不存在。");
        var paths = selection.Select(FileOperations.RequireTarget).Distinct(FileOrdering.PathComparer).ToArray();
        if (paths.Length == 0) throw new ArgumentException("请先选择要处理的项目。");
        var directories = paths.Where(Directory.Exists).ToHashSet(FileOrdering.PathComparer);
        var physicalDestination = Physical(destination);
        var entries = new List<TransferEntry>();
        foreach (var source in paths)
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                throw new NotSupportedException("本轮不复制或移动符号链接／目录联接，请选择实际文件或文件夹。");
            var selectedParent = false;
            for (var parent = Path.GetDirectoryName(source); parent is not null; parent = Path.GetDirectoryName(parent))
                if (directories.Contains(parent)) { selectedParent = true; break; }
            if (selectedParent) continue;
            var target = Path.Combine(destination, Path.GetFileName(source));
            var realSource = Physical(source);
            if (FileOrdering.PathComparer.Equals(Physical(target), realSource))
                throw new IOException("源位置和目标位置相同，请选择其他文件夹。");
            var directory = Directory.Exists(source);
            if (directory && Within(physicalDestination, realSource))
                throw new IOException("不能把文件夹复制或移动到自身或其子文件夹。");
            entries.Add(new(source, target, directory));
        }
        return entries.ToArray();
    }

    private static void CreateNewFolder(string path)
    {
        // Exclusive creation prevents an existing folder from being mistaken for
        // this operation's new folder when another process creates the same name.
        if (OperatingSystem.IsWindows())
        {
            if (!CreateDirectory(path, IntPtr.Zero)) throw new IOException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
        }
        else if (Mkdir(path, 0x1ED) != 0) throw new IOException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
    }
    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateDirectory(string path, IntPtr security);
    [DllImport("libc", EntryPoint = "mkdir", SetLastError = true)]
    private static extern int Mkdir([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    public async Task<TransferReport> RunAsync(IReadOnlyList<ContentLocation> selection, string destination, bool move,
        CancellationToken token, IReadOnlyList<string>? watchedPaths = null)
    {
        return await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            var entries = Plan(selection, destination);
            token.ThrowIfCancellationRequested();
            if (UsesFinder && OperatingSystem.IsMacOS())
                return MacFinderTransfer.Run(entries, move, watchedPaths, token);
            if (OperatingSystem.IsWindows() && useNative)
            {
                var nativeReport = await PlatformTrashService.Windows.Run(() =>
                {
                    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                    return PlatformTrashService.Windows.Transfer(entries, move, showNativeDialogs, OwnerWindow, watchedPaths ?? [], token);
                }, token);
                return nativeReport;
            }
            var report = new TransferReport(entries, watchedPaths);
            foreach (var entry in entries)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (!OperatingSystem.IsMacOS() && (File.Exists(entry.Destination) || Directory.Exists(entry.Destination)))
                        throw new IOException("目标名称已存在，未覆盖已有内容。");
                    var actual = await Portable(entry.Source, entry.Destination, move, report, token, allowSuffix: OperatingSystem.IsMacOS());
                    report.Completed.Add(entry.Source);
                    report.Record(new(entry.Source, actual, entry.IsDirectory, !move));
                }
                catch (OperationCanceledException) { report.Cancelled = true; break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                { report.Error(entry.Source, ex.Message); }
            }
            return report;
        }, token);
    }

    private static async Task<string> Portable(string source, string destination, bool move, TransferReport report,
        CancellationToken token, bool allowSuffix = false)
    {
        token.ThrowIfCancellationRequested();
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) throw new NotSupportedException("不遍历符号链接／目录联接。");
        var directory = Directory.Exists(source);
        var candidates = allowSuffix ? MacDuplicateDestinations(destination, directory, token) : Enumerable.Repeat(destination, 1);
        foreach (var target in candidates)
        {
            destination = target;
            token.ThrowIfCancellationRequested();
            if (allowSuffix && TargetExists(destination)) continue;
            if (move && OperatingSystem.IsMacOS())
            {
                var error = MacMoveExclusive(source, destination);
                if (error == 0)
                {
                    if (allowSuffix) report.Retarget(source, destination);
                    report.Record(new(source, destination, directory)); return destination;
                }
                if (allowSuffix && TargetExists(destination)) continue;
                // Cross-volume or unsupported exclusive rename falls back to verified streaming.
                if (error is not (18 or 45 or 102)) throw new IOException(new Win32Exception(error).Message);
            }
            if (directory)
            {
                if (move && !OperatingSystem.IsMacOS())
                {
                    try { Directory.Move(source, destination); report.Record(new(source, destination, true)); return destination; }
                    catch (IOException) when (!Directory.Exists(destination) && !File.Exists(destination)) { }
                }
                try { CreateNewFolder(destination); }
                catch (IOException) when (allowSuffix && TargetExists(destination)) { continue; }
                if (allowSuffix) report.Retarget(source, destination);
                report.Record(new(source, destination, true, true));
                foreach (var child in Directory.EnumerateFileSystemEntries(source))
                    await Portable(child, Path.Combine(destination, Path.GetFileName(child)), move, report, token);
                if (move) { Directory.Delete(source); report.Record(new(source, destination, true)); }
                return destination;
            }
            if (move && !OperatingSystem.IsMacOS())
            {
                try { File.Move(source, destination); report.Record(new(source, destination, false)); return destination; }
                catch (IOException) when (!File.Exists(destination) && !Directory.Exists(destination)) { }
            }
            var stamp = File.GetLastWriteTimeUtc(source);
            var length = new FileInfo(source).Length;
            var created = false;
            try
            {
                await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                FileStream output;
                try { output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true); }
                catch (IOException) when (allowSuffix && TargetExists(destination)) { continue; }
                created = true;
                if (allowSuffix) report.Retarget(source, destination);
                await using (output)
                {
                    await input.CopyToAsync(output, 65536, token);
                    await output.FlushAsync(token);
                    if (input.Length != length || output.Length != length || File.GetLastWriteTimeUtc(source) != stamp)
                        throw new IOException("传输期间源文件发生变化，保留源文件。");
                }
            }
            catch { if (created) File.Delete(destination); throw; }
            File.SetLastWriteTimeUtc(destination, stamp);
            report.Record(new(source, destination, false, true));
            if (move) { token.ThrowIfCancellationRequested(); File.Delete(source); report.Record(new(source, destination, false)); }
            return destination;
        }
        throw new IOException("无法分配目标名称。");
    }
}
