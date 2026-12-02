using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LazyCat.Services;

internal sealed class NativeRenameException(Exception inner) : IOException("系统重命名已取消或未完成。", inner);
internal sealed class NativeRecycleException(Exception inner) : IOException("系统删除已取消或未完成。", inner);

public sealed partial class PlatformTrashService(bool nativeErrorDialogs = true) : ITrashService
{
    public IntPtr OwnerWindow { get; set; }
    public Task RecycleAsync(string path, CancellationToken token)
    {
        if (OperatingSystem.IsWindows()) return Windows.Run(() =>
        { if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException(); Windows.Recycle(path, nativeErrorDialogs, OwnerWindow); return true; }, token);
        if (OperatingSystem.IsMacOS()) return Task.Run(() =>
        { if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException(); token.ThrowIfCancellationRequested(); Mac.Recycle(path); }, token);
        throw new NotSupportedException("当前平台尚未实现回收站；未删除目标。");
    }
    [SupportedOSPlatform("windows")]
    public static partial class Windows
    {
        public static Task<T> Run<T>(Func<T> action, CancellationToken token)
        {
            var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try { token.ThrowIfCancellationRequested(); result.SetResult(action()); }
                catch (OperationCanceledException) { result.SetCanceled(token); }
                catch (Exception ex) { result.SetException(ex); }
            }) { IsBackground = true, Name = "LazyCat recycle operation" };
            thread.SetApartmentState(ApartmentState.STA); thread.Start(); return result.Task;
        }
        private static IShellItem Item(string path)
        {
            var id = typeof(IShellItem).GUID;
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out var item));
            return item;
        }
        private static IFileOperation Operation(uint flags = 0x00080000 | 0x00100000 | 0x20000000 | 0x00000400 | 0x00000004 | 0x00004000)
        {
            var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), true)!)!;
            // Recycle explicitly; stop on failures and retain the OS undo record. No permanent-delete fallback.
            Marshal.ThrowExceptionForHR(operation.SetOperationFlags(flags));
            return operation;
        }
        private static void Perform(IFileOperation operation, Sink sink)
        {
            var result = operation.PerformOperations();
            Marshal.ThrowExceptionForHR(sink.Result);
            Marshal.ThrowExceptionForHR(result);
            Marshal.ThrowExceptionForHR(operation.GetAnyOperationsAborted(out var aborted));
            Marshal.ThrowExceptionForHR(sink.Result);
            if (aborted || !sink.Completed) throw new IOException("系统文件操作未完成，目标未被确认为成功处理。");
        }
        public static string Rename(string path, string name, bool resolveCollisions, bool showErrors = true, IntPtr owner = default)
        {
            var item = Item(path);
            IFileOperation? operation = null;
            try
            {
                // Shell chooses collision names and preserves extensions; no custom suffix algorithm.
                // Suppress the progress window, while allowing Shell error/retry UI.
                operation = Operation(0x00000004u | (showErrors ? 0u : 0x00000400u | 0x00100000u)
                    | (resolveCollisions ? 0x00000008u | 0x00200000u | 0x20000000u : 0));
                if (owner != IntPtr.Zero) Marshal.ThrowExceptionForHR(operation.SetOwnerWindow(owner));
                var sink = new Sink { ExactRename = !resolveCollisions };
                Marshal.ThrowExceptionForHR(operation.RenameItem(item, name, sink));
                try { Perform(operation, sink); }
                catch (Exception ex) when (showErrors && ex is COMException or IOException)
                { throw new NativeRenameException(ex); }
                return sink.Renamed ?? throw new IOException("系统未返回重命名后的路径。");
            }
            finally { Marshal.FinalReleaseComObject(item); if (operation is not null) Marshal.FinalReleaseComObject(operation); }
        }
        public static void Recycle(string path, bool showErrors = true, IntPtr owner = default)
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) throw new NotSupportedException("网络路径不提供可靠回收站，本轮不删除此目标。");
            var root = Path.GetPathRoot(path)!;
            if (new DriveInfo(root).DriveType != DriveType.Fixed) throw new NotSupportedException("本轮仅对本地固定磁盘使用回收站；未删除目标。");
            // No ordinary delete confirmation; Shell owns error details and retry/cancel.
            // The PreDeleteItem sink still rejects any permanent-delete fallback.
            var flags = 0x00080000u | 0x20000000u | 0x00000004u | 0x00000010u | 0x00004000u
                | (showErrors ? 0u : 0x00000400u | 0x00100000u);
            var item = Item(path); var operation = Operation(flags); var sink = new Sink();
            try
            {
                if (owner != IntPtr.Zero) Marshal.ThrowExceptionForHR(operation.SetOwnerWindow(owner));
                Marshal.ThrowExceptionForHR(operation.DeleteItem(item, sink));
                try { Perform(operation, sink); }
                catch (Exception ex) when (showErrors && ex is COMException or IOException or UnauthorizedAccessException)
                { throw new NativeRecycleException(ex); }
            }
            finally { Marshal.FinalReleaseComObject(item); Marshal.FinalReleaseComObject(operation); }
        }
        // Keep native declarations private and behind the OS guard.
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bind, ref Guid id, out IShellItem item);
        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellItem
        {
            void BindToHandler(IntPtr bind, ref Guid handler, ref Guid id, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint type, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }
        [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOperation
        {
            [PreserveSig] int Advise(ISink sink, out uint cookie);
            [PreserveSig] int Unadvise(uint cookie);
            [PreserveSig] int SetOperationFlags(uint flags);
            [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
            [PreserveSig] int SetProgressDialog(IntPtr dialog);
            [PreserveSig] int SetProperties(IntPtr properties);
            [PreserveSig] int SetOwnerWindow(IntPtr owner);
            [PreserveSig] int ApplyPropertiesToItem(IShellItem item);
            [PreserveSig] int ApplyPropertiesToItems(IntPtr items);
            [PreserveSig] int RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, ISink sink);
            [PreserveSig] int RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, ISink? sink);
            [PreserveSig] int MoveItems(IntPtr items, IShellItem destination);
            [PreserveSig] int CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, ISink? sink);
            [PreserveSig] int CopyItems(IntPtr items, IShellItem destination);
            [PreserveSig] int DeleteItem(IShellItem item, ISink sink);
            [PreserveSig] int DeleteItems(IntPtr items);
            [PreserveSig] int NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, ISink sink);
            [PreserveSig] int PerformOperations();
            [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
        }
        [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface ISink
        {
            [PreserveSig] int StartOperations();
            [PreserveSig] int FinishOperations(int result);
            [PreserveSig] int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
            [PreserveSig] int PreMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
            [PreserveSig] int PreCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
            [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
            [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created);
            [PreserveSig] int PreNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int result, IShellItem? created);
            [PreserveSig] int UpdateProgress(uint total, uint completed);
            [PreserveSig] int ResetTimer();
            [PreserveSig] int PauseTimer();
            [PreserveSig] int ResumeTimer();
        }
        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        public sealed class Sink : ISink
        {
            public int Result { get; private set; }
            public bool Completed { get; private set; }
            public string? Renamed { get; private set; }
            public bool ExactRename { get; init; }
            public int StartOperations() => 0;
            public int FinishOperations(int result) { if (result < 0) Result = result; return 0; }
            public int PreRenameItem(uint f, IShellItem i, string n) => ExactRename && (f & 3) != 0 ? unchecked((int)0x80070050) : 0;
            public int PostRenameItem(uint f, IShellItem i, string n, int r, IShellItem? c)
            {
                Result = r; Completed = true;
                if (r >= 0 && c is not null)
                {
                    try { c.GetDisplayName(0x80058000, out var path); Renamed = path; }
                    catch (Exception ex) { Result = ex.HResult; }
                }
                return 0;
            }
            public int PreMoveItem(uint f, IShellItem i, IShellItem d, string n) => (f & 3) != 0 ? unchecked((int)0x80070050) : 0;
            public int PostMoveItem(uint f, IShellItem i, IShellItem d, string n, int r, IShellItem? c) { Result = r; Completed = true; return 0; }
            public int PreCopyItem(uint f, IShellItem i, IShellItem d, string n) => 0;
            public int PostCopyItem(uint f, IShellItem i, IShellItem d, string n, int r, IShellItem? c) => 0;
            public int PreDeleteItem(uint f, IShellItem i) => (f & 0x80) != 0 ? 0 : unchecked((int)0x80004004);
            public int PostDeleteItem(uint f, IShellItem i, int r, IShellItem? c)
            {
                Result = r; Completed = true;
                return 0;
            }
            public int PreNewItem(uint f, IShellItem d, string n) => 0;
            public int PostNewItem(uint f, IShellItem d, string n, string t, uint a, int r, IShellItem? c) => 0;
            public int UpdateProgress(uint t, uint c) => 0;
            public int ResetTimer() => 0;
            public int PauseTimer() => 0;
            public int ResumeTimer() => 0;
        }
    }

    [SupportedOSPlatform("macos")]
    private static class Mac
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private static readonly IntPtr Foundation = NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
        public static void Recycle(string path)
        {
            _ = Foundation;
            var pool = objc_autoreleasePoolPush();
            try
            {
                var text = SendText(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), path);
                var url = SendArg(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), text);
                var manager = Send(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
                if (!Trash(manager, sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, out var result, out var error))
                {
                    var description = error == IntPtr.Zero ? IntPtr.Zero : Send(error, sel_registerName("localizedDescription"));
                    throw new IOException(description == IntPtr.Zero ? "无法移入废纸篓；未永久删除。" : Marshal.PtrToStringUTF8(Send(description, sel_registerName("UTF8String"))));
                }
            }
            finally { objc_autoreleasePoolPop(pool); }
        }
        [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr target, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendArg(IntPtr target, IntPtr selector, IntPtr arg);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendText(IntPtr target, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")][return: MarshalAs(UnmanagedType.I1)]
        private static extern bool Trash(IntPtr target, IntPtr selector, IntPtr url, out IntPtr result, out IntPtr error);
    }
}
