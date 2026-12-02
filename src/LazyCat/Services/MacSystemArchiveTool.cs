using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Runtime.InteropServices;
using LazyCat.Core;
using SharpCompress.Archives.Rar;

namespace LazyCat.Services;

public sealed record ExtractionCollision(string SourceName, string Destination, bool IsDirectory, bool CanReplace);

// Decompression and archive writes belong to Apple's bsdtar/libarchive, not LazyCat's reading codecs.
// A request-private staging tree prevents native failures from publishing unverified/partial files.
public sealed class MacSystemArchiveTool(
    Func<ExtractionCollision, CancellationToken, Task<ExtractionConflict?>>? resolveCollision = null) : IArchiveExtractionTool
{
    private const string Executable = "/usr/bin/tar";
    private sealed record Stamp(string Path, long Length, DateTime Modified, uint Device, ulong FileId);
    private static readonly object cacheLock = new();
    private static readonly Dictionary<Stamp, bool> capabilities = new();
    private static readonly SemaphoreSlim probeGate = new(1);
    private static readonly ConcurrentDictionary<string, byte> stagingTrees = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<int, Process> processes = new();
    private static readonly ConcurrentDictionary<string, byte> manifests = new(StringComparer.Ordinal);
    static MacSystemArchiveTool()
    {
        if (OperatingSystem.IsMacOS()) AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (var process in processes.Values)
                try { if (!process.HasExited) { process.Kill(true); process.WaitForExit(2000); } }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            foreach (var staging in stagingTrees.Keys) RemoveStaging(staging);
            foreach (var manifest in manifests.Keys)
                try { File.Delete(manifest); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        };
    }
    public static bool IsAvailable => OperatingSystem.IsMacOS() && File.Exists(Executable);
    public string Name => "macOS 系统工具";

    private static Stamp Capture(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var file = new FileInfo(fullPath); file.Refresh();
        if (file.LinkTarget is not null)
            file = file.ResolveLinkTarget(true) as FileInfo ?? throw new IOException("无法定位压缩包的实际文件。");
        file.Refresh();
        var identity = Identity(fullPath);
        return new(fullPath, file.Length, file.LastWriteTimeUtc, identity.Device, identity.FileId);
    }

    public Task<bool> CanExtractAsync(string archive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsAvailable || !FileFormats.IsReadableArchive(archive)) return Task.FromResult(false);
        if (MacFileSystem.IsDataLess(archive)) return Task.FromResult(false);
        Stamp stamp;
        try { stamp = Capture(archive); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return Task.FromResult(false); }
        lock (cacheLock) if (capabilities.TryGetValue(stamp, out var known)) return Task.FromResult(known);
        return ProbeAsync(stamp, token);
    }

    private static async Task<bool> ProbeAsync(Stamp stamp, CancellationToken token)
    {
        await probeGate.WaitAsync(token);
        try
        {
            lock (cacheLock) if (capabilities.TryGetValue(stamp, out var known)) return known;
            return await ProbeOneAsync(stamp, token);
        }
        finally { probeGate.Release(); }
    }

    private static async Task<bool> ProbeOneAsync(Stamp stamp, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        var supported = false;
        var cacheResult = true;
        try
        {
            var metadata = await Task.Run(() => CheckMetadata(stamp.Path, limit.Token), limit.Token);
            if (metadata.Supported)
            {
                if (FileFormats.IsTar(stamp.Path))
                    await TarContentSource.ExtractionEntriesAsync(ZipContentSource.Root(stamp.Path), limit.Token, allowLegacyGnuTimes: true);
                supported = (await RunAsync(["-tf", stamp.Path, .. ZipEncodingArguments(metadata.CodePage)],
                    limit.Token, 16 * 1024 * 1024)).ExitCode == 0;
            }
        }
        catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); cacheResult = false; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or NotSupportedException or ArgumentException or InvalidOperationException
            or SharpCompress.Common.SharpCompressException or System.Security.Cryptography.CryptographicException
            or System.ComponentModel.Win32Exception) { cacheResult = false; }
        token.ThrowIfCancellationRequested();
        if (!cacheResult) return false;
        if (Capture(stamp.Path) != stamp) return false;
        lock (cacheLock)
        {
            if (capabilities.Count >= 64) capabilities.Remove(capabilities.Keys.First());
            capabilities[stamp] = supported;
        }
        return supported;
    }

    private static (bool Supported, int? CodePage) CheckMetadata(string archive, CancellationToken token)
    {
        using var input = File.OpenRead(archive);
        if (FileFormats.IsTar(archive)) return (true, null);
        if (FileFormats.IsZip(archive))
        {
            // Supply the same decoded-name code page to bsdtar; its locale default may differ from LazyCat.
            var codePage = ZipNames.Read(input, token).ToolCodePage;
            input.Position = 0;
            using var zip = new ZipArchive(input, ZipArchiveMode.Read, true);
            if (zip.Entries.Count > ZipContentSource.MaxEntries) return (false, codePage);
            foreach (var entry in zip.Entries) { token.ThrowIfCancellationRequested(); if (entry.IsEncrypted) return (false, codePage); }
            return (true, codePage);
        }
        using var decoded = RarSevenZipContentSource.Open(input, archive, null);
        if (decoded is RarArchive { MinVersion: < 5 } && decoded.IsSolid) return (false, null);
        var count = 0;
        foreach (var entry in decoded.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (++count > ZipContentSource.MaxEntries || entry.IsEncrypted || entry.IsSplitAfter
                || !entry.IsComplete || entry.VolumeIndexFirst != entry.VolumeIndexLast) return (false, null);
        }
        return (true, null);
    }

    private static string[] ZipEncodingArguments(int? codePage) => codePage is null ? []
        : ["--options", "zip:hdrcharset=" + (codePage == 65001 ? "UTF-8" : "CP" + codePage)];

    public async Task ExtractAsync(string archive, string destination, IReadOnlyList<string> entries,
        ExtractionConflict conflict, CancellationToken token)
    {
        if (entries.Count == 0) throw new InvalidOperationException("没有可提取的所选内容。");
        var requested = entries.Select(Canonical).ToHashSet(StringComparer.Ordinal);
        if (requested.Count != entries.Count) throw new NotSupportedException("所选内容不能唯一定位。");
        if (!await CanExtractAsync(archive, token)) throw new NotSupportedException("系统工具不能可靠提取此压缩包。");
        var stamp = Capture(archive);
        var codePage = FileFormats.IsZip(archive)
            ? await Task.Run(() => ZipNames.Read(archive, token).ToolCodePage, token) : null;
        destination = Path.GetFullPath(destination);
        ZipExtraction.RequireNoLinks(destination);
        foreach (var name in requested)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, name.Replace('/', Path.DirectorySeparatorChar));
            ZipExtraction.RequireNoLinks(target);
            RejectSourceTarget(target, stamp);
        }
        Directory.CreateDirectory(destination);
        var staging = Path.Combine(destination, ".LazyCat-extract-" + Guid.NewGuid().ToString("N"));
        var manifest = Path.Combine(Path.GetTempPath(), "LazyCat-extract-" + Guid.NewGuid().ToString("N") + ".txt");
        Directory.CreateDirectory(staging);
        stagingTrees[staging] = 0;
        manifests[manifest] = 0;
        try
        {
            if (OperatingSystem.IsMacOS()) File.SetUnixFileMode(staging, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            // -n disables implicit directory descent. --null prevents -C/list-file option injection.
            // Escape shell-style archive patterns; ArgumentList alone does not disable bsdtar's globbing.
            await File.WriteAllTextAsync(manifest, string.Join('\0', entries.Select(EscapePattern)) + '\0', new UTF8Encoding(false), token);
            var result = await RunAsync(["-xf", archive, "-n", "--null", "-T", manifest, "-C", staging,
                "--no-same-owner", "--no-same-permissions", "--no-acls", "--no-xattrs", "--no-mac-metadata",
                "--safe-writes", "--keep-old-files", .. ZipEncodingArguments(codePage)], token, 65536);
            if (result.ExitCode != 0) throw new IOException($"系统工具未完成提取（返回码 {result.ExitCode}），未发布本次临时结果。\n{result.Error}");
            if (Capture(archive) != stamp) throw new IOException("提取期间源压缩包发生变化，未发布本次结果。");
            var expectedDirectories = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in requested)
                for (var parent = Path.GetDirectoryName(name); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                    expectedDirectories.Add(parent.Replace(Path.DirectorySeparatorChar, '/'));
            var actual = new List<(string Name, bool Directory)>();
            void Inspect(string folder)
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(folder))
                {
                    token.ThrowIfCancellationRequested();
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("系统提取结果包含链接，未发布结果。");
                    var name = Path.GetRelativePath(staging, path).Replace(Path.DirectorySeparatorChar, '/');
                    var directory = (attributes & FileAttributes.Directory) != 0;
                    if (!requested.Contains(name) && !(directory && expectedDirectories.Contains(name)))
                        throw new IOException("系统提取结果超出所选范围，未发布结果。");
                    actual.Add((name, directory));
                    if (directory)
                    {
                        if (OperatingSystem.IsMacOS()) File.SetUnixFileMode(path, File.GetUnixFileMode(path)
                            | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                        Inspect(path);
                    }
                }
            }
            Inspect(staging);
            var actualNames = actual.Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
            if (!requested.IsSubsetOf(actualNames)) throw new IOException("系统未提取全部所选内容，未发布结果。");
            var remapped = new Dictionary<string, string>(StringComparer.Ordinal);
            var skipped = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in actual.OrderBy(item => item.Name.Count(c => c == '/')).ThenBy(item => item.Name, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                if (skipped.Any(parent => item.Name == parent || item.Name.StartsWith(parent + "/", StringComparison.Ordinal))) continue;
                var mapped = item.Name;
                var parent = remapped.Keys.Where(key => mapped.StartsWith(key + "/", StringComparison.Ordinal)).OrderByDescending(key => key.Length).FirstOrDefault();
                if (parent is not null) mapped = remapped[parent] + mapped[parent.Length..];
                var target = Path.Combine(destination, mapped.Replace('/', Path.DirectorySeparatorChar));
                ZipExtraction.RequireNoLinks(target);
                var existed = File.Exists(target) || Directory.Exists(target);
                RejectSourceTarget(target, stamp);
                if (item.Directory && Directory.Exists(target)) continue; // Merge directories; resolve their file collisions individually.
                var replace = false;
                if (existed)
                {
                    var canReplace = !item.Directory && File.Exists(target);
                    var decision = conflict == ExtractionConflict.Ask
                        ? resolveCollision is null ? null : await resolveCollision(new(item.Name, target, item.Directory, canReplace), token)
                        : conflict;
                    token.ThrowIfCancellationRequested();
                    if (decision is null) throw new OperationCanceledException("已取消提取。");
                    if (decision == ExtractionConflict.Skip) { if (item.Directory) skipped.Add(item.Name); continue; }
                    if (decision == ExtractionConflict.KeepBoth)
                    {
                        target = FreeName(target, item.Directory);
                        if (item.Directory) remapped[item.Name] = Path.GetRelativePath(destination, target).Replace(Path.DirectorySeparatorChar, '/');
                    }
                    else if (decision == ExtractionConflict.Replace && canReplace) replace = true;
                    else throw new IOException("无法用文件替换文件夹或用文件夹替换文件，原目标保持不变。");
                }
                ZipExtraction.RequireNoLinks(target);
                if (item.Directory) Directory.CreateDirectory(target);
                else File.Move(Path.Combine(staging, item.Name.Replace('/', Path.DirectorySeparatorChar)), target, replace);
            }
        }
        finally
        {
            RemoveStaging(staging);
            stagingTrees.TryRemove(staging, out _);
            try { File.Delete(manifest); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            manifests.TryRemove(manifest, out _);
        }
    }

    private static void RemoveStaging(string staging)
    {
        try
        {
            void Writable(string folder)
            {
                if (OperatingSystem.IsMacOS()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                foreach (var path in Directory.EnumerateDirectories(folder))
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0) Writable(path);
            }
            if (!Directory.Exists(staging)) return;
            if ((File.GetAttributes(staging) & FileAttributes.ReparsePoint) != 0) { Directory.Delete(staging); return; }
            Writable(staging); Directory.Delete(staging, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Canonical(string name)
    {
        name = name.Replace('\\', '/').TrimEnd('/');
        while (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
        if (name.Length == 0 || name.StartsWith('/') || name.Split('/').Any(part => part is "" or "." or ".."
            || part.Contains(':') || part.EndsWith(' ') || part.EndsWith('.')) || name.Any(char.IsControl))
            throw new NotSupportedException("所选条目路径不安全。");
        return name;
    }

    // Device + file ID also detects source symlinks, hard links, case aliases and firmlink paths.
    private static (uint Device, ulong FileId) Identity(string path)
    {
        var attributes = new AttributeList { Count = 5, Common = 0x00000002 | 0x02000000 };
        var buffer = new byte[16]; // packed length, dev_t, uint64 file ID (Darwin sys/attr.h)
        if (getattrlist(path, ref attributes, buffer, (nuint)buffer.Length, 0) != 0 || BitConverter.ToUInt32(buffer, 0) < 16)
            throw new IOException("无法确认文件的实际身份。", new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
        return (BitConverter.ToUInt32(buffer, 4), BitConverter.ToUInt64(buffer, 8));
    }
    private static void RejectSourceTarget(string target, Stamp source)
    {
        if (File.Exists(target) && Identity(target) == (source.Device, source.FileId))
            throw new IOException("提取目标指向原压缩包，不能覆盖源文件。");
    }
    [StructLayout(LayoutKind.Sequential)] private struct AttributeList
    { public ushort Count, Reserved; public uint Common, Volume, Directory, File, Fork; }
    [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)]
    private static extern int getattrlist([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ref AttributeList attributes,
        [Out] byte[] buffer, nuint size, nuint options);
    private static string EscapePattern(string name) => string.Concat(name.Select(c => c is '\\' or '[' or ']' or '*' or '?' or '^' or '$' ? "\\" + c : c.ToString()));
    private static string FreeName(string path, bool directory)
    {
        var name = Path.GetFileName(path);
        var extension = directory || name.StartsWith('.') && name.LastIndexOf('.') == 0 ? "" : Path.GetExtension(path);
        var stem = directory ? path : path[..^extension.Length];
        for (var number = 2; ; number++)
        {
            var next = stem + $" ({number})" + extension;
            if (!File.Exists(next) && !Directory.Exists(next)) return next;
        }
    }

    private sealed record ProcessResult(int ExitCode, string Error);
    private static async Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken token, int outputLimit)
    {
        var start = new ProcessStartInfo(Executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var key in new[] { "TAR_OPTIONS", "TAR_READER_OPTIONS", "TAR_WRITER_OPTIONS" }) start.Environment.Remove(key);
        start.Environment["COPYFILE_DISABLE"] = "1";
        using var process = new Process { StartInfo = start };
        token.ThrowIfCancellationRequested();
        if (!process.Start()) throw new IOException("无法启动系统归档工具。");
        var id = process.Id;
        processes[id] = process;
        void Stop() { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }
        try
        {
            process.StandardInput.Close();
            using var cancellation = token.Register(Stop);
            async Task<string> Drain(StreamReader reader, int maximum, bool keep)
            {
                var buffer = new char[2048]; var count = 0; int read; var tail = new StringBuilder();
                while ((read = await reader.ReadAsync(buffer)) != 0)
                {
                    count += read;
                    if (count > maximum) { Stop(); throw new NotSupportedException("系统归档工具输出超过本次处理上限。"); }
                    if (keep) { tail.Append(buffer, 0, read); if (tail.Length > 4096) tail.Remove(0, tail.Length - 4096); }
                }
                return tail.ToString();
            }
            var stdout = Drain(process.StandardOutput, outputLimit, false); var stderr = Drain(process.StandardError, 65536, true);
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(stdout, stderr);
            token.ThrowIfCancellationRequested();
            return new(process.ExitCode, stderr.Result);
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        finally { Stop(); processes.TryRemove(id, out _); }
    }
}
