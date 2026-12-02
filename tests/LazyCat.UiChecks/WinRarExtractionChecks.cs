using System.Diagnostics;
using System.Security.Cryptography;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckWinRarExtraction(string fixture, bool native)
    {
        if (native)
        {
            fixture = Directory.CreateDirectory(Path.Combine(fixture, "run-" + Guid.NewGuid().ToString("N"))).FullName;
            Console.WriteLine("NATIVE FIXTURE: " + fixture);
        }
        var tool = new InstalledArchiveTool(@"C:\Program Files\WinRAR\WinRAR.exe", true);
        if (!tool.CanAskNatively) throw new InvalidOperationException("Installed Windows WinRAR GUI is required.");
        var detected = InstalledArchiveTool.Find(candidate => candidate.IsWinRar);
        Check(detected is InstalledArchiveTool { IsWinRar: true }, "WinRAR-only discovery enables an installed native extractor without uninstalling 7-Zip");
        var input = Directory.CreateDirectory(Path.Combine(fixture, "input")).FullName;
        Directory.CreateDirectory(Path.Combine(input, "第一章", "sub")); Directory.CreateDirectory(Path.Combine(input, "empty"));
        Directory.CreateDirectory(Path.Combine(input, "deep", "a"));
        Directory.CreateDirectory(Path.Combine(input, "elsewhere"));
        File.WriteAllText(Path.Combine(input, "a.txt"), "new-a"); File.WriteAllText(Path.Combine(input, "b.txt"), "new-b");
        File.WriteAllText(Path.Combine(input, "第一章", "keep.txt"), "new data");
        File.WriteAllText(Path.Combine(input, "第一章", ".hidden"), "hidden");
        File.WriteAllText(Path.Combine(input, "第一章", "sub", "child.bin"), "child data");
        File.WriteAllText(Path.Combine(input, "elsewhere", "a.txt"), "unselected duplicate basename");
        File.WriteAllText(Path.Combine(input, "000-order-padding.txt"), "unselected reading fixture");
        File.WriteAllText(Path.Combine(input, "selected [x] '100%'.txt"), "literal special filename");
        using (var pixels = new SkiaSharp.SKBitmap(20, 30))
        using (var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
            foreach (var name in new[] { "deep/a/page1.png", "deep/a/page2.png" }) File.WriteAllBytes(Path.Combine(input, name), data.ToArray());
        string Create(string name, bool encrypted)
        {
            var archive = Path.Combine(fixture, name);
            var info = new ProcessStartInfo(@"C:\Program Files\WinRAR\Rar.exe") { WorkingDirectory = input,
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "a", "-ma5", "-m0", "-y", "-r", "-idq", "-ep1" }) info.ArgumentList.Add(arg);
            if (encrypted) info.ArgumentList.Add("-pfixture-secret");
            info.ArgumentList.Add(archive); info.ArgumentList.Add("*");
            using var process = Process.Start(info)!;
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30000)) { process.Kill(true); throw new TimeoutException("RAR fixture creation timed out."); }
            Task.WaitAll(stdout, stderr);
            if (process.ExitCode != 0) throw new IOException(stdout.Result + stderr.Result);
            return archive;
        }
        var archive = Create("所选内容 空格.rar", false);
        var originalHash = SHA256.HashData(File.ReadAllBytes(archive));
        ContentItem Item(string path, string member, bool directory = false) => new(new(path, member), member, directory, null);
        if (!native)
        {
            CheckExtractionMenu(fixture, archive, tool, available: false);
            CheckExtractionMenu(fixture, archive, tool, available: true);
            var cbr = Path.Combine(fixture, "comic.cbr"); File.Copy(archive, cbr);
            foreach (var path in new[] { archive, cbr })
            {
                var output = Path.Combine(fixture, Path.GetFileName(path) + "-exact");
                Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(path), new[] { Item(path, "第一章", true), Item(path, "empty", true), Item(path, "a.txt") }, output,
                    ExtractionConflict.Ask, default));
                Check(File.ReadAllText(Path.Combine(output, "第一章", ".hidden")) == "hidden"
                    && File.ReadAllText(Path.Combine(output, "第一章", "sub", "child.bin")) == "child data"
                    && Directory.Exists(Path.Combine(output, "empty")), Path.GetExtension(path) + ": native WinRAR extracts selected folders including hidden descendants and empty directories");
                Check(File.ReadAllText(Path.Combine(output, "a.txt")) == "new-a" && !File.Exists(Path.Combine(output, "b.txt"))
                    && !Directory.Exists(Path.Combine(output, "elsewhere")), Path.GetExtension(path) + ": exact root member does not match another directory's basename");
                Check(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(originalHash), "Native WinRAR extraction leaves RAR/CBR source bytes unchanged");
            }
            return;
        }
        // Run on an interactive desktop. The operator chooses the labelled native actions below;
        // assertions validate disk results, rather than treating the appearance of a dialog as success.
        foreach (var choice in new[] { "rename-all", "replace-all", "cancel", "password", "skip-all" })
        {
            var path = choice == "password" ? Create("encrypted.rar", true) : archive;
            var output = Directory.CreateDirectory(Path.Combine(fixture, choice)).FullName;
            if (choice != "password")
                foreach (var name in new[] { "a.txt", "b.txt" })
                {
                    File.WriteAllText(Path.Combine(output, name), name == "a.txt" ? "old-a" : "old-b");
                    File.SetLastWriteTimeUtc(Path.Combine(output, name), DateTime.UtcNow.AddDays(-1));
                }
            Console.WriteLine("NATIVE ACTION REQUIRED: " + choice);
            var cancelled = false;
            try
            {
                Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(path), new[] { Item(path, "a.txt"), Item(path, "b.txt") }, output,
                    ExtractionConflict.Ask, default), 180000);
            }
            catch (OperationCanceledException) { cancelled = true; }
            if (choice is "rename-all" or "skip-all" or "cancel")
                Check(File.ReadAllText(Path.Combine(output, "a.txt")) == "old-a" && File.ReadAllText(Path.Combine(output, "b.txt")) == "old-b", choice + ": existing files are preserved");
            if (choice == "rename-all")
                Check(Directory.GetFiles(output).Length == 4 && File.ReadAllText(Path.Combine(output, "a(1).txt")) == "new-a"
                    && File.ReadAllText(Path.Combine(output, "b(1).txt")) == "new-b", "WinRAR native rename-all keeps both old and new files for the entire batch");
            if (choice is "replace-all" or "password")
                Check(File.ReadAllText(Path.Combine(output, "a.txt")) == "new-a" && File.ReadAllText(Path.Combine(output, "b.txt")) == "new-b", choice + ": selected content extracts successfully");
            if (choice == "cancel") Check(cancelled, "WinRAR native cancellation propagates as cancellation");
            else Check(!cancelled, choice + ": completion is not misreported as cancellation");
            Check(!Directory.Exists(Path.Combine(output, "elsewhere")), choice + ": unselected directories remain absent");
        }
        Check(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(archive))), "Native decisions leave the original RAR unchanged");
    }
}
