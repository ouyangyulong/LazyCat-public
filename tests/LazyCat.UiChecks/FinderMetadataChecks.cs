using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using LazyCat.Core;
using LazyCat.Services;

internal sealed partial class FinderTransferProbe
{
    private static string Tool(string tool, params string[] args)
    {
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd(); var error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(10000) || process.ExitCode != 0) throw new IOException(tool + ": " + error);
        return output.Trim();
    }
    private static void Attribute(string path, string name, byte[] value) => Tool("/usr/bin/xattr", "-wx", name, Convert.ToHexString(value), path);
    private static string Attribute(string path, string name) => Tool("/usr/bin/xattr", "-px", name, path).Replace(" ", "").Replace("\n", "");
    private static void Decorate(string path, bool directory)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        File.SetUnixFileMode(path, directory ? (UnixFileMode)0x1e8 : (UnixFileMode)0x1a0); // 0750 / 0640
        Tool("/bin/chmod", "+a", $"user:{Environment.UserName} allow read,readattr,readextattr,readsecurity", path);
        Attribute(path, "com.lazycat.closeout", Encoding.UTF8.GetBytes("LazyCat metadata 中文 ' fixture"));
        Attribute(path, "com.apple.metadata:_kMDItemUserTags", Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><plist version=\"1.0\"><array><string>Book验证\n2</string></array></plist>"));
        var finder = new byte[32]; finder[9] = 4; Attribute(path, "com.apple.FinderInfo", finder);
        if (!directory) Attribute(path, "com.apple.ResourceFork", Encoding.UTF8.GetBytes(new string('R', 4096)));
    }
    private static Dictionary<string, string> Snapshot(string root)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var result = new Dictionary<string, string>();
        void Read(string path)
        {
            var key = Path.GetRelativePath(root, path);
            var info = Directory.Exists(path) ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path);
            if (info.LinkTarget is { } link) { result[key] = "link:" + link; return; }
            result[key + ":mode"] = File.GetUnixFileMode(path).ToString();
            result[key + ":acl"] = string.Join('\n', Tool("/bin/ls", "-lde", path).Split('\n').Skip(1));
            foreach (var name in new[] { "com.lazycat.closeout", "com.apple.metadata:_kMDItemUserTags", "com.apple.FinderInfo" })
                result[key + ":" + name] = Attribute(path, name);
            if (info is DirectoryInfo directory)
                foreach (var child in directory.EnumerateFileSystemInfos()) Read(child.FullName);
            else
            {
                result[key + ":hash"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
                result[key + ":fork"] = Attribute(path, "com.apple.ResourceFork");
            }
        }
        Read(root); return result;
    }
    private static void Verify(string path, Dictionary<string, string> expected, string scenario)
    {
        var actual = Snapshot(path);
        var failures = expected.Keys.Union(actual.Keys).Where(key => !expected.TryGetValue(key, out var a) || !actual.TryGetValue(key, out var b) || a != b).ToArray();
        if (failures.Length > 0) throw new IOException(scenario + " metadata mismatch: " + string.Join(", ", failures));
        Console.WriteLine($"PASS: {scenario} preserves content hashes, permissions, ACL, tags, xattrs, resource forks and links ({actual.Count} fields)");
    }
    private static string CreateMetadataFixture(string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Fixture, name)).FullName;
        var file = Path.Combine(folder, "中文 ' file.bin"); File.WriteAllBytes(file, Enumerable.Range(0, 65536).Select(i => (byte)i).ToArray());
        var hidden = Path.Combine(folder, ".hidden"); File.WriteAllText(hidden, "generated hidden metadata fixture");
        var empty = Directory.CreateDirectory(Path.Combine(folder, "empty")).FullName;
        Decorate(file, false); Decorate(hidden, false); Decorate(empty, true); Decorate(folder, true);
        File.CreateSymbolicLink(Path.Combine(folder, "relative-link"), Path.GetFileName(file));
        return folder;
    }
    private static async Task CheckMetadataAsync()
    {
        var engine = new FileTransfer();
        var localTarget = Directory.CreateDirectory(Path.Combine(Fixture, "local-target")).FullName;
        foreach (var (label, target, move) in new[] { ("same-volume copy", localTarget, false), ("same-volume move", localTarget, true),
            ("cross-volume copy", TargetRoot, false), ("cross-volume move", TargetRoot, true) })
        {
            var source = CreateMetadataFixture("LazyCat-metadata-" + Guid.NewGuid().ToString("N"));
            var before = Snapshot(source);
            var result = await engine.RunAsync([ContentLocation.Local(source)], target, move, default).WaitAsync(TimeSpan.FromMinutes(2));
            if (result.Completed.Count != 1 || result.ErrorCount != 0 || result.Cancelled) throw new IOException(label + ": " + string.Join("; ", result.Errors));
            Verify(result.Entries.Single().Destination, before, label);
            if (move && Directory.Exists(source)) throw new IOException(label + " retained the source");
            if (!move) Verify(source, before, label + " source unchanged");
        }
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var untouched = CreateMetadataFixture("LazyCat-metadata-cancel-" + Guid.NewGuid().ToString("N")); var original = Snapshot(untouched);
        try { await engine.RunAsync([ContentLocation.Local(untouched)], localTarget, true, cancelled.Token); throw new IOException("Cancelled move executed"); }
        catch (OperationCanceledException) { Verify(untouched, original, "cancelled move source"); }
        var descendantRejected = false;
        try { await engine.RunAsync([ContentLocation.Local(untouched)], Path.Combine(untouched, "empty"), true, default); }
        catch (IOException) { descendantRejected = true; }
        if (!descendantRejected) throw new IOException("Descendant move executed");
        Verify(untouched, original, "rejected descendant move source");
        try { await engine.RunAsync([ContentLocation.Local(untouched)], Path.Combine(Fixture, "missing-target"), true, default); throw new IOException("Missing-target move executed"); }
        catch (DirectoryNotFoundException) { Verify(untouched, original, "missing-target move source"); }
    }
}
