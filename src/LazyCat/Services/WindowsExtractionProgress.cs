using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LazyCat.Services;

[SupportedOSPlatform("windows")]
internal static class WindowsExtractionProgress
{
    internal static Task<T> RunAsync<T>(IntPtr owner, string archive, Func<CancellationToken, Task<T>> action, CancellationToken token) =>
        PlatformTrashService.Windows.Run(() =>
        {
            var progress = (IProgressDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("F8383852-FCD3-11D1-A6B9-006097DF5BD4"), true)!)!;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task<T>? work = null;
            try
            {
                progress.SetTitle("提取所选内容");
                progress.SetLine(1, Path.GetFileName(archive), false, IntPtr.Zero);
                progress.SetLine(2, "正在提取并检查所选内容…", false, IntPtr.Zero);
                progress.SetCancelMsg("正在取消提取并清理临时内容…", IntPtr.Zero);
                progress.StartProgressDialog(owner, IntPtr.Zero, 0x00000001 | 0x00000008 | 0x00000020, IntPtr.Zero);
                work = action(cancellation.Token);
                while (!work.IsCompleted)
                {
                    if (progress.HasUserCancelled()) cancellation.Cancel();
                    Thread.Sleep(80);
                }
                cancellation.Token.ThrowIfCancellationRequested();
                return work.GetAwaiter().GetResult();
            }
            finally
            {
                cancellation.Cancel();
                // Wait for the process to stop before callers can remove its staging directory.
                if (work is not null)
                    try { work.GetAwaiter().GetResult(); } catch (Exception) { }
                try { progress.StopProgressDialog(); }
                finally { Marshal.FinalReleaseComObject(progress); }
            }
        }, token);

    [ComImport, Guid("EBBC7C04-315E-11D2-B62F-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProgressDialog
    {
        void StartProgressDialog(IntPtr parent, IntPtr modeless, uint flags, IntPtr reserved);
        void StopProgressDialog();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetAnimation(IntPtr instance, uint resource);
        [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool HasUserCancelled();
        void SetProgress(uint completed, uint total);
        void SetProgress64(ulong completed, ulong total);
        void SetLine(uint line, [MarshalAs(UnmanagedType.LPWStr)] string text, [MarshalAs(UnmanagedType.Bool)] bool compact, IntPtr reserved);
        void SetCancelMsg([MarshalAs(UnmanagedType.LPWStr)] string message, IntPtr reserved);
        void Timer(uint action, IntPtr reserved);
    }
}
