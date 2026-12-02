using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LazyCat.Services;

[SupportedOSPlatform("macos")]
internal static class MacSingleInstanceLock
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const int DarwinUserDirectory = 65536;
    private const int OpenDirectory = 0x00100000;
    private const int NoFollow = 0x00000100;
    private const int CloseOnExec = 0x01000000;
    private const int ExclusiveNonblocking = 0x02 | 0x04;
    private const int Interrupted = 4;
    private const int WouldBlock = 35;

    public static string GetDirectory(string applicationId, string protocolName)
    {
        // The OS assigns this private directory to the user independently of TMPDIR.
        var buffer = new byte[1024];
        var length = ConfStr(DarwinUserDirectory, buffer, (nuint)buffer.Length);
        if (length <= 1 || length > (nuint)buffer.Length)
            throw new IOException("Cannot resolve the macOS user directory for the reader instance.");

        var userDirectory = Encoding.UTF8.GetString(buffer, 0, (int)length - 1);
        var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(applicationId)))[..24];
        return Path.Combine(userDirectory, protocolName + "." + suffix);
    }

    public static SafeFileHandle? TryAcquire(string directory)
    {
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var descriptor = Open(directory, OpenDirectory | NoFollow | CloseOnExec);
        if (descriptor < 0) throw Error("open", Marshal.GetLastPInvokeError());

        // Keep the directory inode stable across launches. The OS releases the lock on exit.
        var handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        int error;
        do
        {
            if (Flock(handle, ExclusiveNonblocking) == 0) return handle;
            error = Marshal.GetLastPInvokeError();
        } while (error == Interrupted);

        handle.Dispose();
        if (error == WouldBlock) return null;
        throw Error("lock", error);
    }

    private static IOException Error(string operation, int error) =>
        new($"Cannot {operation} the macOS reader instance directory.", new Win32Exception(error));

    [DllImport(LibSystem, EntryPoint = "confstr")]
    private static extern nuint ConfStr(int name, [Out] byte[] buffer, nuint size);

    [DllImport(LibSystem, EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport(LibSystem, EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(SafeFileHandle descriptor, int operation);
}
