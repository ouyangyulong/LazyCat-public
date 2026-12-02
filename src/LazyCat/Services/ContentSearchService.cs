using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LazyCat.Core;

namespace LazyCat.Services;

public sealed record SearchResult(IReadOnlyList<ContentItem> Items, int SkippedDirectories, bool Truncated, bool UsedSystemIndex);
public interface IContentSearchService
{
    Task<SearchResult> SearchAsync(ContentLocation root, string text, CancellationToken token, IProgress<int>? progress = null);
}

public sealed class ContentSearchService : IContentSearchService
{
    public const int ResultLimit = 10000;
    public async Task<SearchResult> SearchAsync(ContentLocation root, string text, CancellationToken token, IProgress<int>? progress = null)
    {
        using var admission=await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Directory,token,ContentWorkPriority.Visible);
        token.ThrowIfCancellationRequested();
        if (!root.IsLocal) throw new NotSupportedException("目前只能搜索本地文件夹。");
        MacFileSystem.RequireBrowsableDirectory(root.FilePath);
        text = text.Trim();
        if (text.Length == 0) return new(Array.Empty<ContentItem>(), 0, false, false);
        // Validate the root before an index lookup: stale index entries must not
        // hide a deleted directory or bypass an access failure.
        await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            using var probe = new DirectoryInfo(root.FilePath).EnumerateFileSystemInfos().GetEnumerator();
            _ = probe.MoveNext();
        }, token);
        IReadOnlyList<string> indexed = Array.Empty<string>();
        var usedIndex = false;
        try
        {
            if (OperatingSystem.IsWindows()) indexed = await Task.Run(() =>
                OperatingSystem.IsWindows() ? WindowsIndex(root.FilePath, text, token) : Array.Empty<string>(), token);
            else if (OperatingSystem.IsMacOS()) indexed = await Spotlight(root.FilePath, text, token);
            usedIndex = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is COMException or IOException or InvalidOperationException or NotSupportedException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException or System.Security.SecurityException) { }
        return await Task.Run(() => Scan(root.FilePath, text, indexed, usedIndex, token, progress), token);
    }

    private static SearchResult Scan(string root, string text, IReadOnlyList<string> indexed, bool usedIndex,
        CancellationToken token, IProgress<int>? progress)
    {
        var found = new Dictionary<string, ContentItem>(FileOrdering.PathComparer);
        var skipped = 0;
        var checkedCount = 0;
        var allowedAncestors = new Dictionary<string, bool>(FileOrdering.PathComparer);
        bool Add(FileSystemInfo info)
        {
            token.ThrowIfCancellationRequested();
            // The recursive completeness pass still visits directories, but need not
            // re-read metadata or allocate another item for a validated index hit.
            if (found.ContainsKey(info.FullName)) return false;
            if (!FileOrdering.IsVisible(info)) return false;
            var rawMatch = info.Name.Contains(text, StringComparison.OrdinalIgnoreCase);
            var alias = !rawMatch && info is DirectoryInfo directory
                ? WindowsShellFileInfo.ReadFolderDisplayName(directory) : null;
            if (!rawMatch && alias?.Contains(text, StringComparison.OrdinalIgnoreCase) != true) return false;
            info.Refresh();
            if (!info.Exists) return false;
            found[info.FullName] = LocalContentSource.Describe(info, alias);
            return found.Count >= ResultLimit;
        }
        foreach (var path in indexed)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var full = Path.GetFullPath(path);
                var relative = Path.GetRelativePath(root, full);
                if (relative == "." || Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar)) continue;
                var parent = Path.GetDirectoryName(full);
                var allowed = true;
                var examined = new List<string>();
                while (parent is not null && !FileOrdering.PathComparer.Equals(parent, Path.TrimEndingDirectorySeparator(root)))
                {
                    token.ThrowIfCancellationRequested();
                    if (allowedAncestors.TryGetValue(parent, out allowed)) break;
                    allowed = true;
                    examined.Add(parent);
                    var ancestor = new DirectoryInfo(parent);
                    if (!FileOrdering.IsVisible(ancestor) || (ancestor.Attributes & FileAttributes.ReparsePoint) != 0
                        || MacFileSystem.IsPackage(ancestor.FullName)) { allowed = false; break; }
                    parent = Path.GetDirectoryName(parent);
                }
                foreach (var ancestor in examined)
                    if (allowedAncestors.Count < ResultLimit) allowedAncestors[ancestor] = allowed;
                if (!allowed) continue;
                if (Add(Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full)))
                    return new(found.Values.ToArray(), skipped, true, usedIndex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var info in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (++checkedCount % 128 == 0) progress?.Report(checkedCount);
                    try
                    {
                        if (!FileOrdering.IsVisible(info)) continue;
                        if (Add(info)) return new(found.Values.ToArray(), skipped, true, usedIndex);
                        // Avoid junction/symlink cycles and traversing outside the selected scope.
                        if (info is DirectoryInfo && (info.Attributes & FileAttributes.ReparsePoint) == 0
                            && !MacFileSystem.IsPackage(info.FullName)) pending.Push(info.FullName);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (FileOrdering.PathComparer.Equals(directory, root)) throw;
                skipped++;
            }
        }
        progress?.Report(checkedCount);
        return new(found.Values.ToArray(), skipped, false, usedIndex);
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> WindowsIndex(string root, string text, CancellationToken token)
    {
        object? connection = null, recordset = null, fields = null;
        try
        {
            var type = Type.GetTypeFromProgID("ADODB.Connection") ?? throw new NotSupportedException("Windows Search provider is unavailable.");
            connection = Activator.CreateInstance(type) ?? throw new NotSupportedException("Windows Search provider is unavailable.");
            dynamic conn = connection;
            conn.ConnectionTimeout = 2;
            conn.CommandTimeout = 5;
            conn.Open("Provider=Search.CollatorDSO.1;Extended Properties='Application=Windows';");
            token.ThrowIfCancellationRequested();
            var scope = ("file:" + Path.GetFullPath(root).Replace('\\', '/')).Replace("'", "''");
            var pattern = string.Concat(text.Select(ch => ch switch { '%' => "[%]", '_' => "[_]", '[' => "[[]", '\'' => "''", _ => ch.ToString() }));
            var sql = $"SELECT TOP {ResultLimit} System.ItemPathDisplay FROM SystemIndex WHERE SCOPE='{scope}' AND System.FileName LIKE '%{pattern}%'";
            recordset = conn.Execute(sql);
            dynamic records = recordset;
            fields = records.Fields;
            dynamic values = fields;
            var results = new List<string>();
            while (!(bool)records.EOF)
            {
                token.ThrowIfCancellationRequested();
                object? field = null;
                try
                {
                    field = values.Item(0);
                    if (((dynamic)field).Value is string path) results.Add(path);
                }
                finally { Release(field); }
                records.MoveNext();
            }
            return results;
        }
        finally
        {
            Release(fields);
            try { if (recordset is not null) ((dynamic)recordset).Close(); } catch (COMException) { }
            Release(recordset);
            try { if (connection is not null) ((dynamic)connection).Close(); } catch (COMException) { }
            Release(connection);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void Release(object? value)
    { if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }

    private static async Task<IReadOnlyList<string>> Spotlight(string root, string text, CancellationToken token)
    {
        var start = new ProcessStartInfo("/usr/bin/mdfind") { UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true };
        foreach (var arg in new[] { "-0", "-onlyin", root, "-name", text }) start.ArgumentList.Add(arg);
        return await MacSpotlightQuery.RunAsync(start, ResultLimit, TimeSpan.FromSeconds(5), token);
    }
}
