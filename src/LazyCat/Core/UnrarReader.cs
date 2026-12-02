using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace LazyCat.Core;

// The official native library only tests members and streams decoded data into bounded memory.
// It never receives a destination path or an extraction operation. Disk extraction stays external.
public static unsafe partial class UnrarReader
{
    public const long MaxDictionaryBytes = 128L * 1024 * 1024;
    private static string LibraryPath => OperatingSystem.IsMacOS()
        ? Path.Combine(AppContext.BaseDirectory, "runtimes", "osx", "native", "libunrar.dylib")
        : Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "UnRAR64.dll");
    public static bool IsAvailable => (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64
        || OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.X64)
        && File.Exists(LibraryPath);
    private static readonly Lazy<Api> api = new(() => new Api());

    public static Stream Read(string archive, string member, long expectedSize, string password, CancellationToken token)
    {
        using var policy = BackgroundFileRead.DenyHydration();
        token.ThrowIfCancellationRequested();
        if (!IsAvailable) throw new NotSupportedException("此平台暂不支持加密 RAR5 读取，请解压后预览。");
        if (expectedSize < 0 || expectedSize > ZipContentSource.MaxMemberBytes)
            throw new NotSupportedException("压缩包单个条目超过 128 MiB 或大小未知，无法在内存中读取。");
        // The metadata source has its own request handle. Pin this physical file while the DLL reopens it.
        using var pinned = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var session = new Session(api.Value, archive, password, token);
        var result = new SegmentedMemoryStream();
        try
        {
            var count = 0;
            long replay = 0;
            while (session.Next() is { } entry)
            {
                token.ThrowIfCancellationRequested();
                if (++count > ZipContentSource.MaxEntries) throw new NotSupportedException("压缩包条目过多，暂无法读取。");
                var selected = StringComparer.Ordinal.Equals(entry.Name.Replace('\\', '/'), member.Replace('\\', '/'));
                if (selected && (entry.Flags & 0x20) != 0) throw new FileNotFoundException("包内文件已不存在，请刷新。");
                if (selected || session.IsSolid)
                {
                    if (entry.DictionaryBytes > MaxDictionaryBytes)
                        throw new NotSupportedException("RAR 解压字典超过 128 MiB，请解压后预览。");
                    if (entry.Size > (ulong)(RarSevenZipContentSource.MaxReplayBytes - replay))
                        throw new NotSupportedException("固实压缩包本次读取需解压超过 1 GiB，请先提取后阅读。");
                    replay += (long)entry.Size;
                    if (entry.Link || IsSpecial(entry.Attributes)) throw new NotSupportedException("暂不读取包内链接或特殊文件。");
                }
                if (selected)
                {
                    if (entry.Size != (ulong)expectedSize) throw new IOException("压缩包已改变，请重新打开。");
                    session.Output = result;
                    session.ExpectedBytes = expectedSize;
                }
                // Explicit TEST on solid predecessors guarantees integrity/data callbacks while replaying.
                // Their output is discarded; SKIP is enough for independent entries. Never use RAR_EXTRACT.
                session.Process(selected || session.IsSolid && (entry.Flags & 0x20) == 0 ? 1 : 0);
                if (!selected) continue;
                if (result.Length != expectedSize) throw new InvalidDataException("压缩包条目不完整。");
                token.ThrowIfCancellationRequested();
                result.Position = 0;
                return result;
            }
            throw new FileNotFoundException("包内文件已不存在，请刷新。");
        }
        catch { result.Dispose(); throw; }
    }

    private static bool IsSpecial(uint attributes) =>
        ((attributes >> 16) & 0xf000) is not (0 or 0x8000 or 0x4000)
        || (attributes & 0xf000) is not (0 or 0x8000 or 0x4000)
        || (attributes & (uint)FileAttributes.ReparsePoint) != 0;

    private readonly record struct Entry(string Name, ulong Size, uint Flags, long DictionaryBytes, bool Link, uint Attributes);

    private sealed partial class Session : IDisposable
    {
        private readonly Api native;
        private readonly string password;
        private readonly CancellationToken token;
        private readonly Callback callback;
        private nint handle, archiveName, memberName;
        private Exception? callbackFailure;
        private long decodedBytes;
        public bool IsSolid { get; private set; }
        public Stream? Output { get; set; }
        public long ExpectedBytes { get; set; }
        private const int NameCapacity = 65536;

        public Session(Api native, string archive, string password, CancellationToken token)
        {
            this.native = native; this.password = password; this.token = token;
            callback = OnCallback;
            try
            {
                archiveName = OperatingSystem.IsMacOS() ? AllocateMacString(Path.GetFullPath(archive))
                    : Marshal.StringToHGlobalUni(Path.GetFullPath(archive));
                memberName = Marshal.AllocHGlobal(NameCapacity * (OperatingSystem.IsMacOS() ? sizeof(uint) : sizeof(char)));
                var open = new OpenData { ArcNameW = archiveName, Mode = 1, Callback = Marshal.GetFunctionPointerForDelegate(callback) };
                handle = native.Open(&open);
                Check((int)open.Result);
                if (handle == 0) throw new IOException("无法打开压缩包。");
                if ((open.Flags & 1) != 0) throw new NotSupportedException("暂不支持分卷 RAR，请先提取后阅读。");
                IsSolid = (open.Flags & 8) != 0;
            }
            catch { Dispose(); throw; }
        }

        private int OnCallback(uint message, nint user, nint p1, nint p2)
        {
            // No exceptions may cross the unmanaged callback boundary, including cancellation.
            try
            {
                token.ThrowIfCancellationRequested();
                if (message == 1) // UCM_PROCESSDATA, including replay of preceding solid members.
                {
                    var length = (long)p2;
                    if (length < 0 || length > RarSevenZipContentSource.MaxReplayBytes - decodedBytes)
                        throw new NotSupportedException("固实压缩包本次读取需解压超过 1 GiB，请先提取后阅读。");
                    decodedBytes += length;
                    if (Output is not null)
                    {
                        if (length > ExpectedBytes - Output.Length || length > ZipContentSource.MaxMemberBytes - Output.Length)
                            throw new InvalidDataException("压缩包条目实际大小与索引不符或超过读取限制。");
                        var data = new ReadOnlySpan<byte>((void*)p1, checked((int)length));
                        while (!data.IsEmpty)
                        {
                            token.ThrowIfCancellationRequested();
                            var size = Math.Min(data.Length, SegmentedMemoryStream.BlockSize);
                            Output.Write(data[..size]); data = data[size..];
                        }
                    }
                    return 1;
                }
                if (message == 4) // UCM_NEEDPASSWORDW; no command line, log, disk or UI in this callback.
                {
                    if (OperatingSystem.IsMacOS()) { WriteMacPassword(p1, p2, password); return 1; }
                    if ((long)p2 <= password.Length) throw new NotSupportedException("密码过长。");
                    var destination = new Span<char>((void*)p1, checked((int)p2));
                    password.AsSpan().CopyTo(destination); destination[password.Length] = '\0'; return 1;
                }
                if (message is 0 or 3) throw new NotSupportedException("暂不支持分卷 RAR，请先提取后阅读。");
                if (message == 5) throw new NotSupportedException("RAR 解压字典过大，请解压后预览。");
                return 0;
            }
            catch (Exception ex) { callbackFailure = ex; return -1; }
        }

        public Entry? Next()
        {
            if (OperatingSystem.IsMacOS()) return NextMac();
            token.ThrowIfCancellationRequested();
            var header = new Header { FileNameEx = memberName, FileNameExCapacity = NameCapacity };
            new Span<char>((void*)memberName, NameCapacity).Clear();
            var code = native.ReadHeader(handle, &header);
            if (code == 10) { Check(0); return null; }
            Check(code);
            if ((header.Flags & 3) != 0) throw new NotSupportedException("暂不支持分卷 RAR，请先提取后阅读。");
            var chars = new ReadOnlySpan<char>((void*)memberName, NameCapacity);
            var length = chars.IndexOf('\0');
            if (length < 0 || length == NameCapacity - 1) throw new NotSupportedException("RAR 包内路径过长。");
            return new(new string(chars[..length]), ((ulong)header.SizeHigh << 32) | header.Size, header.Flags,
                (long)header.Dictionary * 1024, header.RedirType != 0, header.Attributes);
        }

        public void Process(int operation)
        {
            token.ThrowIfCancellationRequested();
            Check(native.Process(handle, operation, 0, 0));
        }

        private void Check(int code)
        {
            if (callbackFailure is not null) ExceptionDispatchInfo.Capture(callbackFailure).Throw();
            token.ThrowIfCancellationRequested();
            if (code == 0) return;
            if (code is 22 or 24) throw new ArchiveDecryptionException(new System.Security.Cryptography.CryptographicException("Invalid password"));
            // Encrypted payload checksum failure can also mean a wrong password without a verifier.
            // Refuse to publish bytes, but do not infer archive damage from this ambiguous result.
            if (code == 12) throw new ArchiveDecryptionException(new IOException("RAR 数据校验失败。"));
            if (code == 11) throw new OutOfMemoryException("RAR 解码所需内存不足。");
            if (code is 14 or 25) throw new NotSupportedException("RAR 压缩方式或字典大小暂不支持。");
            if (code == 13) throw new InvalidDataException("RAR 目录数据损坏。");
            throw new IOException($"RAR 读取失败（返回码 {code}）。");
        }

        public void Dispose()
        {
            try { if (handle != 0) { native.Close(handle); handle = 0; } }
            finally
            {
                Marshal.FreeHGlobal(archiveName); archiveName = 0;
                Marshal.FreeHGlobal(memberName); memberName = 0;
                GC.KeepAlive(callback);
            }
        }
    }

    // These are the packed Windows SDK structures, not platform-sized wchar_t structures.
    // Header pointers avoid ANSI marshalling of fixed UTF-16 arrays.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct OpenData
    {
        public nint ArcName, ArcNameW;
        public uint Mode, Result;
        public nint Comment;
        public uint CommentCapacity, CommentSize, CommentState, Flags;
        public nint Callback, User;
        public uint OpFlags;
        public nint CommentW, MarkOfTheWeb;
        public fixed uint Reserved[23];
    }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Header
    {
        public fixed byte ArchiveName[1024];
        public fixed char ArchiveNameW[1024];
        public fixed byte FileName[1024];
        public fixed char FileNameW[1024];
        public uint Flags, PackSize, PackSizeHigh, Size, SizeHigh, Host, Crc, Time, Version, Method, Attributes;
        public nint Comment;
        public uint CommentCapacity, CommentSize, CommentState, Dictionary, HashType;
        public fixed byte Hash[32];
        public uint RedirType;
        public nint RedirName;
        public uint RedirCapacity, DirTarget, MtimeLow, MtimeHigh, CtimeLow, CtimeHigh, AtimeLow, AtimeHigh;
        public nint ArchiveNameEx;
        public uint ArchiveNameExCapacity;
        public nint FileNameEx;
        public uint FileNameExCapacity;
        public fixed uint Reserved[982];
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int Callback(uint message, nint user, nint p1, nint p2);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint Open(OpenData* data);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int ReadHeader(nint handle, void* data);
    // Only TEST/SKIP with null destination pointers are used on either platform.
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int Process(nint handle, int operation, nint path, nint name);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int Close(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int Version();

    private sealed class Api
    {
        // One module for the process lifetime; each request owns and closes its independent archive handle.
        private readonly nint module;
        public Open Open { get; }
        public ReadHeader ReadHeader { get; }
        public Process Process { get; }
        public Close Close { get; }
        public Api()
        {
            try
            {
                module = NativeLibrary.Load(LibraryPath);
                T Export<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module, name));
                if (Export<Version>("RARGetDllVersion")() < 10) throw new NotSupportedException("UnRAR 读取组件版本不兼容。");
                Open = Export<Open>("RAROpenArchiveEx"); ReadHeader = Export<ReadHeader>("RARReadHeaderEx");
                Process = Export<Process>("RARProcessFileW"); Close = Export<Close>("RARCloseArchive");
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or NotSupportedException)
            {
                if (module != 0) NativeLibrary.Free(module);
                throw new NotSupportedException("UnRAR 读取组件不可用，请解压后预览。", ex);
            }
        }
    }
}
