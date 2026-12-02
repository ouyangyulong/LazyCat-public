using System.Runtime.InteropServices;
using ShellItem = LazyCat.Services.PlatformTrashService.Windows.IShellItem;
using ShellSink = LazyCat.Services.PlatformTrashService.Windows.ISink;

internal static partial class Program
{
    // Only the fixture callbacks are slowed: all UI and file operations are Windows Shell's.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void ProbeDirectShell(string fixture, bool move)
    {
        var source = Directory.CreateDirectory(Path.Combine(fixture, "source")).FullName;
        var destination = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "LazyCat-native-ui-" + Guid.NewGuid().ToString("N"))).FullName;
        var paths = Enumerable.Range(0, 600).Select(i => Path.Combine(source, $"sample-{i:D4}.bin")).ToArray();
        foreach (var path in paths) File.WriteAllBytes(path, new byte[4096]);
        var windows = typeof(LazyCat.Services.PlatformTrashService.Windows);
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var operation = windows.GetMethod("Operation", flags)!.Invoke(null, [0x2200u])!;
        var type = windows.GetNestedType("IFileOperation", System.Reflection.BindingFlags.NonPublic)!;
        object? Call(string name, params object?[] arguments)
        {
            var result = type.GetMethod(name)!.Invoke(operation, arguments);
            Marshal.ThrowExceptionForHR((int)result!); return result;
        }
        var items = new List<ShellItem>();
        var sink = new DirectShellProbeSink();
        try
        {
            Call("Advise", sink, 0u);
            var target = (ShellItem)windows.GetMethod("Item", flags)!.Invoke(null, [destination])!; items.Add(target);
            foreach (var path in paths)
            {
                var item = (ShellItem)windows.GetMethod("Item", flags)!.Invoke(null, [path])!; items.Add(item);
                Call(move ? "MoveItem" : "CopyItem", item, target, Path.GetFileName(path), null);
            }
            Console.WriteLine($"DIRECT SHELL {(move ? "MOVE" : "COPY")}: {source} -> {destination}"); Console.Out.Flush();
            var result = (int)type.GetMethod("PerformOperations")!.Invoke(operation, null)!;
            Console.WriteLine($"DIRECT SHELL RESULT hr=0x{result:X8}; callbacks={sink.Completed}; target={Directory.GetFiles(destination).Length}; source={Directory.GetFiles(source).Length}");
            Check(paths.All(path =>
            {
                var targetPath = Path.Combine(destination, Path.GetFileName(path));
                return (move ? File.Exists(path) != File.Exists(targetPath) : File.Exists(path))
                    && (!File.Exists(targetPath) || new FileInfo(targetPath).Length == 4096);
            }), "Native UI completion/cancellation retains every generated file at its valid source or destination");
        }
        finally
        {
            foreach (var item in items) Marshal.FinalReleaseComObject(item);
            Marshal.FinalReleaseComObject(operation);
            foreach (var path in paths)
            {
                if (File.Exists(path)) File.Delete(path);
                var target = Path.Combine(destination, Path.GetFileName(path)); if (File.Exists(target)) File.Delete(target);
            }
            if (!Directory.EnumerateFileSystemEntries(destination).Any()) Directory.Delete(destination);
        }
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class DirectShellProbeSink : ShellSink
    {
        public int Completed;
        private int After(int result) { Interlocked.Increment(ref Completed); Thread.Sleep(300); return 0; }
        public int StartOperations() => 0;
        public int FinishOperations(int r) => 0;
        public int PreRenameItem(uint f, ShellItem i, string n) => 0;
        public int PostRenameItem(uint f, ShellItem i, string n, int r, ShellItem? c) => 0;
        public int PreMoveItem(uint f, ShellItem i, ShellItem d, string n) => 0;
        public int PostMoveItem(uint f, ShellItem i, ShellItem d, string n, int r, ShellItem? c) => After(r);
        public int PreCopyItem(uint f, ShellItem i, ShellItem d, string n) => 0;
        public int PostCopyItem(uint f, ShellItem i, ShellItem d, string n, int r, ShellItem? c) => After(r);
        public int PreDeleteItem(uint f, ShellItem i) => 0;
        public int PostDeleteItem(uint f, ShellItem i, int r, ShellItem? c) => 0;
        public int PreNewItem(uint f, ShellItem d, string n) => 0;
        public int PostNewItem(uint f, ShellItem d, string n, string t, uint a, int r, ShellItem? c) => 0;
        public int UpdateProgress(uint t, uint c) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}
