using System.Runtime.InteropServices;
using System.Text;

namespace LazyCat.Services;

internal static class WindowsArchiveFileUsers
{
    internal readonly record struct User(int ProcessId, string Name);

    private const int MoreData = 234;
    private static readonly SemaphoreSlim activeQuery = new(1);

    public static async Task<User[]> FindAsync(string archive, string? temporary, CancellationToken token)
    {
        if (!activeQuery.Wait(0, token)) return [];
        var query = Task.Run(() =>
        {
            try { return Find(temporary is not null && File.Exists(temporary) ? [archive, temporary] : [archive]); }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return []; }
            finally { activeQuery.Release(); }
        });
        // A slow native call keeps its session and the query slot until it actually returns.
        try { return await query.WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false); }
        catch (TimeoutException) { return []; }
    }

    private static User[] Find(string[] files)
    {
        if (RmStartSession(out var session, 0, new StringBuilder(33)) != 0) return [];
        try
        {
            if (RmRegisterResources(session, (uint)files.Length, files, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0) return [];
            uint count = 0;
            var result = RmGetList(session, out var needed, ref count, null, out _);
            for (var attempts = 0; attempts < 3 && result == MoreData && needed is > 0 and <= 1024; attempts++)
            {
                count = needed;
                var processes = new ProcessInfo[count];
                result = RmGetList(session, out needed, ref count, processes, out _);
                if (result == 0)
                    return processes.Take((int)count).Where(process => process.ProcessId > 0)
                        .Select(process => new User(process.ProcessId, DisplayName(process)))
                        .DistinctBy(process => process.ProcessId).OrderBy(process => process.ProcessId).ToArray();
            }
            return [];
        }
        finally { RmEndSession(session); }
    }

    private static string DisplayName(ProcessInfo process)
    {
        if (process.ProcessId == Environment.ProcessId) return ProductIdentity.Name;
        if (process.ApplicationName?.Trim() is { Length: > 0 } application) return application;
        if (process.ServiceName?.Trim() is { Length: > 0 } service) return service;
        return $"进程（PID {process.ProcessId}）";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessInfo
    {
        // RM_UNIQUE_PROCESS is a DWORD followed by a FILETIME with 4-byte alignment.
        public int ProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME StartTime;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ApplicationName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
        public uint ApplicationType, Status, SessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmStartSession(out uint session, uint flags, [Out] StringBuilder key);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmRegisterResources(uint session, uint fileCount,
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] files,
        uint applicationCount, IntPtr applications, uint serviceCount, IntPtr services);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmGetList(uint session, out uint needed, ref uint count,
        [In, Out] ProcessInfo[]? processes, out uint rebootReasons);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmEndSession(uint session);
}
