using System.Collections.Concurrent;
using ICSharpCode.SharpZipLib.Zip;

namespace LazyCat.Core;

// Session-only credentials, invalidated when the physical archive changes. Never serialized.
public static class ZipPasswords
{
    private sealed record Credential(long Length, DateTime Modified, string Password);
    private static readonly ConcurrentDictionary<string, Credential> credentials = new(FileOrdering.PathComparer);
    public static void Clear() => credentials.Clear();
    public static string? Get(string path)
    {
        var info = new FileInfo(path);
        if (credentials.TryGetValue(info.FullName, out var value)
            && info.Length == value.Length && info.LastWriteTimeUtc == value.Modified) return value.Password;
        credentials.TryRemove(info.FullName, out _);
        return null;
    }

    public static Task<bool> NeedsPasswordAsync(string path, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (Get(path) is not null) return false;
        using var file = BackgroundFileRead.Open(path);
        using var zip = new System.IO.Compression.ZipArchive(file);
        return zip.Entries.Any(entry => entry.IsEncrypted);
    }, token);

    public static Task UnlockAsync(string path, string password, CancellationToken token) => Task.Run(async () =>
    {
        var info = new FileInfo(path);
        var length = info.Length;
        var modified = info.LastWriteTimeUtc;
        using var file = BackgroundFileRead.Open(path);
        using var zip = new System.IO.Compression.ZipArchive(file);
        var entry = zip.Entries.Where(entry => entry.IsEncrypted).OrderBy(entry => entry.Length).FirstOrDefault();
        if (entry is null) return;
        using var verified = await ReadAsync(path, zip.Entries.IndexOf(entry), password, token);
        token.ThrowIfCancellationRequested();
        info.Refresh();
        if (info.Length != length || info.LastWriteTimeUtc != modified) throw new IOException("压缩包已改变，请重新打开。");
        if (credentials.Count >= 100) credentials.Clear();
        credentials[info.FullName] = new(length, modified, password);
    }, token);

    public static async Task<Stream> ReadAsync(string path, int index, string password, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = BackgroundFileRead.Open(path);
        // Filename code-page registration must not change the password's byte encoding.
        var codec = StringCodec.FromEncoding(System.Text.Encoding.UTF8).WithZipCryptoEncoding(System.Text.Encoding.UTF8);
        using var zip = new ZipFile(file, false, codec) { Password = password };
        var entry = zip[index];
        if (entry.Size < 0 || entry.Size > ZipContentSource.MaxMemberBytes)
            throw new NotSupportedException("ZIP 单个条目超过 128 MiB 或大小未知，无法在内存中读取。");
        var result = new SegmentedMemoryStream();
        try
        {
            using var input = zip.GetInputStream(entry);
            var buffer = new byte[81920];
            var crc = new ICSharpCode.SharpZipLib.Checksum.Crc32();
            int read;
            while ((read = await input.ReadAsync(buffer, token)) > 0)
            {
                if (result.Length + read > entry.Size || result.Length + read > ZipContentSource.MaxMemberBytes)
                    throw new InvalidDataException("ZIP 条目实际大小与索引不符或超过读取限制。");
                crc.Update(new ArraySegment<byte>(buffer, 0, read));
                await result.WriteAsync(buffer.AsMemory(0, read), token);
            }
            if (result.Length != entry.Size) throw new ZipException("ZIP 条目不完整。");
            // WinZip AES AE-2 uses authentication rather than a stored CRC.
            if (!(entry.AESKeySize > 0 && entry.Crc == 0) && crc.Value != entry.Crc)
                throw new ZipException("ZIP 条目校验失败。");
            result.Position = 0;
            return result;
        }
        catch (ZipException ex) when (ex.Message.StartsWith("AES Authentication Code does not match.", StringComparison.Ordinal))
        {
            result.Dispose();
            // AES password verification has succeeded; the authenticated ciphertext failed integrity checking.
            ArchiveHealth.Mark(new(path, entry.Name));
            throw new InvalidDataException("当前压缩包已损坏", ex);
        }
        catch (InvalidDataException ex)
        { result.Dispose(); throw new ArchiveDecryptionException(ex); }
        catch { result.Dispose(); throw; }
    }
}
