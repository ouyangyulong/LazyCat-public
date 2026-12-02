using Avalonia;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

internal static class Program
{
    internal static SingleInstanceCoordinator? Instance { get; private set; }
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--pdf-worker"]) { PdfWorkerSession.RunWorker(); return; }
        using var instance = new SingleInstanceCoordinator();
        if (!instance.IsPrimary)
        {
            instance.NotifyPrimaryAsync().GetAwaiter().GetResult();
            return;
        }
        if (OperatingSystem.IsWindows() && ProjectStorage.PortableDirectory is not null)
        {
            try { WindowsPortableWebView2.EnsureRuntimeAccess(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
            {
                PlatformAccessErrorPresenter.Show(null, "无法准备 WebView2",
                    $"请将 LazyCat 完整解压到当前账户可写的本地 NTFS 文件夹，再重新启动。\n\n{error.Message}")
                    .GetAwaiter().GetResult();
            }
        }
        Instance = instance;
        try { BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
        finally
        {
            Instance = null;
            // The desktop event loop has ended. Reap children here with bounded grace,
            // never synchronously wait for them from a window/scroll callback.
            PdfWorkerSession.StopWorkersAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        }
    }
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
