using System.Collections;
using System.Diagnostics;
using System.Reflection;
using LazyCat.Services;

internal static partial class Program
{
    private static void InstallMacParentGuard(int parent) => typeof(OfficeDocumentPages).Assembly
        .GetType("LazyCat.Services.MacWorkerParentGuard")!.GetMethod("Start")!.Invoke(null, [parent]);

    private static int RunMacWorkerOwner(string mode, string fixture)
    {
        if (mode == "busy")
        {
            using var child = StartLifetimeProbe("--mac-worker-busy");
            var ready = child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            if (ready != "ready") throw new IOException("Mac guard failed: " + child.StandardError.ReadToEnd());
            Console.WriteLine(child.Id); Console.Out.Flush();
            Thread.Sleep(Timeout.Infinite); return 0;
        }
        Avalonia.Skia.SkiaPlatform.Initialize();
        using var pages = OfficeDocumentPages.OpenPdfAsync(SchedulingPdf(fixture), null, default).GetAwaiter().GetResult();
        using var rendered = pages.RenderAsync(0, new(128, 128), default).GetAwaiter().GetResult();
        var connection = typeof(OfficeDocumentPages).Assembly.GetType("LazyCat.Services.PdfWorkerSession")!
            .GetNestedType("Connection", BindingFlags.NonPublic)!;
        var workers = (IEnumerable)connection.GetField("live", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var worker = workers.Cast<object>().Single();
        Console.WriteLine(connection.GetProperty("Id")!.GetValue(worker)); Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite); return 0;
    }

    private static void CheckMacWorkerLifetime(string fixture)
    {
        if (!OperatingSystem.IsMacOS()) { Console.WriteLine("SKIP: Mac parent guard requires macOS"); return; }
        try { InstallMacParentGuard(Environment.ProcessId); throw new Exception("Wrong parent was accepted"); }
        catch (TargetInvocationException error) when (error.InnerException is IOException)
        { Check(true, "Mac worker refuses a mismatched parent before entering native parsing"); }
        foreach (var (parent, message) in new (string?, string)[]
        {
            (null, "缺少父进程标识"), ("1", "父进程已退出")
        })
        {
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(typeof(OfficeDocumentPages).Assembly.Location);
            start.ArgumentList.Add("--pdf-worker");
            start.Environment.Remove("BOOK_WORKER_PARENT_PID");
            if (parent is not null) start.Environment["BOOK_WORKER_PARENT_PID"] = parent;
            using var rejected = Process.Start(start)!;
            var diagnostics = rejected.StandardError.ReadToEndAsync();
            var exited = rejected.WaitForExit(5000);
            if (!exited) { rejected.Kill(); rejected.WaitForExit(5000); }
            Check(exited && rejected.ExitCode == 1 && diagnostics.GetAwaiter().GetResult().Contains(message, StringComparison.Ordinal),
                "Mac PDF worker exits cleanly before native parsing when parent information is missing or invalid");
        }
        foreach (var mode in new[] { "busy", "pdf" })
        {
            using var owner = StartLifetimeProbe("--mac-worker-owner", mode, fixture);
            var diagnostics = owner.StandardError.ReadToEndAsync();
            Process? worker = null;
            try
            {
                var announced = owner.StandardOutput.ReadLineAsync(); Pump(announced, 30000);
                if (!int.TryParse(announced.Result, out var id))
                    throw new IOException("Mac owner failed: " + diagnostics.GetAwaiter().GetResult());
                worker = Process.GetProcessById(id);
                Check(!worker.HasExited, "Mac worker is alive with its parent: " + mode);
                owner.Kill(); Check(owner.WaitForExit(5000), "Mac parent is forcibly terminated without application cleanup: " + mode);
                Check(worker.WaitForExit(5000), "Mac parent-exit event reaps the worker without an input-pipe read: " + mode);
            }
            finally
            {
                if (!owner.HasExited) { owner.Kill(); owner.WaitForExit(5000); }
                if (worker is not null)
                {
                    if (!worker.HasExited) { worker.Kill(); worker.WaitForExit(5000); }
                    worker.Dispose();
                }
            }
        }
    }
}
