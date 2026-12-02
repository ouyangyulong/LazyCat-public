using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LazyCat.Core;

namespace LazyCat.Services;

// Finder owns the actual copy/move, its progress window and its Cancel action.
// Never kill Finder or substitute a streaming copy after a failed/uncertain reply.
[SupportedOSPlatform("macos")]
internal static class MacFinderTransfer
{
    public static int Permission(bool move, bool request = false)
    {
        _ = Foundation;
        var pool = objc_autoreleasePoolPush();
        try { return PermissionCore(Target(), move, request); }
        finally { objc_autoreleasePoolPop(pool); }
    }

    public static TransferReport Run(IReadOnlyList<TransferEntry> entries, bool move,
        IReadOnlyList<string>? watched, CancellationToken token)
    {
        _ = Foundation;
        var pool = objc_autoreleasePoolPush();
        var report = new TransferReport(entries, watched);
        try
        {
            token.ThrowIfCancellationRequested();
            var target = Target();
            var permission = PermissionCore(target, move, request: true);
            if (permission != 0)
            {
                report.Error("Finder", permission is -1743 or -1744
                    ? $"尚未获得控制访达的自动化权限。请在系统设置 → 隐私与安全性 → 自动化中允许启动{ProductIdentity.Name}的应用控制访达，然后重试。"
                    : $"无法连接 Finder（{permission}），未启动传输。");
                return report;
            }
            SendCommand(Event(target, Code("actv"), Code("misc")));
            foreach (var entry in entries)
            {
                if (token.IsCancellationRequested) { report.Cancelled = true; break; }
                try
                {
                    var sourceVersion = Version(entry.Source, entry.IsDirectory);
                    var command = Event(target, move ? Code("move") : Code("clon"));
                    Set(command, FileDescriptor(entry.Source), Code("----"));
                    Set(command, FileDescriptor(Path.GetDirectoryName(entry.Destination)!), Code("insh"));
                    // Omit replacing: Finder must never silently overwrite a collision.
                    var result = SendCommand(command);
                    if (result == IntPtr.Zero || (uint)Integer(result, Sel("descriptorType")) == Code("null")
                        || (uint)Integer(result, Sel("descriptorType")) == Code("list") && Integer(result, Sel("numberOfItems")) == 0)
                    { report.Cancelled = true; break; }
                    var actual = ResolvePath(target, result);
                    if (actual is null || !File.Exists(actual) && !Directory.Exists(actual))
                        throw new IOException("Finder 未返回可确认的实际目标；请检查 Finder 和目标位置，未将此项目记为完成。");
                    actual = FileTransfer.Normalize(actual);
                    if (!FileOrdering.PathComparer.Equals(Path.GetDirectoryName(actual), Path.GetDirectoryName(entry.Destination)))
                        throw new IOException("Finder 返回的目标不在所选文件夹中；未将此项目记为完成。");
                    // Finder can return a target reference after Stop, without error -128.
                    // A resumable destination is not a completed copy, even if it exists.
                    if (IsResumable(actual)) { report.Cancelled = true; break; }
                    if (File.Exists(entry.Source) || Directory.Exists(entry.Source))
                    {
                        if (!CompleteCopy(entry.Source, actual, token) || Version(entry.Source, entry.IsDirectory) != sourceVersion)
                            throw new IOException("Finder 传输已停止或内容尚未完整确认；保留源项目，请检查目标位置。");
                    }
                    report.Retarget(entry.Source, actual);
                    report.Record(new(entry.Source, actual, entry.IsDirectory, true));
                    if (move)
                    {
                        // Finder's scripted move between volumes follows drag semantics:
                        // it may copy and retain the original. Finish the requested cut
                        // only after verification, using Finder's recoverable Trash.
                        if (File.Exists(entry.Source) || Directory.Exists(entry.Source))
                        {
                            token.ThrowIfCancellationRequested();
                            if (Version(entry.Source, entry.IsDirectory) != sourceVersion)
                                throw new IOException("传输后源项目已改变，保留源项目；请检查源和目标位置。");
                            var remove = Event(target, Code("delo"));
                            Set(remove, FileDescriptor(entry.Source), Code("----"));
                            SendCommand(remove);
                        }
                        if (File.Exists(entry.Source) || Directory.Exists(entry.Source))
                            throw new IOException("Finder 尚未确认源项目已移走，请检查源和目标位置。");
                        report.Record(new(entry.Source, actual, entry.IsDirectory));
                    }
                    report.Completed.Add(entry.Source);
                }
                catch (FinderException error) when (error.Code == -128)
                { report.Cancelled = true; break; }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                { report.Cancelled = true; break; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    report.Error(entry.Source, error.Message);
                    // No replay after an error: Finder may have partially completed this item.
                    break;
                }
            }
            return report;
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    private readonly record struct SourceVersion(ulong FileSystem, ulong FileId, long Modified, long Length);
    private static SourceVersion Version(string path, bool directory)
    {
        var attributes = new AttributeList { Count = 5, Common = 0x02000004 }; // FSID + FILEID
        var identity = new byte[20];
        if (getattrlist(path, ref attributes, identity, (nuint)identity.Length, 1) != 0 || BitConverter.ToUInt32(identity, 0) != 20)
            throw new IOException("无法确认源项目身份；未移除源项目。");
        var file = directory ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path);
        return new(BitConverter.ToUInt64(identity, 4), BitConverter.ToUInt64(identity, 12),
            file.LastWriteTimeUtc.Ticks, file is FileInfo regular ? regular.Length : 0);
    }
    private static bool CompleteCopy(string source, string destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        FileSystemInfo original = Directory.Exists(source) ? new DirectoryInfo(source) : new FileInfo(source);
        if (original.LinkTarget is { } link)
            return new FileInfo(destination).LinkTarget == link;
        if (original is DirectoryInfo directory)
        {
            if (!Directory.Exists(destination)) return false;
            // Lazy traversal retains only the current depth, not an all-files index.
            foreach (var item in directory.EnumerateFileSystemInfos())
                if (!CompleteCopy(item.FullName, Path.Combine(destination, item.Name), token)) return false;
            return true;
        }
        var before = Version(source, false);
        if (!File.Exists(destination)) return false;
        var target = Version(destination, false);
        // Native Finder copies on APFS can round nanosecond timestamps across
        // .NET's 100 ns tick boundary. Allow at most 1 us on the destination;
        // the source identity and timestamp must still be exactly unchanged.
        return Math.Abs(target.Modified - before.Modified) <= 10 && target.Length == before.Length && Version(source, false) == before;
    }
    private static bool IsResumable(string path)
    {
        var result = getxattr(path, "com.apple.metadata:kMDItemResumableCopy", IntPtr.Zero, 0, 0, 0);
        if (result >= 0) return true;
        var error = Marshal.GetLastPInvokeError();
        if (error is 93 or 45) return false; // ENOATTR / ENOTSUP: still verify all destination metadata.
        throw new IOException($"无法确认 Finder 目标的完成状态（{error}），保留源项目。");
    }

    private sealed class FinderException(int code, string message) : IOException(message)
    { public int Code { get; } = code; }
    private static uint Code(string value) => (uint)value[0] << 24 | (uint)value[1] << 16 | (uint)value[2] << 8 | value[3];
    private static IntPtr Text(string value) => SendText(objc_getClass("NSString"), Sel("stringWithUTF8String:"), value);
    private static IntPtr Target() => Arg(objc_getClass("NSAppleEventDescriptor"), Sel("descriptorWithBundleIdentifier:"), Text("com.apple.finder"));
    private static IntPtr FileDescriptor(string path) => Arg(objc_getClass("NSAppleEventDescriptor"), Sel("descriptorWithFileURL:"),
        Arg(objc_getClass("NSURL"), Sel("fileURLWithPath:"), Text(path)));
    private static int PermissionCore(IntPtr target, bool move, bool request) =>
        AEDeterminePermissionToAutomateTarget(Send(target, Sel("aeDesc")), Code("core"), move ? Code("move") : Code("clon"), request);
    private static IntPtr Event(IntPtr target, uint command, uint? suite = null) => CreateEvent(objc_getClass("NSAppleEventDescriptor"),
        Sel("appleEventWithEventClass:eventID:targetDescriptor:returnID:transactionID:"), suite ?? Code("core"), command, target, -1, 0);
    private static void Set(IntPtr command, IntPtr value, uint keyword) => SetParam(command, Sel("setParamDescriptor:forKeyword:"), value, keyword);
    private static IntPtr Parameter(IntPtr value, string key) => GetParam(value, Sel("paramDescriptorForKeyword:"), Code(key));
    private static string? StringValue(IntPtr value) => value == IntPtr.Zero ? null
        : Marshal.PtrToStringUTF8(Send(Send(value, Sel("stringValue")), Sel("UTF8String")));
    private static IntPtr SendCommand(IntPtr command)
    {
        // Wait for the actual Finder reply, without the default two-minute timeout.
        // LazyCat's UI remains free; cancel the operation in Finder, not by abandoning this wait.
        var reply = SendEvent(command, Sel("sendEventWithOptions:timeout:error:"), 0x73, -2, out var error);
        var nativeError = error == IntPtr.Zero ? 0 : (int)Integer(error, Sel("code"));
        var replyError = reply == IntPtr.Zero ? 0 : (int)Integer(Parameter(reply, "errn"), Sel("int32Value"));
        var number = nativeError != 0 ? nativeError : replyError;
        System.Diagnostics.Trace.WriteLine($"Finder reply: nativeError={nativeError}; replyError={replyError}; hasReply={reply != IntPtr.Zero}");
        if (number != 0 || reply == IntPtr.Zero)
        {
            var message = reply == IntPtr.Zero
                ? Marshal.PtrToStringUTF8(Send(Send(error, Sel("localizedDescription")), Sel("UTF8String")))
                : StringValue(Parameter(reply, "errs"));
            throw new FinderException(number, $"Finder 操作未完成（{number}）：{message ?? "未收到可靠结果，请检查 Finder。"}");
        }
        return Parameter(reply, "----");
    }
    private static string? ResolvePath(IntPtr target, IntPtr result)
    {
        if (result == IntPtr.Zero) return null;
        if (Integer(result, Sel("numberOfItems")) == 1) result = At(result, Sel("descriptorAtIndex:"), 1);
        var request = Event(target, Code("getd"));
        Set(request, result, Code("----"));
        Set(request, TypeDescriptor(objc_getClass("NSAppleEventDescriptor"), Sel("descriptorWithTypeCode:"), Code("furl")), Code("rtyp"));
        var path = Send(SendCommand(request), Sel("fileURLValue"));
        return path == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Send(Send(path, Sel("path")), Sel("UTF8String")));
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static readonly IntPtr Foundation = NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
    private static IntPtr Sel(string name) => sel_registerName(name);
    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr value, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Arg(IntPtr value, IntPtr selector, IntPtr arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendText(IntPtr value, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Integer(IntPtr value, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr At(IntPtr value, IntPtr selector, nint index);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr TypeDescriptor(IntPtr value, IntPtr selector, uint code);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr GetParam(IntPtr value, IntPtr selector, uint code);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr CreateEvent(IntPtr value, IntPtr selector, uint suite, uint command, IntPtr target, short returnId, int transaction);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SetParam(IntPtr value, IntPtr selector, IntPtr descriptor, uint keyword);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendEvent(IntPtr value, IntPtr selector, nuint options, double timeout, out IntPtr error);
    [DllImport("/System/Library/Frameworks/CoreServices.framework/CoreServices")]
    private static extern int AEDeterminePermissionToAutomateTarget(IntPtr target, uint suite, uint command, [MarshalAs(UnmanagedType.I1)] bool askUser);
    [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)]
    private static extern nint getxattr([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, IntPtr value, nuint size, uint position, int options);
    [StructLayout(LayoutKind.Sequential)] private struct AttributeList
    { public ushort Count, Reserved; public uint Common, Volume, Directory, File, Fork; }
    [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)]
    private static extern int getattrlist([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ref AttributeList attributes,
        [Out] byte[] buffer, nuint size, nuint options);
}
