using System.Diagnostics;
using System.Reflection;
using LazyCat.Services;

internal static partial class Program
{
    private static Process StartLifetimeProbe(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        if (OperatingSystem.IsMacOS()) start.Environment["LAZYCAT_WORKER_PARENT_PID"] = Environment.ProcessId.ToString();
        return Process.Start(start)!;
    }
    private static IDisposable AttachLifetimeJob(Process child) =>
        (IDisposable)typeof(OfficeDocumentPages).Assembly.GetType("LazyCat.Services.WindowsChildJob")!
            .GetMethod("Attach")!.Invoke(null, [child])!;

    private static int RunJobOwnerProbe()
    {
        using var child = StartLifetimeProbe("--job-stubborn-worker");
        try
        {
            using var job = AttachLifetimeJob(child);
            if (child.StandardOutput.ReadLine() != "ready") throw new IOException("Synthetic child did not start.");
            Console.WriteLine(child.Id); Console.Out.Flush();
            Thread.Sleep(Timeout.Infinite);
            GC.KeepAlive(job); return 0;
        }
        finally { if (!child.HasExited) { child.Kill(); child.WaitForExit(5000); } }
    }
    private static void CheckWindowsWorkerLifetime()
    {
        if (!OperatingSystem.IsWindows()) return;
        using (var child = StartLifetimeProbe("--job-stubborn-worker"))
        {
            try
            {
                var ready = child.StandardOutput.ReadLineAsync(); Pump(ready, 10000);
                Check(ready.Result == "ready", "Synthetic native-work stand-in remains alive without reading its input pipe");
                using (var job = AttachLifetimeJob(child)) Check(!child.HasExited, "A Windows job allows active child work before parent cleanup");
                Check(child.WaitForExit(5000), "Closing the owning job terminates an uncooperative worker without pipe participation");
            }
            finally { if (!child.HasExited) { child.Kill(); child.WaitForExit(5000); } }
        }
        using var owner = StartLifetimeProbe("--job-owner-probe");
        Process? orphan = null;
        try
        {
            var announcement = owner.StandardOutput.ReadLineAsync(); Pump(announcement, 10000);
            if (!int.TryParse(announcement.Result, out var id))
                throw new IOException("Parent probe failed: " + owner.StandardError.ReadToEnd());
            orphan = Process.GetProcessById(id);
            Check(!orphan.HasExited, "The parent-death probe owns a running worker before forced termination");
            owner.Kill(); Check(owner.WaitForExit(5000), "The synthetic reader parent is forcibly terminated without application cleanup");
            Check(orphan.WaitForExit(5000), "Windows reaps a busy child after forced parent termination even without an EOF read");
        }
        finally
        {
            if (!owner.HasExited) { owner.Kill(); owner.WaitForExit(5000); }
            if (orphan is not null) { if (!orphan.HasExited) { orphan.Kill(); orphan.WaitForExit(5000); } orphan.Dispose(); }
        }

        var connection = typeof(OfficeDocumentPages).Assembly.GetType("LazyCat.Services.PdfWorkerSession")!
            .GetNestedType("Connection", BindingFlags.NonPublic)!;
        var worker = connection.GetMethod("Start")!.Invoke(null, [CancellationToken.None])!;
        var handle = (Microsoft.Win32.SafeHandles.SafeFileHandle)connection.GetField("parentJob", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(worker)!;
        try { Check(!handle.IsClosed && !handle.IsInvalid, "Actual PDF/Office worker admission installs the Windows lifetime job before accepting requests"); }
        finally { Pump((Task)connection.GetMethod("CloseAsync")!.Invoke(worker, null)!, 10000); }
        Check(handle.IsClosed, "Normal PDF/Office worker cleanup releases its lifetime job handle");
    }
}
