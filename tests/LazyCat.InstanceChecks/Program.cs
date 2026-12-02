using System.Diagnostics;
using LazyCat.Services;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            Trace.Listeners.Add(new TextWriterTraceListener(Console.Error));
            Trace.AutoFlush = true;
            if (args.Length > 0) return Worker(args);
            Run();
            if (OperatingSystem.IsMacOS())
            {
                var temp = Directory.CreateTempSubdirectory("lazycat-instance-");
                try
                {
                    var first = temp.CreateSubdirectory("first");
                    var second = temp.CreateSubdirectory("second");
                    Console.WriteLine("macOS launches with different temporary directories");
                    Run(first.FullName, second.FullName);
                }
                finally { temp.Delete(recursive: true); }
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static int Worker(string[] args)
    {
        using var instance = new SingleInstanceCoordinator(args[1]);
        if (!instance.IsPrimary)
        {
            Console.WriteLine(instance.NotifyPrimaryAsync().GetAwaiter().GetResult() ? "secondary" : "failed");
            return 0;
        }
        // Deliberately delay window readiness to cover activation during startup.
        Console.WriteLine("primary");
        Console.ReadLine();
        instance.SetActivationHandler(() => Console.WriteLine("activated"));
        Console.ReadLine();
        return 0;
    }

    private static Process Start(string id, string? temporaryDirectory)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true
        };
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("worker");
        start.ArgumentList.Add(id);
        if (temporaryDirectory is not null) start.Environment["TMPDIR"] = temporaryDirectory;
        return Process.Start(start)!;
    }

    private static string? Read(Process process) => process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }
    private static void Run(string? primaryTemp = null, string? secondaryTemp = null)
    {
        var id = "LazyCat.Test." + Guid.NewGuid();
        using var primary = Start(id, primaryTemp);
        try
        {
            Check(Read(primary) == "primary", "First process acquires ownership");
            for (var i = 0; i < 3; i++)
            {
                using var secondary = Start(id, secondaryTemp);
                var reply = Read(secondary);
                Check(reply == "secondary", "Repeated launch sends activation " + i + " (" + reply + ", " + (secondary.HasExited ? secondary.StandardError.ReadToEnd() : "running") + ")");
                if (i == 0) primary.StandardInput.WriteLine("ready");
                Check(Read(primary) == "activated", "Primary receives activation " + i);
                Check(secondary.WaitForExit(5000) && secondary.ExitCode == 0, "Secondary exits " + i);
            }
            primary.StandardInput.WriteLine();
            Check(primary.WaitForExit(5000) && primary.ExitCode == 0, "Clean shutdown releases ownership");
            using var next = Start(id, secondaryTemp);
            try
            {
                Check(Read(next) == "primary", "Restart acquires ownership");
                next.Kill();
                next.WaitForExit();
            }
            finally { if (!next.HasExited) next.Kill(); }
            using var recovered = Start(id, primaryTemp);
            try
            {
                Check(Read(recovered) == "primary", "Unexpected exit cannot leave a stale lock");
                recovered.StandardInput.WriteLine("ready");
                using var recoveryCheck = Start(id, secondaryTemp);
                try
                {
                    Check(Read(recoveryCheck) == "secondary", "Recovered process accepts a new activation request");
                    Check(Read(recovered) == "activated", "Recovered process receives activation");
                    Check(recoveryCheck.WaitForExit(5000) && recoveryCheck.ExitCode == 0, "Recovery check exits");
                }
                finally { if (!recoveryCheck.HasExited) recoveryCheck.Kill(); }
                recovered.StandardInput.WriteLine();
                Check(recovered.WaitForExit(5000), "Recovered process exits normally");
            }
            finally { if (!recovered.HasExited) recovered.Kill(); }
        }
        finally { if (!primary.HasExited) primary.Kill(); }
    }
}
