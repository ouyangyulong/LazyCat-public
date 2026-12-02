using System.Collections.Concurrent;
using System.Diagnostics;
using System.Formats.Tar;
using System.Runtime.InteropServices;
using System.Text;
using LazyCat.Core;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;

namespace LazyCat.Services;

// Native decompression only: Shell ZIP namespaces or the OS's own bsdtar.
// LazyCat validates/stages results and lets IFileOperation publish them with native conflict UI.
public sealed class WindowsSystemArchiveTool(bool showNativeDialogs = true) : IArchiveExtractionTool
{
    private sealed record Member(string Raw, string Name, bool Directory, long Length, uint? Crc);
    private sealed record Stamp(string Path, long Length, DateTime Modified, uint Volume, ulong Id);
    private sealed record Capability(Stamp Stamp, Member[] Members, bool Zip);
    private static readonly ConcurrentDictionary<Stamp, Capability> cache = new();
    private static readonly SemaphoreSlim probeGate = new(1);
    private static readonly ConcurrentDictionary<string, byte> staging = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<int, Process> processes = new();
    private static readonly string tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
    public IntPtr OwnerWindow { get; set; }
    public string Name => "Windows 系统工具";
    public static bool IsAvailable => OperatingSystem.IsWindows();
    static WindowsSystemArchiveTool()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (var process in processes.Values) Stop(process);
            foreach (var path in staging.Keys) Cleanup(path);
        };
    }
    private static Stamp Capture(string path)
    {
        path = Path.GetFullPath(path);
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!GetFileInformationByHandle(handle, out var info)) throw new IOException("无法确认源压缩包。");
        var file = new FileInfo(path);
        return new(path, file.Length, file.LastWriteTimeUtc, info.Volume, ((ulong)info.IndexHigh << 32) | info.IndexLow);
    }
    private static string Canonical(string path)
    {
        path = path.Replace('\\', '/').TrimEnd('/');
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        if (path.Length == 0 || path.StartsWith('/') || path.Any(char.IsControl)
            || path.Split('/').Any(part => part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ')
                || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || IsDevice(part))) throw new NotSupportedException("包内存在 Windows 不能安全提取的路径。");
        return path;
    }
    private static bool IsDevice(string part)
    {
        var stem = part.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && (stem[3] is >= '1' and <= '9' or '¹' or '²' or '³');
    }
    private static Member[] Metadata(string archive, CancellationToken token)
    {
        var members = new List<Member>();
        void Add(string raw, bool directory, long length, uint? crc)
        {
            token.ThrowIfCancellationRequested();
            if (directory && raw.TrimEnd('/', '\\') is "." or "") return;
            if (members.Count >= ZipContentSource.MaxEntries || length < 0) throw new NotSupportedException("压缩包索引超出支持范围。");
            members.Add(new(raw, Canonical(raw), directory, length, crc));
        }
        using var input = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (FileFormats.IsZip(archive))
        {
            var decoded = ZipNames.Read(input, token);
            // Shell follows the system ANSI codepage for legacy names. Never bind a different name than LazyCat displays.
            if (decoded.ToolCodePage is { } page && page != GetACP()) throw new NotSupportedException("系统 ZIP 名称编码与当前包不一致。");
            input.Position = 0;
            using var zip = new ZipFile(input, true);
            for (var i = 0; i < zip.Count; i++)
            {
                var entry = zip[i];
                if (entry.IsCrypted || entry.CompressionMethod is not (CompressionMethod.Stored or CompressionMethod.Deflated)
                    || Special(entry.ExternalFileAttributes)) throw new NotSupportedException("系统 ZIP 不支持此压缩方式、加密或特殊条目。");
                Add(decoded.Names[i], entry.IsDirectory, entry.IsDirectory ? 0 : entry.Size, entry.IsDirectory ? null : (uint)entry.Crc);
            }
        }
        else if (FileFormats.IsTar(archive))
        {
            // Reuse the shared header/checksum/extension bounds before asking TarReader for metadata.
            TarContentSource.ExtractionEntriesAsync(ZipContentSource.Root(archive), token, allowLegacyGnuTimes: true).GetAwaiter().GetResult();
            using var reader = new TarReader(input, leaveOpen: true);
            TarEntry? entry;
            while ((entry = reader.GetNextEntry(copyData: false)) is not null)
            {
                if (entry.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes or TarEntryType.LongPath or TarEntryType.LongLink) continue;
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory))
                    throw new NotSupportedException("系统提取不处理链接或特殊文件。");
                Add(entry.Name, entry.EntryType == TarEntryType.Directory, entry.Length, null);
            }
        }
        else
        {
            using var archiveData = RarSevenZipContentSource.Open(input, archive, null);
            if (archiveData is RarArchive && archiveData.IsSolid) throw new NotSupportedException("当前系统未适配固实 RAR 提取。");
            foreach (var entry in archiveData.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.IsEncrypted || entry.IsSplitAfter || !entry.IsComplete || entry.VolumeIndexFirst != entry.VolumeIndexLast
                    || entry.LinkTarget is not null || Special(entry.Attrib ?? 0)
                    || !entry.IsDirectory && archiveData is not RarArchive && entry.CompressionType is not (CompressionType.None or CompressionType.PPMd))
                    throw new NotSupportedException("当前系统不支持此压缩算法、加密、分卷或特殊条目。");
                Add(entry.Key ?? "", entry.IsDirectory, entry.IsDirectory ? 0 : entry.Size,
                    entry.IsDirectory || entry.Crc == 0 ? null : (uint)entry.Crc);
            }
        }
        var known = new Dictionary<string, (string Name, bool Directory)>(StringComparer.OrdinalIgnoreCase);
        var explicitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in members)
        {
            if (!explicitNames.Add(member.Name)) throw new NotSupportedException("包内存在重复条目。");
            if (known.TryGetValue(member.Name, out var previous)
                && (!previous.Directory || !member.Directory || previous.Name != member.Name))
                throw new NotSupportedException("包内路径存在重名或大小写歧义。");
            known[member.Name] = (member.Name, member.Directory);
            for (var parent = Path.GetDirectoryName(member.Name); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            {
                parent = parent.Replace('\\', '/');
                if (known.TryGetValue(parent, out previous) && (!previous.Directory || previous.Name != parent))
                    throw new NotSupportedException("包内目录存在文件冲突或大小写歧义。");
                known[parent] = (parent, true);
            }
        }
        return members.ToArray();
    }
    private static bool Special(int attributes)
    {
        var mode = (attributes >> 16) & 0xf000;
        var low = attributes & 0xf000;
        return mode is not (0 or 0x8000 or 0x4000) || low is not (0 or 0x8000 or 0x4000)
            || (attributes & (int)FileAttributes.ReparsePoint) != 0;
    }
    public async Task<bool> CanExtractAsync(string archive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsAvailable || !FileFormats.IsReadableArchive(archive)) return false;
        try { return await GetCapabilityAsync(archive, token) is not null; }
        catch (Exception error) when (CapabilityError(error)) { return false; }
    }
    private static bool CapabilityError(Exception error) => error is IOException or UnauthorizedAccessException or NotSupportedException
        or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception
        or SharpCompressException or ICSharpCode.SharpZipLib.SharpZipBaseException or System.Security.Cryptography.CryptographicException or System.Security.SecurityException;
    private static async Task<Capability?> GetCapabilityAsync(string archive, CancellationToken token)
    {
        var stamp = Capture(archive);
        if (cache.TryGetValue(stamp, out var cached)) return cached;
        await probeGate.WaitAsync(token);
        try
        {
            if (cache.TryGetValue(stamp, out cached)) return cached;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(8));
            Member[] members;
            try
            {
                members = await Task.Run(() => Metadata(archive, limit.Token), limit.Token);
                if (!FileFormats.IsZip(archive))
                {
                    // The Windows bsdtar manifest matcher is locale-dependent; only exact ASCII matching is enabled here.
                    if (!File.Exists(tar) || members.Any(member => member.Raw.Any(character => character > 127))) return null;
                    var listed = await RunTar(["-tf", archive], limit.Token, 16 * 1024 * 1024);
                    if (listed.Exit != 0) return null;
                    var names = listed.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .Where(name => name.TrimEnd('/', '\\') is not ("." or "")).Select(Canonical).ToArray();
                    if (names.Length != members.Length || !names.ToHashSet(StringComparer.Ordinal).SetEquals(members.Select(member => member.Name))) return null;
                }
            }
            catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); return null; }
            if (Capture(archive) != stamp) return null;
            var result = new Capability(stamp, members, FileFormats.IsZip(archive));
            // Bound retained metadata by entry count as well as archive count.
            if (members.Length <= 16000)
            {
                if (cache.Count >= 64 || cache.Values.Sum(value => value.Members.Length) + members.Length > 16000) cache.Clear();
                cache[stamp] = result;
            }
            return result;
        }
        finally { probeGate.Release(); }
    }
    public async Task ExtractAsync(string archive, string destination, IReadOnlyList<string> entries,
        ExtractionConflict conflict, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (conflict == ExtractionConflict.Skip) throw new NotSupportedException("Windows 系统提取请通过原生重名窗口选择跳过。");
        using var sourceLock = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
        var capability = await GetCapabilityAsync(archive, token) ?? throw new NotSupportedException("当前 Windows 系统不能可靠提取此压缩包。");
        var requested = entries.Select(Canonical).ToHashSet(StringComparer.Ordinal);
        if (requested.Count == 0 || requested.Count != entries.Count) throw new NotSupportedException("所选内容不能唯一定位。");
        var selected = capability.Members.Where(member => requested.Contains(member.Name)).ToArray();
        if (selected.Length != requested.Count) throw new FileNotFoundException("所选条目已改变，请刷新。");
        destination = Path.GetFullPath(destination);
        void Guard(string target)
        {
            ZipExtraction.RequireNoLinks(target);
            if (!FileTransfer.Within(target, destination)) throw new IOException("提取目标超出指定目录。");
            if (File.Exists(target))
            {
                var identity = Capture(target);
                if (identity.Volume == capability.Stamp.Volume && identity.Id == capability.Stamp.Id)
                    throw new IOException("提取目标指向原压缩包，不能覆盖源文件。");
            }
        }
        ZipExtraction.RequireNoLinks(destination);
        foreach (var name in requested) Guard(Path.Combine(destination, name));
        Directory.CreateDirectory(destination);
        var root = Path.Combine(destination, ".LazyCat-extract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); staging[root] = 0;
        var output = Directory.CreateDirectory(Path.Combine(root, "content")).FullName;
        try
        {
            if (capability.Zip)
            {
                var shellArchive = archive;
                if (!Path.GetExtension(archive).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    // Shell binds by extension. Use a request-owned ZIP alias for CBZ;
                    // never change the original name or share mutable attributes through a hard link.
                    shellArchive = Path.Combine(root, "source.zip");
                    await using var copy = new FileStream(shellArchive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                    await sourceLock.CopyToAsync(copy, token);
                }
                var copies = new List<(string Source, string Destination)>();
                foreach (var member in selected)
                {
                    token.ThrowIfCancellationRequested();
                    var target = Path.Combine(output, member.Name);
                    if (member.Directory) Directory.CreateDirectory(target);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        copies.Add((Path.GetFullPath(shellArchive) + "\\" + member.Name.Replace('/', '\\'), target));
                    }
                }
                if (copies.Count != 0) await PlatformTrashService.Windows.Run(() =>
                {
                    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                    PlatformTrashService.Windows.CopyExtraction(copies, OwnerWindow, showNativeDialogs, ExtractionConflict.Ask, false,
                        path => ZipExtraction.RequireNoLinks(path), token);
                    return true;
                }, token);
            }
            else
            {
                var manifest = Path.Combine(root, "selection.list");
                static string Escape(string name) => string.Concat(name.Select(c => c is '\\' or '[' or ']' or '*' or '?' or '^' or '$' ? "\\" + c : c.ToString()));
                await File.WriteAllTextAsync(manifest, string.Join('\0', selected.Select(member => Escape(member.Raw))) + '\0', new UTF8Encoding(false), token);
                string[] arguments = ["-xf", archive, "-n", "--null", "-T", manifest, "-C", output,
                    "--no-same-owner", "--no-same-permissions", "--no-acls", "--no-xattrs", "--safe-writes", "--keep-old-files"];
                var extracted = showNativeDialogs
                    ? await WindowsExtractionProgress.RunAsync(OwnerWindow, archive, cancellation => RunTar(arguments, cancellation, 65536), token)
                    : await RunTar(arguments, token, 65536);
                if (extracted.Exit != 0) throw new IOException("系统未完成提取，未发布临时内容。\n" + extracted.Error);
            }
            var expected = selected.ToDictionary(member => member.Name, StringComparer.Ordinal);
            var allowedDirectories = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in selected)
                for (var parent = Path.GetDirectoryName(member.Name); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                    allowedDirectories.Add(parent.Replace('\\', '/'));
            var actual = new HashSet<string>(StringComparer.Ordinal);
            async Task Inspect(string folder)
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(folder))
                {
                    token.ThrowIfCancellationRequested(); ZipExtraction.RequireNoLinks(path);
                    var name = Path.GetRelativePath(output, path).Replace('\\', '/');
                    var directory = Directory.Exists(path);
                    if (!expected.TryGetValue(name, out var member) && !(directory && allowedDirectories.Contains(name)))
                        throw new IOException("系统提取结果超出所选范围，未发布临时内容。");
                    actual.Add(name);
                    if (member is not null && member.Directory != directory) throw new IOException("系统提取结果类型不符。");
                    if (directory) await Inspect(path);
                    else
                    {
                        if (new FileInfo(path).Length != member!.Length) throw new IOException("系统提取结果不完整。");
                        if (member.Crc is { } checksum)
                        {
                            var crc = new Crc32(); var buffer = new byte[65536]; int count;
                            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                            while ((count = await file.ReadAsync(buffer, token)) != 0) crc.Update(new ArraySegment<byte>(buffer, 0, count));
                            if ((uint)crc.Value != checksum) throw new IOException("系统提取结果校验失败。");
                        }
                    }
                }
            }
            await Inspect(output);
            if (!requested.IsSubsetOf(actual) || Capture(archive) != capability.Stamp) throw new IOException("所选内容不完整或源包已改变，未发布结果。");
            token.ThrowIfCancellationRequested();
            var publishing = Directory.EnumerateFileSystemEntries(output).Select(path => (path, Path.Combine(destination, Path.GetFileName(path)))).ToArray();
            await PlatformTrashService.Windows.Run(() =>
            {
                if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                PlatformTrashService.Windows.CopyExtraction(publishing, OwnerWindow, showNativeDialogs, conflict,
                    conflict == ExtractionConflict.Ask, Guard, token);
                return true;
            }, token);
        }
        finally { Cleanup(root); }
    }
    private static void Cleanup(string root)
    {
        // Only delete a registered, absolute, request-created directory; never follow reparse points.
        if (!staging.ContainsKey(root) || Path.GetFullPath(root) != root || !Path.GetFileName(root).StartsWith(".LazyCat-extract-", StringComparison.Ordinal)) return;
        try
        {
            void Remove(string path)
            {
                if (!FileTransfer.Within(path, root)) throw new IOException("临时路径越界。");
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if ((attributes & FileAttributes.ReparsePoint) == 0)
                        foreach (var child in Directory.EnumerateFileSystemEntries(path)) Remove(child);
                    Directory.Delete(path);
                }
                else { if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly); File.Delete(path); }
            }
            if (Directory.Exists(root)) Remove(root);
            staging.TryRemove(root, out _);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    private static void Stop(Process process)
    {
        try { if (!process.HasExited) { process.Kill(true); process.WaitForExit(2000); } }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
    private static async Task<(int Exit, string Output, string Error)> RunTar(IReadOnlyList<string> args, CancellationToken token, int maximum)
    {
        var start = new ProcessStartInfo(tar) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var key in new[] { "TAR_OPTIONS", "TAR_READER_OPTIONS", "TAR_WRITER_OPTIONS" }) start.Environment.Remove(key);
        start.Environment["PATH"] = Environment.GetFolderPath(Environment.SpecialFolder.System);
        using var process = new Process { StartInfo = start };
        token.ThrowIfCancellationRequested();
        if (!process.Start()) throw new IOException("无法启动 Windows 系统提取工具。");
        processes[process.Id] = process;
        try
        {
            process.StandardInput.Close();
            using var cancellation = token.Register(() => Stop(process));
            async Task<string> Drain(StreamReader reader, int limit)
            {
                var result = new StringBuilder(); var buffer = new char[2048]; int count;
                while ((count = await reader.ReadAsync(buffer)) != 0)
                {
                    if (result.Length + count > limit) { Stop(process); throw new NotSupportedException("系统工具输出过多。"); }
                    result.Append(buffer, 0, count);
                }
                return result.ToString();
            }
            var output = Drain(process.StandardOutput, maximum); var error = Drain(process.StandardError, 65536);
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(output, error); token.ThrowIfCancellationRequested();
            return (process.ExitCode, output.Result, error.Result);
        }
        finally { Stop(process); processes.TryRemove(process.Id, out _); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct FileIdentity
    { public uint Attributes; public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written; public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out FileIdentity info);
    [DllImport("kernel32.dll")] private static extern uint GetACP();
}
