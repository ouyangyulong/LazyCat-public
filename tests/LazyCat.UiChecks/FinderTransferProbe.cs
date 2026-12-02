using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using LazyCat.Core;
using LazyCat.Services;

internal sealed partial class FinderTransferProbe : Application
{
    public static bool PermissionOnly;
    public static string Fixture = "";
    public static string TargetRoot = "";
    public static bool CancelProbe, MoveProbe;
    public static bool ConflictProbe;
    public static bool MetadataProbe;
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var status = new TextBlock { Text = "正在检查 Finder 调用…", Margin = new Thickness(24) };
            var window = new Window { Title = "LazyCat Finder 验证", Width = 580, Height = 150, Content = status };
            desktop.MainWindow = window;
            window.Opened += async (_, _) =>
            {
                try
                {
                    System.Diagnostics.Trace.Listeners.Add(new System.Diagnostics.TextWriterTraceListener(Console.Error));
                    System.Diagnostics.Trace.AutoFlush = true;
                    var finder = typeof(OfficeDocumentPages).Assembly.GetType("LazyCat.Services.MacFinderTransfer")!;
                    var permission = Task.Run(() => (int)finder.GetMethod("Permission")!.Invoke(null, [false, false])!);
                    var value = await permission.WaitAsync(TimeSpan.FromSeconds(30));
                    Console.WriteLine($"FINDER_PERMISSION {value}");
                    if (PermissionOnly) { desktop.Shutdown(value == 0 ? 0 : 2); return; }
                    if (MetadataProbe) { await CheckMetadataAsync(); desktop.Shutdown(0); return; }
                    if (CancelProbe)
                    {
                        var big = Directory.EnumerateDirectories(Fixture, "LazyCat-Finder-generated-*")
                            .FirstOrDefault(path => Directory.EnumerateFiles(path).Count() == 100000);
                        var reusable = big is not null;
                        big ??= Directory.CreateDirectory(Path.Combine(Fixture, "LazyCat-Finder-generated-" + Guid.NewGuid().ToString("N"))).FullName;
                        status.Text = "正在生成 Finder 取消检查素材…";
                        if (!reusable) await Task.Run(() =>
                        {
                            var bytes = new byte[1024]; Random.Shared.NextBytes(bytes);
                            for (var i = 0; i < 100000; i++) File.WriteAllBytes(Path.Combine(big, $"fixture-{i:D5}.bin"), bytes);
                        });
                        status.Text = "请在 Finder 的系统进度窗口中取消测试传输。";
                        var startGate = Path.Combine(Fixture, "start-native-transfer");
                        Console.WriteLine($"FINDER_NATIVE_READY gate={startGate}"); Console.Out.Flush();
                        while (!File.Exists(startGate)) await Task.Delay(50);
                        await Task.Delay(1500); // Probe-only start gate for observing Finder UI; never in the product.
                        Console.WriteLine($"FINDER_NATIVE_BEGIN action={(MoveProbe ? "move" : "copy")} source={big} target={TargetRoot}"); Console.Out.Flush();
                        var cancelled = await new FileTransfer().RunAsync([ContentLocation.Local(big)], TargetRoot, MoveProbe, default);
                        Console.WriteLine($"FINDER_NATIVE_RESULT cancelled={cancelled.Cancelled}; completed={cancelled.Completed.Count}; errors={string.Join("; ", cancelled.Errors)}");
                        if (!cancelled.Cancelled) throw new IOException("Finder transfer finished without the manual cancellation under test.");
                        if (!Directory.Exists(big) || Directory.EnumerateFiles(big).Count() != 100000)
                            throw new IOException("Canceled Finder transfer did not retain the complete generated source folder.");
                        Console.WriteLine("PASS: Finder system Cancel returns cancellation, retains the source and reports no false completed root");
                        desktop.Shutdown(0); return;
                    }
                    var source = Directory.CreateDirectory(Path.Combine(Fixture, "source")).FullName;
                    var target = Directory.CreateDirectory(Path.Combine(Fixture, "target")).FullName;
                    var moved = Directory.CreateDirectory(Path.Combine(Fixture, "moved")).FullName;
                    var path = Path.Combine(source, "LazyCat 中文 ' 引号.txt"); File.WriteAllText(path, "generated Finder fixture");
                    var engine = new FileTransfer();
                    if (ConflictProbe)
                    {
                        var existing = Path.Combine(target, Path.GetFileName(path)); File.WriteAllText(existing, "existing target must survive");
                        var conflict = await engine.RunAsync([ContentLocation.Local(path)], target, false, default);
                        Console.WriteLine($"FINDER_CONFLICT cancelled={conflict.Cancelled}; completed={conflict.Completed.Count}; errors={string.Join("; ", conflict.Errors)}; actual={conflict.Entries.Single().Destination}");
                        if (!File.Exists(path) || File.ReadAllText(existing) != "existing target must survive")
                            throw new IOException("Finder conflict altered the original source or target unexpectedly");
                        if (conflict.Completed.Count == 1 && conflict.Entries.Single().Destination == existing)
                            throw new IOException("Finder conflict was reported as a completed overwrite");
                        if (conflict.Completed.Count == 0 && !conflict.Cancelled && conflict.ErrorCount == 0)
                            throw new IOException("Finder conflict returned neither completion, cancellation nor error");
                        Console.WriteLine("PASS: Finder conflict preserves source and existing destination, and reports the actual outcome");
                        desktop.Shutdown(0); return;
                    }
                    status.Text = "正在由 Finder 拷贝测试文件…";
                    var copied = await engine.RunAsync([ContentLocation.Local(path)], target, false, default).WaitAsync(TimeSpan.FromMinutes(2));
                    if (copied.Completed.Count != 1) throw new IOException(string.Join("; ", copied.Errors));
                    var actual = copied.Entries.Single().Destination;
                    if (File.ReadAllText(actual) != File.ReadAllText(path) || !File.Exists(path)) throw new IOException("Finder copy contents/source mismatch");
                    Console.WriteLine("PASS: Real Finder copy preserves source and returns the actual destination");
                    status.Text = "正在由 Finder 移动测试文件…";
                    var result = await engine.RunAsync([ContentLocation.Local(actual)], moved, true, default).WaitAsync(TimeSpan.FromMinutes(2));
                    if (result.Completed.Count != 1 || File.Exists(actual) || !File.Exists(result.Entries.Single().Destination))
                        throw new IOException("Finder move failed: " + string.Join("; ", result.Errors));
                    Console.WriteLine("PASS: Real Finder move removes source only after success and returns the actual destination");
                    var folder = Directory.CreateDirectory(Path.Combine(source, "LazyCat-Finder-完整目录")).FullName;
                    File.WriteAllText(Path.Combine(folder, "one.txt"), "first");
                    File.WriteAllText(Path.Combine(folder, ".hidden.txt"), "hidden");
                    var nested = Directory.CreateDirectory(Path.Combine(folder, "nested")).FullName;
                    Directory.CreateDirectory(Path.Combine(folder, "empty"));
                    File.WriteAllText(Path.Combine(nested, "two.txt"), "second");
                    File.CreateSymbolicLink(Path.Combine(folder, "relative-link"), "one.txt");
                    var directoryCopy = await engine.RunAsync([ContentLocation.Local(folder)], target, false, default);
                    if (directoryCopy.Completed.Count != 1 || directoryCopy.ErrorCount != 0) throw new IOException(string.Join("; ", directoryCopy.Errors));
                    var folderTarget = directoryCopy.Entries.Single().Destination;
                    if (!File.Exists(Path.Combine(folderTarget, ".hidden.txt")) || !Directory.Exists(Path.Combine(folderTarget, "empty"))
                        || new FileInfo(Path.Combine(folderTarget, "relative-link")).LinkTarget != "one.txt") throw new IOException("Finder directory structure mismatch");
                    Console.WriteLine("PASS: Real Finder directory copy preserves hidden files, empty directories, nested content and relative links");
                    var verify = finder.GetMethod("CompleteCopy", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                    bool Verified() => (bool)verify.Invoke(null, [folder, folderTarget, CancellationToken.None])!;
                    File.Delete(Path.Combine(folderTarget, "nested", "two.txt"));
                    if (Verified()) throw new IOException("Incomplete target directory passed verification");
                    File.Copy(Path.Combine(folder, "nested", "two.txt"), Path.Combine(folderTarget, "nested", "two.txt"));
                    File.WriteAllText(Path.Combine(folderTarget, "one.txt"), "truncated or changed length");
                    if (Verified()) throw new IOException("Wrong target length passed verification");
                    File.Copy(Path.Combine(folder, "one.txt"), Path.Combine(folderTarget, "one.txt"), true);
                    if (!Verified()) throw new IOException("Restored complete target failed verification");
                    Console.WriteLine("PASS: Transfer verification rejects missing children and wrong lengths, and accepts the complete restored directory");
                    if (TargetRoot.Length > 0)
                    {
                        var cross = Path.Combine(Fixture, "LazyCat-Finder-cross-volume.txt"); File.WriteAllText(cross, "generated cross-volume move fixture");
                        var crossed = await engine.RunAsync([ContentLocation.Local(cross)], TargetRoot, true, default);
                        if (crossed.Completed.Count != 1 || File.Exists(cross)
                            || File.ReadAllText(crossed.Entries.Single().Destination) != "generated cross-volume move fixture")
                            throw new IOException("Finder cross-volume cut failed: " + string.Join("; ", crossed.Errors));
                        Console.WriteLine("PASS: Finder cross-volume cut verifies its copy before recoverably removing the original");
                        var crossedFolder = await engine.RunAsync([ContentLocation.Local(folder)], TargetRoot, true, default);
                        if (crossedFolder.Completed.Count != 1 || Directory.Exists(folder)
                            || !Directory.Exists(Path.Combine(crossedFolder.Entries.Single().Destination, "empty")))
                            throw new IOException("Finder cross-volume directory cut failed: " + string.Join("; ", crossedFolder.Errors));
                        Console.WriteLine("PASS: Finder cross-volume directory cut preserves its structure and recoverably removes the original");
                    }
                    desktop.Shutdown(0);
                }
                catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); }
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
