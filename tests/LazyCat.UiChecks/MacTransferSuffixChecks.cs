using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckMacTransferSuffixes(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "mac-suffixes")).FullName;
        var source = Directory.CreateDirectory(Path.Combine(area, "source")).FullName;
        var destination = Directory.CreateDirectory(Path.Combine(area, "destination")).FullName;
        // This suite checks the explicit noninteractive compatibility backend.
        // Finder's own collision UI and names are covered by FinderTransferProbe.
        var engine = new FileTransfer(showNativeDialogs: false);
        TransferReport Run(string path, bool move = false)
        {
            var task = engine.RunAsync([ContentLocation.Local(path)], destination, move, default);
            Pump(task); return task.Result;
        }
        foreach (var name in new[] { "图片 日本語 😀.jpg", "no-extension", ".hidden", "目录.with.dot" })
        {
            var folder = name == "目录.with.dot";
            var path = Path.Combine(source, name); var old = Path.Combine(destination, name);
            if (folder)
            {
                Directory.CreateDirectory(path); File.WriteAllText(Path.Combine(path, "inside.txt"), "new");
                Directory.CreateDirectory(Path.Combine(path, "empty"));
                Directory.CreateDirectory(old); File.WriteAllText(Path.Combine(old, "existing.txt"), "old");
            }
            else { File.WriteAllText(path, "new"); File.WriteAllText(old, "old"); }
            var first = Run(path); var second = Run(path);
            var extension = folder || name.StartsWith('.') ? "" : Path.GetExtension(name);
            var stem = name[..^extension.Length];
            var copied = Path.Combine(destination, stem + "_副本" + extension);
            var copied2 = Path.Combine(destination, stem + "_副本2" + extension);
            Check(first.Completed.Count == 1 && second.Completed.Count == 1 && first.ErrorCount == 0 && second.ErrorCount == 0
                && first.Entries.Single().Destination == copied && second.Entries.Single().Destination == copied2,
                "Suffixes preserve extensions, hidden names, Unicode and dotted folder names: " + name);
            Check(folder ? File.ReadAllText(Path.Combine(old, "existing.txt")) == "old"
                    && File.ReadAllText(Path.Combine(copied2, "inside.txt")) == "new" && Directory.Exists(Path.Combine(copied2, "empty"))
                : File.ReadAllText(old) == "old" && File.ReadAllText(copied) == "new" && File.ReadAllText(copied2) == "new",
                "Suffixed copying preserves the original target and complete selected content: " + name);
            var moved = Run(path, true);
            var movedPath = Path.Combine(destination, stem + "_副本3" + extension);
            Check(moved.Completed.Count == 1 && moved.ErrorCount == 0 && !File.Exists(path) && !Directory.Exists(path)
                && moved.Changes.Single(change => !change.IsCopy).After == movedPath && moved.Entries.Single().Destination == movedPath,
                "Suffixed moving records the actual root path and deletes only the successful source: " + name);
        }
        var fileAgainstFolder = Path.Combine(source, "type-collision.txt"); File.WriteAllText(fileAgainstFolder, "file");
        Directory.CreateDirectory(Path.Combine(destination, "type-collision.txt"));
        var fileResult = Run(fileAgainstFolder, true);
        Check(fileResult.Completed.Count == 1 && Directory.Exists(Path.Combine(destination, "type-collision.txt"))
            && File.ReadAllText(Path.Combine(destination, "type-collision_副本.txt")) == "file",
            "A moved file never replaces an existing directory");
        var folderAgainstFile = Directory.CreateDirectory(Path.Combine(source, "type-folder")).FullName;
        File.WriteAllText(Path.Combine(folderAgainstFile, "inside.txt"), "folder"); File.WriteAllText(Path.Combine(destination, "type-folder"), "old file");
        var folderResult = Run(folderAgainstFile, true);
        Check(folderResult.Completed.Count == 1 && File.ReadAllText(Path.Combine(destination, "type-folder")) == "old file"
            && File.ReadAllText(Path.Combine(destination, "type-folder_副本", "inside.txt")) == "folder",
            "A moved directory never replaces an existing file");
        var linkSource = Path.Combine(source, "link.txt"); File.WriteAllText(linkSource, "source");
        var dangling = Path.Combine(destination, "link.txt"); File.CreateSymbolicLink(dangling, Path.Combine(area, "missing"));
        var linkResult = Run(linkSource);
        Check(linkResult.Completed.Count == 1 && new FileInfo(dangling).LinkTarget is not null
            && File.ReadAllText(Path.Combine(destination, "link_副本.txt")) == "source",
            "A dangling target symlink remains intact and receives no copied bytes");
        var shared = Path.Combine(source, "parallel.txt"); File.WriteAllText(shared, "parallel payload");
        File.WriteAllText(Path.Combine(destination, "parallel.txt"), "old");
        var parallel = Enumerable.Range(0, 8).Select(_ => engine.RunAsync([ContentLocation.Local(shared)], destination, false, default)).ToArray();
        Pump(Task.WhenAll(parallel));
        Check(parallel.All(task => task.Result.Completed.Count == 1 && task.Result.ErrorCount == 0)
            && parallel.Select(task => task.Result.Entries.Single().Destination).Distinct().Count() == 8
            && File.ReadAllText(Path.Combine(destination, "parallel.txt")) == "old"
            && parallel.All(task => File.ReadAllText(task.Result.Entries.Single().Destination) == "parallel payload"),
            "Concurrent copies reserve distinct suffixes without overwriting or publishing incomplete payloads");
        var movers = Enumerable.Range(0, 8).Select(index =>
        {
            var dir = Directory.CreateDirectory(Path.Combine(area, "move-" + index)).FullName;
            var path = Directory.CreateDirectory(Path.Combine(dir, "parallel-folder")).FullName;
            File.WriteAllText(Path.Combine(path, "inside.txt"), "move " + index);
            return (Path: path, Task: engine.RunAsync([ContentLocation.Local(path)], destination, true, default));
        }).ToArray();
        Pump(Task.WhenAll(movers.Select(item => item.Task)));
        Check(movers.All(item => item.Task.Result.Completed.Count == 1 && item.Task.Result.ErrorCount == 0 && !Directory.Exists(item.Path))
            && movers.Select(item => item.Task.Result.Entries.Single().Destination).Distinct().Count() == 8
            && movers.Select(item => File.ReadAllText(Path.Combine(item.Task.Result.Entries.Single().Destination, "inside.txt"))).Distinct().Count() == 8,
            "Concurrent directory moves atomically refuse occupied names and preserve all eight payloads");
        var broken = Directory.CreateDirectory(Path.Combine(source, "partial-folder")).FullName;
        File.CreateSymbolicLink(Path.Combine(broken, "unsupported-link"), shared);
        Directory.CreateDirectory(Path.Combine(destination, "partial-folder"));
        File.WriteAllText(Path.Combine(destination, "partial-folder", "untouched.txt"), "old");
        var brokenResult = Run(broken);
        Check(brokenResult.Completed.Count == 0 && brokenResult.ErrorCount == 1
            && brokenResult.Changes.Single().After == Path.Combine(destination, "partial-folder_副本")
            && File.ReadAllText(Path.Combine(destination, "partial-folder", "untouched.txt")) == "old" && Directory.Exists(broken),
            "A genuine partial copy failure reports its suffixed root while preserving the existing target and source");
        CheckMacCrossVolumeSuffixes(area);
    }

    private static void CheckMacCrossVolumeSuffixes(string fixture)
    {
        var volume = Environment.GetEnvironmentVariable("LAZYCAT_TEST_TRANSFER_OTHER_VOLUME");
        if (volume is null) { Console.WriteLine("SKIP: set LAZYCAT_TEST_TRANSFER_OTHER_VOLUME to validate real cross-volume suffix transfers"); return; }
        var destination = Directory.CreateDirectory(Path.Combine(volume, "LazyCat-suffix-" + Guid.NewGuid().ToString("N"))).FullName;
        var source = Directory.CreateDirectory(Path.Combine(fixture, "cross-volume-source")).FullName;
        var file = Path.Combine(source, "cross.txt"); File.WriteAllText(file, "cross-volume payload");
        var folder = Directory.CreateDirectory(Path.Combine(source, "cross.folder")).FullName;
        File.WriteAllText(Path.Combine(folder, "inside.txt"), "inside payload"); Directory.CreateDirectory(Path.Combine(folder, "empty"));
        File.WriteAllText(Path.Combine(destination, "cross.txt"), "old file");
        Directory.CreateDirectory(Path.Combine(destination, "cross.folder")); File.WriteAllText(Path.Combine(destination, "cross.folder", "old.txt"), "old folder");
        var engine = new FileTransfer(showNativeDialogs: false);
        var copy = engine.RunAsync([ContentLocation.Local(file), ContentLocation.Local(folder)], destination, false, default); Pump(copy);
        Check(copy.Result.Completed.Count == 2 && copy.Result.ErrorCount == 0 && File.Exists(file) && Directory.Exists(folder)
            && File.ReadAllText(Path.Combine(destination, "cross_副本.txt")) == "cross-volume payload"
            && File.ReadAllText(Path.Combine(destination, "cross.folder_副本", "inside.txt")) == "inside payload",
            "Real cross-volume copies use suffixes and preserve both sources");
        var move = engine.RunAsync([ContentLocation.Local(file), ContentLocation.Local(folder)], destination, true, default,
            watchedPaths: [Path.Combine(folder, "inside.txt")]); Pump(move);
        Check(move.Result.Completed.Count == 2 && move.Result.ErrorCount == 0 && !File.Exists(file) && !Directory.Exists(folder)
            && File.ReadAllText(Path.Combine(destination, "cross_副本2.txt")) == "cross-volume payload"
            && File.ReadAllText(Path.Combine(destination, "cross.folder_副本2", "inside.txt")) == "inside payload"
            && Directory.Exists(Path.Combine(destination, "cross.folder_副本2", "empty")),
            "Real cross-volume moves finish streaming into suffixed destinations before removing complete sources");
        Check(move.Result.Changes.Where(change => !change.IsCopy).Count() == 2
            && move.Result.Entries.All(entry => entry.Destination.Contains("_副本2", StringComparison.Ordinal))
            && File.ReadAllText(Path.Combine(destination, "cross.txt")) == "old file"
            && File.ReadAllText(Path.Combine(destination, "cross.folder", "old.txt")) == "old folder",
            "Cross-volume actual root rewrites coalesce moved descendants and retain existing target data");
    }
}
