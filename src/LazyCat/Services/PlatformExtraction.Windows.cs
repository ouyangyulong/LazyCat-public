using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LazyCat.Services;

public sealed partial class PlatformTrashService
{
    [SupportedOSPlatform("windows")]
    public static partial class Windows
    {
        internal static void CopyExtraction(IReadOnlyList<(string Source, string Destination)> entries,
            IntPtr owner, bool showDialogs, ExtractionConflict conflict, bool allowSkips,
            Action<string> guard, CancellationToken token)
        {
            uint flags = 0x0200 | 0x2000 | 0x0800;
            if (!showDialogs) flags |= 0x0004 | 0x0400 | 0x00100000;
            if (conflict == ExtractionConflict.KeepBoth) flags |= 0x0008 | 0x00200000;
            if (conflict == ExtractionConflict.Replace) flags |= 0x0010;
            var operation = Operation(flags);
            var sink = new ExtractionSink(guard, token);
            var items = new List<IShellItem>();
            uint cookie = 0;
            try
            {
                token.ThrowIfCancellationRequested();
                if (owner != IntPtr.Zero) Marshal.ThrowExceptionForHR(operation.SetOwnerWindow(owner));
                Marshal.ThrowExceptionForHR(operation.Advise(sink, out cookie));
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested(); guard(entry.Destination);
                    var source = Item(entry.Source); items.Add(source);
                    var destination = Item(Path.GetDirectoryName(entry.Destination)!); items.Add(destination);
                    Marshal.ThrowExceptionForHR(operation.CopyItem(source, destination, Path.GetFileName(entry.Destination), null));
                }
                var result = operation.PerformOperations();
                Marshal.ThrowExceptionForHR(operation.GetAnyOperationsAborted(out var aborted));
                token.ThrowIfCancellationRequested();
                if (sink.Error is not null) throw new IOException("系统提取未完成。", sink.Error);
                if (sink.Cancelled || result is unchecked((int)0x800704C7) or unchecked((int)0x80004004))
                    throw new OperationCanceledException("已取消系统提取。");
                Marshal.ThrowExceptionForHR(result);
                if (aborted || !allowSkips && sink.Skipped) throw new IOException("系统未完成全部所选内容。");
            }
            finally
            {
                if (cookie != 0) operation.Unadvise(cookie);
                foreach (var item in items) Marshal.FinalReleaseComObject(item);
                Marshal.FinalReleaseComObject(operation);
            }
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        public sealed class ExtractionSink(Action<string> guard, CancellationToken token) : ISink
        {
            public Exception? Error { get; private set; }
            public bool Cancelled { get; private set; }
            public bool Skipped { get; private set; }
            private int Check() => token.IsCancellationRequested ? unchecked((int)0x80004004) : 0;
            private void Result(int result)
            {
                if (result is unchecked((int)0x800704C7) or unchecked((int)0x80004004)
                    or unchecked((int)0x80270000) or unchecked((int)0x80270001)) Cancelled = true;
                else if (result < 0) Error ??= Marshal.GetExceptionForHR(result);
            }
            public int StartOperations() => Check();
            public int FinishOperations(int result) { Result(result); return 0; }
            public int PreCopyItem(uint flags, IShellItem item, IShellItem destination, string name)
            {
                if (Check() < 0) return Check();
                try
                {
                    destination.GetDisplayName(0x80058000, out var parent);
                    var target = Path.Combine(parent, name); guard(target);
                    return 0;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException)
                { Error ??= error; return unchecked((int)0x80004004); }
            }
            public int PostCopyItem(uint f, IShellItem i, IShellItem d, string n, int result, IShellItem? created)
            {
                Result(result);
                if (result >= 0 && created is null) Skipped = true;
                return 0;
            }
            public int PreRenameItem(uint f, IShellItem i, string n) => Check();
            public int PostRenameItem(uint f, IShellItem i, string n, int r, IShellItem? c) => 0;
            public int PreMoveItem(uint f, IShellItem i, IShellItem d, string n) => Check();
            public int PostMoveItem(uint f, IShellItem i, IShellItem d, string n, int r, IShellItem? c) => 0;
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
