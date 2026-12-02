using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using LazyCat.Core;
using Microsoft.Win32;

namespace LazyCat.Services;

public enum ExtractionConflict { Skip, KeepBoth, Replace, Ask }

// Each format supplies the selected entry names. Tool invocation and UI are shared.
public interface IArchiveExtractionTool
{
    string Name { get; }
    Task<bool> CanExtractAsync(string archive, CancellationToken token) => Task.FromResult(true);
    Task ExtractAsync(string archive, string destination, IReadOnlyList<string> entries,
        ExtractionConflict conflict, CancellationToken token);
}

public static class ArchiveExtractionTools
{
    public static IArchiveExtractionTool? Find() => OperatingSystem.IsMacOS()
        ? MacSystemArchiveTool.IsAvailable ? new MacSystemArchiveTool(MacExtractionConflictDialog.ResolveAsync) : null
        : OperatingSystem.IsWindows() ? new PreferredArchiveExtractionTool(new WindowsSystemArchiveTool(), async (archive, token) =>
            await Task.Run(() => InstalledArchiveTool.Find(tool => tool.CanExtractAsync(archive, token).GetAwaiter().GetResult()), token))
            : InstalledArchiveTool.Find();

    internal static Task<IArchiveExtractionTool?> ResolveAsync(IArchiveExtractionTool tool, string archive, CancellationToken token) =>
        tool is PreferredArchiveExtractionTool preferred ? preferred.ResolveAsync(archive, token)
            : Task.FromResult<IArchiveExtractionTool?>(tool);
}

internal sealed class PreferredArchiveExtractionTool(IArchiveExtractionTool system,
    Func<string, CancellationToken, Task<IArchiveExtractionTool?>> fallback) : IArchiveExtractionTool
{
    public string Name => system.Name;
    internal async Task<IArchiveExtractionTool?> ResolveAsync(string archive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (await system.CanExtractAsync(archive, token).ConfigureAwait(false)) return system;
        token.ThrowIfCancellationRequested();
        var tool = await fallback(archive, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return tool is not null && await tool.CanExtractAsync(archive, token).ConfigureAwait(false) ? tool : null;
    }
    public async Task<bool> CanExtractAsync(string archive, CancellationToken token) =>
        await ResolveAsync(archive, token).ConfigureAwait(false) is not null;
    public async Task ExtractAsync(string archive, string destination, IReadOnlyList<string> entries, ExtractionConflict conflict, CancellationToken token)
    {
        var tool = await ResolveAsync(archive, token).ConfigureAwait(false) ?? throw new NotSupportedException("没有可用的系统或已适配提取工具。");
        await tool.ExtractAsync(archive, destination, entries, conflict, token).ConfigureAwait(false);
    }
}

public sealed record InstalledArchiveTool(string Executable, bool IsWinRar = false) : IArchiveExtractionTool
{
    public string Name => IsWinRar ? "WinRAR" : "7-Zip";

    public Task<bool> CanExtractAsync(string archive, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!FileFormats.IsReadableArchive(archive) || !File.Exists(Executable) || !CanAskNatively) return false;
            if (IsWinRar && FileFormats.IsZip(archive) && ZipNames.Read(archive, token).ToolCodePage is not null) return false;
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException) { return false; }
    }, token);

    public static IArchiveExtractionTool? Find() => Find(_ => true);

    // Also permits checking a restricted set of installed tools without altering the user's installations.
    public static IArchiveExtractionTool? Find(Func<InstalledArchiveTool, bool> eligible)
    {
        var candidates = new List<InstalledArchiveTool>();
        void Add(string? directory, string executable, bool rar = false)
        {
            if (!string.IsNullOrWhiteSpace(directory) && Path.IsPathFullyQualified(directory))
                candidates.Add(new(Path.Combine(directory, executable), rar));
        }
        if (OperatingSystem.IsWindows())
        {
            foreach (var hive in new[] { "HKEY_CURRENT_USER", "HKEY_LOCAL_MACHINE" })
            {
                foreach (var key in new[] { @"SOFTWARE\7-Zip", @"SOFTWARE\WOW6432Node\7-Zip" })
                    try { Add(Registry.GetValue(hive + "\\" + key, "Path", null) as string, "7z.exe"); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            }
            foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                Add(Path.Combine(Environment.GetFolderPath(folder), "7-Zip"), "7z.exe");
        }
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            foreach (var name in OperatingSystem.IsWindows() ? new[] { "7z.exe", "7za.exe", "7zz.exe" } : new[] { "7zz", "7z", "7za" })
                Add(directory.Trim('"'), name);
        if (!OperatingSystem.IsWindows())
            foreach (var directory in new[] { "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin" })
                foreach (var name in new[] { "7zz", "7z", "7za" }) Add(directory, name);
        if (OperatingSystem.IsWindows())
        {
            foreach (var hive in new[] { "HKEY_CURRENT_USER", "HKEY_LOCAL_MACHINE" })
                try
                {
                    if (Registry.GetValue(hive + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\WinRAR.exe", "", null)
                        is string executable && Path.IsPathFullyQualified(executable.Trim('"')))
                        candidates.Add(new(executable.Trim('"'), true));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                Add(Path.Combine(Environment.GetFolderPath(folder), "WinRAR"), "WinRAR.exe", true);
        }
        return candidates.FirstOrDefault(tool => eligible(tool) && File.Exists(tool.Executable) && tool.CanAskNatively);
    }

    // A console alone cannot present the requested native collision dialog.
    public bool CanAskNatively => OperatingSystem.IsWindows() && File.Exists(InteractiveExecutable);
    private string InteractiveExecutable => IsWinRar ? Executable : Path.Combine(Path.GetDirectoryName(Executable)!, "7zG.exe");

    public ProcessStartInfo CreateCommand(string archive, string destination, string listFile, ExtractionConflict conflict)
    {
        var interactive = conflict == ExtractionConflict.Ask;
        if (interactive && !CanAskNatively) throw new NotSupportedException("当前压缩工具没有可调用的原生提取交互界面。");
        var start = new ProcessStartInfo(interactive ? InteractiveExecutable : Executable)
        {
            UseShellExecute = false, CreateNoWindow = !interactive, WindowStyle = interactive ? ProcessWindowStyle.Normal : ProcessWindowStyle.Hidden,
            RedirectStandardInput = !interactive, RedirectStandardOutput = !interactive, RedirectStandardError = !interactive
        };
        var format = FileFormats.IsTar(archive) ? "-ttar" : FileFormats.IsZip(archive) ? "-tzip" : Path.GetExtension(archive).ToLowerInvariant() is ".rar" or ".cbr" ? RarType(archive) : "-t7z";
        var args = interactive && IsWinRar
            ? new[] { "x", "-cfg-", "-scfl", "-o", archive, "@" + listFile,
                Path.TrimEndingDirectorySeparator(destination) + Path.DirectorySeparatorChar }
            : interactive
            ? new[] { "x", format, "-spd", "-ssc", "-scsUTF-8", "-i@" + listFile, "-o" + destination, "--", archive }
            : IsWinRar
            ? new[] { "x", "-cfg-", "-ibck", "-inul", "-y", "-p-", "-scfl",
                conflict switch { ExtractionConflict.Skip => "-o-", ExtractionConflict.KeepBoth => "-or", _ => "-o+" },
                archive, "@" + listFile, Path.TrimEndingDirectorySeparator(destination) + Path.DirectorySeparatorChar }
            : new[] { "x", format, "-y", "-bd", "-bb0", "-p-", "-spd", "-ssc", "-scsUTF-8", "-i@" + listFile,
                conflict switch { ExtractionConflict.Skip => "-aos", ExtractionConflict.KeepBoth => "-aou", _ => "-aoa" },
                "-o" + destination, "--", archive };
        var codePage = FileFormats.IsZip(archive) && File.Exists(archive) ? ZipNames.Read(archive, CancellationToken.None).ToolCodePage : null;
        if (IsWinRar && codePage is not null)
            throw new NotSupportedException("此 ZIP 使用旧文件名编码，请使用 7-Zip 提取。");
        foreach (var argument in args)
        {
            if (argument == "--" && codePage is { } page) start.ArgumentList.Add("-mcp=" + page);
            start.ArgumentList.Add(argument);
        }
        if (IsWinRar && interactive) start.Environment.Remove("RAR");
        return start;
    }

    private static string RarType(string path)
    {
        // 7-Zip exposes RAR 4 and RAR 5 as distinct handlers, including under the .cbr alias.
        using var file = File.OpenRead(path);
        Span<byte> signature = stackalloc byte[8];
        var count = file.Read(signature);
        return count == 8 && signature.SequenceEqual(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x01, 0x00 }) ? "-trar5" : "-trar";
    }

    public async Task ExtractAsync(string archive, string destination, IReadOnlyList<string> entries,
        ExtractionConflict conflict, CancellationToken token)
    {
        if (entries.Count == 0) throw new InvalidOperationException("没有可提取的所选内容。");
        // Only the UTF-8 selection manifest is temporary. Decompression goes directly to the chosen folder.
        var listFile = Path.Combine(ProjectStorage.TemporaryDirectory, "LazyCat-extract-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            await File.WriteAllLinesAsync(listFile, IsWinRar ? entries.Select(name => name.Replace('/', '\\').TrimEnd('\\')) : entries,
                new UTF8Encoding(false), token);
            using var process = new Process { StartInfo = CreateCommand(archive, destination, listFile, conflict) };
            token.ThrowIfCancellationRequested();
            if (!process.Start()) throw new IOException($"无法启动 {Name}。");
            if (process.StartInfo.RedirectStandardInput) process.StandardInput.Close();
            using var cancellation = token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            });
            var output = process.StartInfo.RedirectStandardOutput ? DrainAsync(process.StandardOutput) : Task.FromResult("");
            var errors = process.StartInfo.RedirectStandardError ? DrainAsync(process.StandardError) : Task.FromResult("");
            // Cancellation kills the process, then we wait for real termination before releasing archive/list resources.
            await process.WaitForExitAsync(CancellationToken.None);
            var logs = await Task.WhenAll(output, errors);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode == 255) throw new OperationCanceledException("用户已在压缩工具中取消提取。");
            // WinRAR reports "no files extracted" after the user chooses Skip All.
            // Interactive completion never promises that every selected member was written.
            if (process.ExitCode != 0 && !(IsWinRar && conflict == ExtractionConflict.Ask && process.ExitCode == 10))
                throw new IOException($"{Name} 未完成提取（返回码 {process.ExitCode}）。目标目录可能已有部分提取结果。\n"
                    + string.Join("\n", logs.Where(log => log.Length > 0)));
        }
        finally { try { File.Delete(listFile); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private static async Task<string> DrainAsync(StreamReader reader)
    {
        var tail = new StringBuilder();
        var buffer = new char[2048];
        int count;
        while ((count = await reader.ReadAsync(buffer)) > 0)
        {
            tail.Append(buffer, 0, count);
            if (tail.Length > 4096) tail.Remove(0, tail.Length - 4096);
        }
        return tail.ToString().Trim();
    }
}

public static class ZipExtraction
{
    // Plan exact ZIP entries once without image decoding or decompression.
    public static IReadOnlyList<string> Plan(ZipArchive zip, ContentLocation directory,
        IReadOnlyList<ContentItem> selection, string destination, bool winRar, IReadOnlyList<string>? decodedNames = null)
    {
        if (zip.Entries.Count > ZipContentSource.MaxEntries) throw new NotSupportedException("压缩包条目过多，暂无法提取。");
        if (decodedNames is not null && decodedNames.Count != zip.Entries.Count) throw new InvalidDataException("ZIP 目录索引不一致。");
        return PlanEntries(zip.Entries.Select((entry, ordinal) => new ExtractionEntry(decodedNames?[ordinal] ?? entry.FullName,
            entry.ExternalAttributes, false)), directory, selection, destination, winRar);
    }

    private sealed record ExtractionEntry(string Name, int Attributes, bool Link, string? MemberPath = null);
    private static IReadOnlyList<string> PlanEntries(IEnumerable<ExtractionEntry> entries, ContentLocation directory,
        IReadOnlyList<ContentItem> selection, string destination, bool winRar)
    {
        if (directory.IsLocal || !FileFormats.IsReadableArchive(directory.FilePath) || selection.Count == 0)
            throw new InvalidOperationException("请先在压缩包内选择文件或文件夹。");
        var prefix = directory.MemberPath!.Length == 0 ? "" : directory.MemberPath + "/";
        if (selection.Any(item => item.Location.IsLocal || !FileOrdering.PathComparer.Equals(item.Location.FilePath, directory.FilePath)
            || item.Location.MemberPath is not { Length: > 0 } member || !member.StartsWith(prefix, StringComparison.Ordinal)
            || member[prefix.Length..].Contains('/')))
            throw new InvalidOperationException("选择已改变，请重新选择当前包内的文件或文件夹。");
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        var matching = winRar ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (selection.Select(item => item.Location.MemberPath).Distinct(matching).Count() != selection.Count)
            throw new NotSupportedException("所选名称存在大小写歧义，请减少选择或使用 7-Zip。");
        var selectedByPath = selection.ToDictionary(item => item.Location.MemberPath!, matching);
        var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        var targetRoot = Path.GetFullPath(destination);
        // A filesystem root already ends in a separator; preserve it without doubling it.
        if (!Path.EndsInDirectorySeparator(targetRoot)) targetRoot += Path.DirectorySeparatorChar;
        foreach (var entry in entries)
        {
            var name = entry.Name;
            var member = entry.MemberPath ?? name.Replace('\\', '/').TrimEnd('/');
            if (!member.StartsWith(prefix, winRar ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
            var slash = member.IndexOf('/', prefix.Length);
            var selectedPath = slash < 0 ? member : member[..slash];
            if (!selectedByPath.TryGetValue(selectedPath, out var selected) || slash >= 0 && !selected.IsDirectory) continue;
            if (!StringComparer.Ordinal.Equals(selectedPath, selected.Location.MemberPath))
                throw new NotSupportedException("包内名称存在大小写歧义，不能由 WinRAR 精确提取，请使用 7-Zip。");
            chosen.Add(selectedPath);
            ValidateMember(member);
            // Native tools match names according to their own rules: reject ambiguous/pattern-like WinRAR inputs.
            if (winRar && (name.Contains('*') || name.Contains('?') || name.Contains('"')))
                throw new NotSupportedException("所选名称不能由 WinRAR 精确匹配，请使用 7-Zip。");
            var mode = (entry.Attributes >> 16) & 0xf000;
            if (entry.Link || mode is not (0 or 0x8000 or 0x4000) || (entry.Attributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new NotSupportedException("所选内容包含链接或特殊文件，暂不提取。");
            var output = Path.GetFullPath(Path.Combine(destination, member.Replace('/', Path.DirectorySeparatorChar)));
            if (!output.StartsWith(targetRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                || StringComparer.OrdinalIgnoreCase.Equals(output, directory.FilePath))
                throw new IOException("提取路径无效或会覆盖原压缩包。");
            if (!outputs.Add(output)) throw new NotSupportedException("所选内容包含重名或大小写冲突，无法唯一提取。");
            RequireNoLinks(output);
            names.Add(name);
        }
        if (selection.Any(item => !chosen.Contains(item.Location.MemberPath!)))
            throw new FileNotFoundException("所选内容已不存在，请刷新压缩包后重试。");
        if (names.Count == 0) throw new InvalidOperationException("没有可提取的所选内容。");
        return names;
    }

    private static void ValidateMember(string member)
    {
        if (member.Length == 0 || member.StartsWith('/') || member.Any(char.IsControl)
            || member.Split('/').Any(part => part is "" or "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || part.Contains(':') || part.EndsWith(' ') || part.EndsWith('.')))
            throw new NotSupportedException("所选内容包含无效或不安全的提取路径。");
    }

    public static void RequireNoLinks(string path)
    {
        for (var cursor = Path.GetFullPath(path); cursor is not null; cursor = Path.GetDirectoryName(cursor))
        {
            try
            {
                if ((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("提取位置包含链接，请选择真实文件夹。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    public static Task ExtractAsync(IArchiveExtractionTool tool, ContentLocation directory, IReadOnlyList<ContentItem> selection,
        string destination, ExtractionConflict conflict, CancellationToken token) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        tool = await ArchiveExtractionTools.ResolveAsync(tool, directory.FilePath, token).ConfigureAwait(false)
            ?? throw new NotSupportedException("没有可用的系统或已适配提取工具。");
        destination = Path.GetFullPath(destination);
        // Keep the source read-only and pinned while the external tool reads it.
        using var file = new FileStream(directory.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        IReadOnlyList<string> plan;
        if (FileFormats.IsZip(directory.FilePath))
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            var decodedNames = ZipNames.Read(file, token);
            plan = Plan(zip, directory, selection, destination, tool is InstalledArchiveTool { IsWinRar: true }, decodedNames.Names);
        }
        else plan = await PlanOtherAsync(directory, selection, destination, tool is InstalledArchiveTool { IsWinRar: true },
            tool is MacSystemArchiveTool or WindowsSystemArchiveTool, token);
        RequireNoLinks(destination);
        Directory.CreateDirectory(destination);
        await tool.ExtractAsync(directory.FilePath, destination, plan, conflict, token);
        // Native Skip decisions can legitimately leave some planned paths unwritten.
        foreach (var member in conflict == ExtractionConflict.Ask ? Array.Empty<string>() : plan)
        {
            token.ThrowIfCancellationRequested();
            var output = Path.Combine(destination, member.Replace('\\', '/').TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));
            if (member.EndsWith('/') || member.EndsWith('\\') ? !Directory.Exists(output) : !File.Exists(output))
                throw new IOException("工具未能提取全部所选内容，请检查目标目录；已完成的结果保留。");
        }
    }, token);

    private static async Task<IReadOnlyList<string>> PlanOtherAsync(ContentLocation directory, IReadOnlyList<ContentItem> selection,
        string destination, bool winRar, bool systemTool, CancellationToken token)
    {
        if (FileFormats.IsTar(directory.FilePath))
        {
            var tarEntries = await TarContentSource.ExtractionEntriesAsync(directory, token, allowLegacyGnuTimes: systemTool);
            return PlanEntries(tarEntries.Select(entry => new ExtractionEntry(entry.Name, 0, entry.Link, entry.MemberPath)),
                directory, selection, destination, winRar);
        }
        var entries = await RarSevenZipContentSource.ExtractionEntriesAsync(directory, token);
        return PlanEntries(entries.Select(entry => new ExtractionEntry(entry.Name, entry.Attributes, entry.Link)),
            directory, selection, destination, winRar);
    }
}
