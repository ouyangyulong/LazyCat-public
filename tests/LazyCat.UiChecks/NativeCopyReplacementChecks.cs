using System.Reflection;
using System.Runtime.InteropServices;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckNativeCopyReplacement(string area)
    {
        if (!OperatingSystem.IsWindows()) return;
        var source = Path.Combine(area, "native-replace-source.txt"); File.WriteAllText(source, "replacement payload");
        var target = Path.Combine(area, "native-replace-target.txt"); File.WriteAllText(target, "old target");
        var task = PlatformTrashService.Windows.Run(() =>
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            // Exercise the actual Shell overwrite and production result sink. The test alone
            // preselects Replace so unattended verification does not dismiss a native dialog.
            var type = typeof(PlatformTrashService.Windows);
            var flags = BindingFlags.Static | BindingFlags.NonPublic;
            var factory = type.GetMethod("Operation", flags)!;
            var contract = factory.ReturnType;
            var operation = factory.Invoke(null, [0x0010u | 0x0004u | 0x0400u | 0x00100000u | 0x0200u | 0x2000u])!;
            var item = type.GetMethod("Item", flags)!;
            var input = item.Invoke(null, [source])!; var output = item.Invoke(null, [area])!;
            var report = new TransferReport([new(source, target, false)]);
            var sink = new PlatformTrashService.Windows.TransferSink(report, false, default);
            uint cookie = 0;
            try
            {
                object?[] advised = [sink, cookie];
                Marshal.ThrowExceptionForHR((int)contract.GetMethod("Advise")!.Invoke(operation, advised)!);
                cookie = (uint)advised[1]!;
                Marshal.ThrowExceptionForHR((int)contract.GetMethod("CopyItem")!.Invoke(operation, [input, output, Path.GetFileName(target), null])!);
                Marshal.ThrowExceptionForHR((int)contract.GetMethod("PerformOperations")!.Invoke(operation, null)!);
                return report;
            }
            finally
            {
                if (cookie != 0) contract.GetMethod("Unadvise")!.Invoke(operation, [cookie]);
                Marshal.FinalReleaseComObject(input); Marshal.FinalReleaseComObject(output); Marshal.FinalReleaseComObject(operation);
            }
        }, default);
        Pump(task);
        Check(task.Result.Completed.Count == 1 && task.Result.ErrorCount == 0 && !task.Result.Cancelled
            && File.ReadAllText(target) == "replacement payload" && File.Exists(source)
            && task.Result.Entries.Single().Destination == target && task.Result.Changes.Single().After == target,
            "A real Windows overwrite reports successful copying and its actual destination without a false failure");
    }
}
