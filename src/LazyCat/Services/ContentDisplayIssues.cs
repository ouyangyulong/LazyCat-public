using LazyCat.Core;

namespace LazyCat.Services;

public sealed class ContentReadLimitException(string message) : NotSupportedException(message);

public enum ContentDisplayScope { Preview, Reading }

internal sealed class ContentSourceChangedException() : IOException("文件内容已改变，请刷新后重试。");

// Bounded session-only observations, not content/index caches. Replaced files invalidate their own notices.
public static class ContentDisplayIssues
{
    private sealed record Observation(SourceVersion Stamp, string? Preview, string? Reading);
    private sealed class LocationComparer : IEqualityComparer<ContentLocation>
    {
        public bool Equals(ContentLocation? x, ContentLocation? y) => x is null ? y is null : y is not null && x.Matches(y);
        public int GetHashCode(ContentLocation location) => HashCode.Combine(FileOrdering.PathComparer.GetHashCode(location.FilePath), location.MemberPath);
    }
    private static readonly object gate = new();
    private static readonly Dictionary<ContentLocation, Observation> observations = new(new LocationComparer());
    public static event Action<ContentLocation>? Changed;
    public static SourceVersion Capture(ContentLocation location)=>SourceVersion.Capture(location.FilePath);
    public static void Clear() { lock (gate) observations.Clear(); }
    public static string? Get(ContentLocation location, ContentDisplayScope scope)
    {
        var stamp = Capture(location);
        lock (gate)
        {
            if (!observations.TryGetValue(location, out var value))
            {
                if (location.MemberPath == "") observations.TryGetValue(ContentLocation.Local(location.FilePath), out value);
                if (value is null) return null;
            }
            if (value.Stamp != stamp) { observations.Remove(location); return null; }
            return scope == ContentDisplayScope.Reading ? value.Reading : value.Preview;
        }
    }
    public static void Set(ContentLocation location, ContentDisplayScope scope, string? notice, SourceVersion expected)
    {
        if (Capture(location) != expected) return;
        var changed = false;
        lock (gate)
        {
            observations.TryGetValue(location, out var value);
            if (value is null || value.Stamp != expected) value = new(expected, null, null);
            var next = scope == ContentDisplayScope.Reading ? value with { Reading = notice } : value with { Preview = notice };
            if (next == value) return;
            if (next.Preview is null && next.Reading is null) observations.Remove(location);
            else
            {
                // Evict the oldest status only; don't clear unrelated notices or keep file contents alive.
                if (!observations.ContainsKey(location) && observations.Count >= 512) observations.Remove(observations.Keys.First());
                observations[location] = next;
            }
            changed = true;
        }
        if (changed) Changed?.Invoke(location);
    }
    public static string Unsupported(ContentLocation location)
    {
        var name = location.IsLocal ? Path.GetFileName(location.FilePath) : location.MemberPath!;
        return !location.IsLocal && FileFormats.Classify(name) == FileFamily.Archive
            ? "请解压后预览。" : "暂不支持此格式。";
    }
    public static string AccessReason(Exception error) => error switch
    {
        UnauthorizedAccessException or System.Security.SecurityException => "无访问权限。",
        FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException => "文件找不到。",
        // Use native error codes only on Windows; other platforms use different errno values.
        IOException when OperatingSystem.IsWindows() && (error.HResult & 0xffff) == 5 => "无访问权限。",
        IOException when OperatingSystem.IsWindows() && (error.HResult & 0xffff) is 2 or 3 or 15 or 21 or 53 or 67 or 1167 => "文件找不到。",
        IOException when OperatingSystem.IsWindows() && (error.HResult & 0xffff) is 32 or 33 => "文件被占用。",
        _ => "文件读取失败。"
    };
    public static string PasswordReason(ContentLocation location, Exception error)
    {
        if (ArchiveHealth.DamagedMember(location.FilePath) is not null) return "当前压缩包已损坏";
        // A failed encrypted payload checksum alone cannot establish whether the password or data is wrong.
        // Only explicit password-verifier rejections use the password-specific notice.
        if (error.Message is "Invalid password" or "Invalid password for AES") return "密码错误，请重试。";
        return "文件读取失败。";
    }
    public static string Reason(ContentLocation location, Exception error) => error switch
    {
        ResourceLimitException or ContentReadLimitException => error.Message,
        OutOfMemoryException => "内存不足，请关闭其他程序后重试。",
        ContentSourceChangedException => "文件内容已改变，请刷新后重试。",
        PdfWorkerExitedException => "文档渲染进程意外退出，请重试此页或继续翻页。",
        PdfDocumentReadException => "文档页面无法解析。",
        ArchiveEncryptedException => "文件已加密。",
        ImageCodecUnavailableException => "系统缺少此图片所需的解码扩展。",
        ArchiveDecryptionException => PasswordReason(location, error.InnerException ?? error),
        NotSupportedException when error.Message.Contains("密码", StringComparison.Ordinal)
            || error.Message.Contains("解密", StringComparison.Ordinal) => PasswordReason(location, error.InnerException ?? error),
        NotSupportedException when error.Message.Contains("限制", StringComparison.Ordinal)
            || error.Message.Contains("超过", StringComparison.Ordinal) || error.Message.Contains("预算", StringComparison.Ordinal) => error.Message,
        NotSupportedException when FileFormats.IsReadableArchive(location.FilePath)
            && !error.Message.Contains("压缩方式", StringComparison.Ordinal) => "请解压后预览。",
        NotSupportedException when FileFormats.IsWebBook(location.FilePath)
            && error.Message.Contains("DRM", StringComparison.Ordinal) => error.Message,
        NotSupportedException => "暂不支持此格式。",
        InvalidDataException when ArchiveHealth.DamagedMember(location.FilePath) is not null => "当前压缩包已损坏",
        InvalidDataException or ArgumentException when FileFormats.IsEpub(location.FilePath) => "EPUB 内容无法解析。",
        InvalidDataException or ArgumentException when location.DocumentPageIndex is not null => "文档页面无法解析。",
        InvalidDataException or ArgumentException => "图片无法解析。",
        IOException or UnauthorizedAccessException or System.Security.SecurityException => AccessReason(error),
        _ => "文件读取失败。"
    };
    public static bool IsReadFailure(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.SecurityException
        or NotSupportedException or ArgumentException or OutOfMemoryException;
}
