using LazyCat.Core;

namespace LazyCat.Services;

public interface ITrashService
{
    Task RecycleAsync(string path, CancellationToken token);
}
public sealed record FileChange(string Before, string? After, bool IsDirectory, bool IsCopy = false);

// Single-item operations do not retain history or file contents.
public sealed class FileOperations(ITrashService? trashService = null, bool nativeRenameErrorDialogs = true)
{
    public IntPtr OwnerWindow
    {
        get => ownerWindow;
        set { ownerWindow = value; if (trash is PlatformTrashService platform) platform.OwnerWindow = value; }
    }
    private IntPtr ownerWindow;
    private readonly ITrashService trash = trashService ?? new PlatformTrashService();
    private readonly SemaphoreSlim slot = new(1);
    public static string RequireTarget(ContentLocation location)
    {
        if (!location.IsLocal) throw new NotSupportedException("压缩包内条目为只读，不能重命名或删除。");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location.FilePath));
        if (FileOrdering.PathComparer.Equals(path, Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path)!)))
            throw new NotSupportedException("不能重命名或删除磁盘根目录。");
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("目标已不存在，请刷新。", path);
        return path;
    }
    public static string RenameDestination(string path, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0
            || name.Any(char.IsControl) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("名称不能为空，不能包含路径分隔符或无效字符。");
        return Path.Combine(Path.GetDirectoryName(path)!, name);
    }
    private static void Move(string source, string destination, bool directory)
    {
        if (File.Exists(destination) || Directory.Exists(destination))
        {
            // A case-insensitive Mac volume resolves the new spelling to the source.
            // On case-sensitive volumes, an exact destination entry is a real collision.
            var caseOnlyRename = StringComparer.OrdinalIgnoreCase.Equals(source, destination)
                && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                    && !Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(destination)!)
                        .Any(entry => StringComparer.Ordinal.Equals(entry, destination)));
            if (!caseOnlyRename)
                throw new IOException("目标名称已存在，请使用其他名称；不会覆盖已有内容。");
        }
        if (directory) Directory.Move(source, destination); else File.Move(source, destination);
    }
    private Task<string> RenamePathAsync(string source, string destination, bool directory, CancellationToken token)
    {
        if (OperatingSystem.IsWindows()) return PlatformTrashService.Windows.Run(() =>
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            return PlatformTrashService.Windows.Rename(source, Path.GetFileName(destination), true, nativeRenameErrorDialogs, OwnerWindow);
        }, token);
        return Task.Run(() => { token.ThrowIfCancellationRequested(); Move(source, destination, directory); return destination; }, token);
    }
    public async Task<FileChange> RenameAsync(ContentLocation location, string name, CancellationToken token)
    {
        await slot.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(async () =>
            {
                token.ThrowIfCancellationRequested();
                var path = RequireTarget(location); var destination = RenameDestination(path, name);
                var directory = Directory.Exists(path);
                if (StringComparer.Ordinal.Equals(path, destination)) return new FileChange(path, path, directory);
                destination = await RenamePathAsync(path, destination, directory, token).ConfigureAwait(false);

                return new FileChange(path, destination, directory);
            }, token).ConfigureAwait(false);
        }
        finally { slot.Release(); }
    }
    public async Task<FileChange> RecycleAsync(ContentLocation location, CancellationToken token)
    {
        await slot.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var path = RequireTarget(location); var directory = Directory.Exists(path);
            await trash.RecycleAsync(path, token).ConfigureAwait(false);
            return new(path, null, directory);
        }
        finally { slot.Release(); }
    }
}
