using LazyCat.Core;

internal static partial class Program
{
    private static void CheckWindowsCloudNative(string fixture)
    {
        var path = Path.Combine(fixture, "native-oplock.bin");
        File.WriteAllBytes(path, [42, 43, 44]);
        using (var overlapped = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.Asynchronous))
        {
            var bytes = new byte[2];
            Check(WindowsBackgroundRead.ReadProtected(overlapped, bytes, 1) == 2 && bytes.SequenceEqual(new byte[] { 43, 44 }),
                "Private-event overlapped reads preserve the requested offset and data without binding to the .NET completion port");
        }
        Check(!FileAvailability.Read(path).Managed, "The native handle fixture is an ordinary generated file, without sync-root registration");
        using (var guarded = WindowsBackgroundRead.OpenCloud(path))
        {
            try { _ = guarded.ReadByte(); Check(false, "Unverified cloud ranges must not be read"); }
            catch (IOException) { Check(true, "The real protected-handle bridge refuses data when Windows cannot prove local cloud ranges"); }
            using (var foreground = File.OpenRead(path))
                Check(foreground.ReadByte() == 42, "A foreground opener breaks the idle native background oplock without a sharing error");
            try { _ = guarded.ReadByte(); Check(false, "A broken cloud oplock must not publish data"); }
            catch (IOException) { Check(true, "The native protected-handle bridge refuses reads after an oplock break"); }
        }
        var asyncGuard = WindowsBackgroundRead.OpenCloud(path);
        Pump(asyncGuard.DisposeAsync().AsTask());
        using (var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(exclusive.Length == 3, "Asynchronous disposal releases the native protected handle before exclusive foreground access");
        Check(File.ReadAllBytes(path).SequenceEqual(new byte[] { 42, 43, 44 }), "The native handle test leaves generated source data unchanged");
    }
}
