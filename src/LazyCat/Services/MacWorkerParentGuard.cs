using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LazyCat.Services;

// Installed inside the worker before entering any native parser. The dedicated
// event thread does not depend on EOF, the UI, the thread pool, or parser cooperation.
internal static class MacWorkerParentGuard
{
    public const string ParentVariable = "LAZYCAT_WORKER_PARENT_PID";
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";

    public static void Start(int parent)
    {
        if (!OperatingSystem.IsMacOS()) return;
        if (parent <= 1 || getppid() != parent) throw new IOException("文档工作进程的父进程已退出。");
        var queue = kqueue();
        if (queue < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var change = new Event { Ident = (ulong)parent, Filter = -5, Flags = 0x15, FilterFlags = 0x80000000 }; // PROC, ADD|ENABLE|ONESHOT, EXIT
            if (Register(queue, ref change, 1, IntPtr.Zero, 0, 0, IntPtr.Zero) < 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            // Close the race between spawn, registration and parent termination.
            if (getppid() != parent) throw new IOException("文档工作进程的父进程已退出。");
            new Thread(() => Watch(queue)) { IsBackground = true, Name = "LazyCat document parent monitor" }.Start();
        }
        catch { close(queue); throw; }
    }

    private static void Watch(int queue)
    {
        try
        {
            while (true)
            {
                var count = Wait(queue, IntPtr.Zero, 0, out var result, 1, 0, IntPtr.Zero);
                if (count < 0 && Marshal.GetLastPInvokeError() == 4) continue; // EINTR
                if (count > 0 && result.Filter == -5 && (result.FilterFlags & 0x80000000) != 0) break;
                // A failed monitor must not leave an unprotected native worker alive.
                if (count < 0 || (result.Flags & 0x4000) != 0) break;
            }
            kill(Environment.ProcessId, 9);
            _exit(1); // Only reached if self-signalling failed.
        }
        finally { close(queue); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Event
    {
        public ulong Ident;
        public short Filter;
        public ushort Flags;
        public uint FilterFlags;
        public long Data;
        public ulong UserData, Extension0, Extension1;
    }
    [DllImport(LibSystem, SetLastError = true)] private static extern int kqueue();
    [DllImport(LibSystem, EntryPoint = "kevent64", SetLastError = true)]
    private static extern int Register(int queue, ref Event changes, int changeCount, IntPtr events, int eventCount, uint flags, IntPtr timeout);
    [DllImport(LibSystem, EntryPoint = "kevent64", SetLastError = true)]
    private static extern int Wait(int queue, IntPtr changes, int changeCount, out Event events, int eventCount, uint flags, IntPtr timeout);
    [DllImport(LibSystem)] private static extern int getppid();
    [DllImport(LibSystem)] private static extern int close(int descriptor);
    [DllImport(LibSystem)] private static extern int kill(int pid, int signal);
    [DllImport(LibSystem)] private static extern void _exit(int status);
}
