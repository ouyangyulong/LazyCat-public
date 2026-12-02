using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LazyCat.Core;

namespace LazyCat.Services;

public sealed partial class PlatformTrashService
{
    [SupportedOSPlatform("windows")]
    public static partial class Windows
    {
        public static TransferReport Transfer(IReadOnlyList<TransferEntry> entries, bool move, bool showDialogs,
            IntPtr owner, IReadOnlyList<string> watched, CancellationToken token)
        {
            var report = new TransferReport(entries, watched);
            var operation = Operation(0x0200u | 0x2000u | (showDialogs ? 0u : 0x0004u | 0x0400u | 0x00100000u));
            var sink = new TransferSink(report, move, token);
            var items = new List<IShellItem>();
            uint cookie = 0;
            try
            {
                if (owner != IntPtr.Zero) Marshal.ThrowExceptionForHR(operation.SetOwnerWindow(owner));
                Marshal.ThrowExceptionForHR(operation.Advise(sink, out cookie));
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (!showDialogs && (File.Exists(entry.Destination) || Directory.Exists(entry.Destination)))
                    { report.Error(entry.Source, "目标已存在，未覆盖。"); continue; }
                    var source = Item(entry.Source); items.Add(source);
                    var destination = Item(Path.GetDirectoryName(entry.Destination)!); items.Add(destination);
                    Marshal.ThrowExceptionForHR(move ? operation.MoveItem(source, destination, Path.GetFileName(entry.Destination), null)
                        : operation.CopyItem(source, destination, Path.GetFileName(entry.Destination), null));
                }
                var result = operation.PerformOperations();
                Marshal.ThrowExceptionForHR(operation.GetAnyOperationsAborted(out var aborted));
                report.Cancelled = token.IsCancellationRequested || sink.UserCancelled
                    || result is unchecked((int)0x800704C7) or unchecked((int)0x80004004)
                    || aborted && report.ErrorCount == 0;
                if (result < 0 && !report.Cancelled) report.Error("系统文件操作", Marshal.GetExceptionForHR(result)?.Message ?? $"0x{result:X8}");
            }
            catch (OperationCanceledException) { report.Cancelled = true; }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or NotImplementedException)
            { report.Error("系统文件操作", ex.Message); }
            finally
            {
                if (cookie != 0) operation.Unadvise(cookie);
                foreach (var item in items) Marshal.FinalReleaseComObject(item);
                Marshal.FinalReleaseComObject(operation);
            }
            // Cross-volume callbacks can run before Shell removes the copied
            // source directory. Finalize path rewrites only after PerformOperations.
            foreach (var change in sink.PendingMoves.Values.OrderByDescending(change => change.Before.Length))
            {
                if (File.Exists(change.Before) || Directory.Exists(change.Before)
                    || !(File.Exists(change.After) || Directory.Exists(change.After))) continue;
                report.Record(change);
                if (report.RootFor(change.Before) is { } root && FileOrdering.PathComparer.Equals(root.Source, change.Before))
                    report.Completed.Add(change.Before);
            }
            // A directory can complete its parent callback while one of its
            // descendants was skipped. Never count that root as fully completed.
            foreach (var root in sink.IncompleteRoots) report.Completed.Remove(root);
            return report;
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        public sealed class TransferSink(TransferReport report, bool move, CancellationToken token) : ISink
        {
            public HashSet<string> IncompleteRoots { get; } = new(FileOrdering.PathComparer);
            public Dictionary<string, FileChange> PendingMoves { get; } = new(FileOrdering.PathComparer);
            public bool UserCancelled { get; private set; }
            private void CheckResult(int result)
            {
                if (result is unchecked((int)0x800704C7) or unchecked((int)0x80004004)
                    or unchecked((int)0x80270000) or unchecked((int)0x80270001)) UserCancelled = true;
            }
            private int Check() => token.IsCancellationRequested ? unchecked((int)0x80004004) : 0;
            private int After(IShellItem source, int result, IShellItem? created)
            {
                CheckResult(result);
                try
                {
                    source.GetDisplayName(0x80058000, out var before);
                    before = FileTransfer.Normalize(before);
                    var root = report.RootFor(before);
                    if (root is null) return 0;
                    if (result < 0 || created is null)
                    {
                        IncompleteRoots.Add(root.Source);
                        report.Error(before, result < 0 ? Marshal.GetExceptionForHR(result)?.Message ?? $"0x{result:X8}" : "已跳过或未完成。");
                        return 0;
                    }
                    created.GetDisplayName(0x80058000, out var after);
                    after = FileTransfer.Normalize(after);
                    // Shell decides the name (including Keep Both and merged folders).
                    // Record its actual root so copy results and subsequent path updates agree.
                    var actualRoot = after;
                    if (!FileOrdering.PathComparer.Equals(before, root.Source))
                        foreach (var _ in Path.GetRelativePath(root.Source, before).Split(Path.DirectorySeparatorChar))
                            actualRoot = Path.GetDirectoryName(actualRoot)!;
                    report.Retarget(root.Source, actualRoot);
                    // Skipped/partially merged source folders must retain their
                    // paths. Successful child callbacks update only affected references.
                    var directory = Directory.Exists(after);
                    report.Record(new(before, after, directory, true));
                    if (move && report.TracksMove(before)) PendingMoves[before] = new(before, after, directory);
                    if (FileOrdering.PathComparer.Equals(before, root.Source)
                        && !move) report.Completed.Add(before);
                }
                catch (Exception ex) { report.Error("系统文件操作结果", ex.Message); }
                return 0;
            }
            public int StartOperations() => Check();
            public int FinishOperations(int result) { CheckResult(result); return 0; }
            public int PreRenameItem(uint f, IShellItem i, string n) => Check();
            public int PostRenameItem(uint f, IShellItem i, string n, int r, IShellItem? c) => 0;
            public int PreMoveItem(uint f, IShellItem i, IShellItem d, string n) => Check();
            public int PostMoveItem(uint f, IShellItem i, IShellItem d, string n, int r, IShellItem? c) => After(i, r, c);
            public int PreCopyItem(uint f, IShellItem i, IShellItem d, string n) => Check();
            public int PostCopyItem(uint f, IShellItem i, IShellItem d, string n, int r, IShellItem? c) => After(i, r, c);
            public int PreDeleteItem(uint f, IShellItem i) => Check();
            public int PostDeleteItem(uint f, IShellItem i, int r, IShellItem? c) => 0;
            public int PreNewItem(uint f, IShellItem d, string n) => Check();
            public int PostNewItem(uint f, IShellItem d, string n, string t, uint a, int r, IShellItem? c) => 0;
            public int UpdateProgress(uint total, uint completed) => Check();
            public int ResetTimer() => 0;
            public int PauseTimer() => 0;
            public int ResumeTimer() => 0;
        }
    }
}
