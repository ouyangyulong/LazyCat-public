using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LazyCat.Core;

namespace LazyCat.Services;

internal static class ArchiveMemberDeletion
{
    internal sealed class SharingConflictException(string message, Exception inner) : IOException(message, inner);
    internal enum Stage { WaitingForReads, Preparing, Rewriting, Verifying, Replacing, Refreshing }
    internal readonly record struct Progress(Stage Stage, int? Percent = null);
    private delegate Task Rewrite(FileStream source, FileStream staged, IReadOnlyDictionary<string, bool> members,
        CancellationToken token, Action<Progress>? report);

    internal readonly record struct Revision(SourceVersion Stamp, LocalPreviewRevision? Local)
    {
        // Windows preview evidence must not change the existing mutation checks.
        public static Revision Capture(string path) => new(SourceVersion.Capture(path),
            OperatingSystem.IsWindows() ? null : LocalPreviewRevision.Capture(path));
    }

    public static bool Supports(string path) => FileFormats.IsReadableArchive(path);

    public static async Task DeleteAsync(string path, Revision expected, IReadOnlyDictionary<string, bool> members,
        CancellationToken token, IProgress<Progress>? progress = null)
    {
        if (!Supports(path) || members.Count == 0 || !expected.Stamp.Exists)
            throw new NotSupportedException("当前压缩包不支持删除文件。");
        Rewrite rewrite = FileFormats.IsZip(path) ? ZipMemberDeletion.Rewrite
            : FileFormats.IsTar(path) ? TarMemberDeletion.Rewrite
            : FileFormats.IsSevenZip(path) ? SevenZipMemberDeletion.Rewrite : RarMemberDeletion.Rewrite;
        var info = new FileInfo(path);
        if (info.LinkTarget is not null || info.IsReadOnly)
            throw new NotSupportedException("无法修改只读压缩包或压缩包链接。");

        var previous = new Progress(Stage.WaitingForReads);
        void Report(Progress update)
        {
            if (update == previous) return;
            previous = update;
            progress?.Report(update);
        }

        Report(new(Stage.Preparing));
        using var admission = await ArchiveReadGate.EnterAsync(token, foreground: true).ConfigureAwait(false);
        var temporary = Path.Combine(info.DirectoryName!, $".book-{Guid.NewGuid():N}.archive.tmp");
        var temporaryCreated = false;
        try
        {
            byte[]? digest;
            LocalPreviewRevision? windowsRevision;
            using (var source = await RetrySharingViolationAsync(
                () => Task.FromResult(File.OpenRead(path)), "读取原压缩包时文件仍被占用。", path, null, token).ConfigureAwait(false))
            {
                CheckRevision();
                windowsRevision = OperatingSystem.IsWindows() ? LocalPreviewRevision.Capture(path) : null;
                digest = expected.Local is null
                    ? await SHA256.HashDataAsync(source, token).ConfigureAwait(false) : null;
                source.Position = 0;
                var stagingOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None };
                if (!OperatingSystem.IsWindows()) stagingOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using var staged = new FileStream(temporary, stagingOptions);
                temporaryCreated = true;
                await rewrite(source, staged, members, token, progress is null ? null : Report).ConfigureAwait(false);
                if (digest is not null)
                {
                    source.Position = 0;
                    var currentDigest = await SHA256.HashDataAsync(source, token).ConfigureAwait(false);
                    if (!digest.AsSpan().SequenceEqual(currentDigest)) throw SelectionChanged();
                }
                PreserveMetadata(source, staged);
                staged.Flush(flushToDisk: true);
            }
            // Windows needs all handles that deny deletion closed for replacement.
            Report(new(Stage.Replacing));
            var retrying = false;
            await RetrySharingViolationAsync(async () =>
            {
                CheckRevision();
                if (retrying && !File.Exists(temporary)) throw SelectionChanged();
                var currentRevision = windowsRevision is null ? null : LocalPreviewRevision.Capture(path);
                if (currentRevision is not null && currentRevision != windowsRevision) throw SelectionChanged();
                if (retrying && currentRevision is null)
                {
                    using var source = File.OpenRead(path);
                    var currentDigest = await SHA256.HashDataAsync(source, token).ConfigureAwait(false);
                    if (!digest.AsSpan().SequenceEqual(currentDigest)) throw SelectionChanged();
                    CheckRevision();
                }
                retrying = true;
                File.Replace(temporary, path, destinationBackupFileName: null);
                return true;
            }, "替换原压缩包时文件仍被占用。", path, temporary, token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            try
            {
                if (temporaryCreated) File.Delete(temporary);
            }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
                if (error is SharingConflictException)
                    throw new SharingConflictException($"{error.Message}\n\n无法清理临时文件 {temporary}。", new AggregateException(error, cleanupError));
                throw new IOException($"无法清理临时文件 {temporary}。{error.Message}",
                    new AggregateException(error, cleanupError));
            }
            if (error is ICSharpCode.SharpZipLib.Zip.ZipException or SharpCompress.Common.SharpCompressException)
                throw new IOException("无法安全更新此压缩包。", error);
            if (error is InvalidDataException) throw new IOException(error.Message, error);
            throw;
        }

        void CheckRevision()
        {
            token.ThrowIfCancellationRequested();
            if (Revision.Capture(path) != expected) throw SelectionChanged();
        }
    }

    private static async Task<T> RetrySharingViolationAsync<T>(Func<Task<T>> attempt, string message, string path,
        string? temporary, CancellationToken token)
    {
        for (var retries = 0; ; retries++)
        {
            token.ThrowIfCancellationRequested();
            try { return await attempt().ConfigureAwait(false); }
            catch (IOException error) when (OperatingSystem.IsWindows()
                && error.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021))
            {
                if (retries == 8)
                {
                    var users = await WindowsArchiveFileUsers.FindAsync(path, temporary, token).ConfigureAwait(false);
                    throw new SharingConflictException(SharingConflictMessage(message, users), error);
                }
                await Task.Delay(200, token).ConfigureAwait(false);
            }
        }
    }

    private static string SharingConflictMessage(string stage, WindowsArchiveFileUsers.User[] users)
    {
        if (users.Length == 0) return stage + "暂未识别到正在使用文件的程序，请关闭相关程序并重试";
        if (users.Length == 1) return $"操作无法完成，因为文件已经在{users[0].Name}中打开。请关闭该程序并重试";
        const int visibleCount = 5;
        var names = users.Take(visibleCount).Select(user => $"{user.Name}（PID {user.ProcessId}）");
        var remaining = users.Length > visibleCount ? $"\n另有 {users.Length - visibleCount} 个进程" : "";
        return $"操作无法完成，因为文件已经在以下程序中打开。请关闭正在使用文件的程序并重试\n\n{string.Join("\n", names)}{remaining}";
    }

    // Archive indexes synthesize folders from member paths. Match the physical
    // directory record when present and also cover implicit folders and hidden descendants.
    internal static HashSet<T> ResolveSelection<T>(IEnumerable<T> entries, Func<T, string?> pathOf,
        Func<T, bool> isDirectory, IReadOnlyDictionary<string, bool> selected, CancellationToken token)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var removed = new HashSet<T>();
        var hasFolders = selected.Values.Contains(true);
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (pathOf(entry) is not { } path) continue;
            if (selected.TryGetValue(path, out var directory) && directory == isDirectory(entry))
            {
                if (!found.Add(path) && !directory) throw SelectionChanged();
                removed.Add(entry);
            }
            if (!hasFolders) continue;
            for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
            {
                var parent = path[..slash];
                if (!selected.TryGetValue(parent, out var parentIsDirectory) || !parentIsDirectory) continue;
                found.Add(parent);
                removed.Add(entry);
            }
        }
        if (found.Count != selected.Count) throw SelectionChanged();
        return removed;
    }

    internal static void CopyRange(Stream source, Stream staged, long start, long length, byte[] buffer, CancellationToken token,
        Action<long>? copiedThrough = null)
    {
        source.Position = start;
        while (length > 0)
        {
            token.ThrowIfCancellationRequested();
            var chunk = buffer.AsSpan(0, (int)Math.Min(length, buffer.Length));
            source.ReadExactly(chunk);
            staged.Write(chunk);
            length -= chunk.Length;
            if (copiedThrough is not null)
            {
                start += chunk.Length;
                copiedThrough(start);
            }
        }
    }

    internal static int Percent(long completed, long total) =>
        total <= 0 ? 100 : (int)Math.Clamp(100d * completed / total, 0, 100);

    internal static IOException SelectionChanged() => new("压缩包已变化，请重新打开后再删除。");

    private static void PreserveMetadata(FileStream source, FileStream staged)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(staged.SafeFileHandle, File.GetUnixFileMode(source.SafeFileHandle));
        const uint copyAclAndExtendedAttributes = (1 << 0) | (1 << 2);
        if (OperatingSystem.IsMacOS() && fcopyfile(source.SafeFileHandle.DangerousGetHandle().ToInt32(),
            staged.SafeFileHandle.DangerousGetHandle().ToInt32(), IntPtr.Zero, copyAclAndExtendedAttributes) != 0)
            throw new IOException("无法保留压缩包权限或扩展属性。", new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)]
    private static extern int fcopyfile(int source, int destination, IntPtr state, uint flags);
}
