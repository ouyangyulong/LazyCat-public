using System.Formats.Tar;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckTarExtraction(string fixture)
    {
        var tool = new InstalledArchiveTool(@"C:\Program Files\7-Zip\7z.exe");
        if (!File.Exists(tool.Executable)) throw new InvalidOperationException("TAR extraction integration checks require installed 7-Zip.");
        using var pixels = new SkiaSharp.SKBitmap(20, 30);
        using var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var image = encoded.ToArray();
        var source = new TarContentSource();
        var archives = new List<string>();
        var longName = new string('长', 80) + ".txt";
        foreach (var format in new[] { TarEntryFormat.Pax, TarEntryFormat.Gnu, TarEntryFormat.Ustar, TarEntryFormat.V7 })
        {
            var archive = Path.Combine(fixture, format + ".tar"); archives.Add(archive);
            using (var writer = new TarWriter(File.Create(archive), format))
            {
            void Add(string name, byte[]? data, TarEntryType type = TarEntryType.RegularFile)
            {
                if (format == TarEntryFormat.V7 && type == TarEntryType.RegularFile) type = TarEntryType.V7RegularFile;
                // Exercise both rooted-at-dot and plain TAR names.
                if (format is TarEntryFormat.Pax or TarEntryFormat.Gnu) name = "./" + name;
                TarEntry entry = format switch
                {
                    TarEntryFormat.Gnu => new GnuTarEntry(type, name),
                    TarEntryFormat.Ustar => new UstarTarEntry(type, name),
                    TarEntryFormat.V7 => new V7TarEntry(type, name),
                    _ => new PaxTarEntry(type, name)
                };
                using var stream = data is null ? null : new MemoryStream(data);
                if (stream is not null) entry.DataStream = stream;
                if (type is TarEntryType.SymbolicLink or TarEntryType.HardLink) entry.LinkName = "outside.txt";
                writer.WriteEntry(entry);
            }
            Add("01.png", image); Add("章节/02.png", image);
            Add("章节/keep.txt", "new"u8.ToArray());
            Add("章节/.hidden", "hidden"u8.ToArray());
            Add("章节/empty/", null, TarEntryType.Directory);
            Add("empty/", null, TarEntryType.Directory);
            Add("literal [x] '100%'.txt", "literal"u8.ToArray());
            Add("unselected.txt", "unselected"u8.ToArray());
            Add("elsewhere/01.png", image);
            Add("bad/../escape.txt", "unsafe"u8.ToArray());
            Add("links/symbol.txt", null, TarEntryType.SymbolicLink);
            Add("hardlinks/hard.txt", null, TarEntryType.HardLink);
            Add(Path.GetFileName(archive), "self"u8.ToArray());
            Add("comic.cbt", "self"u8.ToArray());
            if (format is TarEntryFormat.Pax or TarEntryFormat.Gnu) Add("章节/" + longName, "long"u8.ToArray());
            }
            if (format == TarEntryFormat.Gnu)
            {
                // Like bsdtar's GNU output, omit optional atime/ctime fields. Preserve a fixture
                // with .NET's defaults to verify that the known 7-Zip name mismatch is refused.
                var incompatible = Path.Combine(fixture, "gnu-times.tar"); File.Copy(archive, incompatible);
                var blocked = TarContentSource.ExtractionEntriesAsync(ZipContentSource.Root(incompatible), default);
                try { Pump(blocked); throw new Exception("Incompatible GNU names accepted"); } catch (NotSupportedException) { }
                Check(blocked.IsFaulted, "GNU metadata that 7-Zip misreads is rejected before launching extraction");
                var bytes = File.ReadAllBytes(archive);
                for (var offset = 0; offset + 512 <= bytes.Length;)
                {
                    var block = bytes.AsSpan(offset, 512);
                    if (block.ToArray().All(value => value == 0)) break;
                    var sizeText = System.Text.Encoding.ASCII.GetString(block.Slice(124, 12)).Trim('\0', ' ');
                    var size = sizeText.Length == 0 ? 0 : Convert.ToInt64(sizeText, 8);
                    block.Slice(345, 24).Clear(); block.Slice(148, 8).Fill(32);
                    System.Text.Encoding.ASCII.GetBytes(Convert.ToString(block.ToArray().Sum(value => (int)value), 8).PadLeft(6, '0') + "\0 ").CopyTo(block.Slice(148, 8));
                    offset += checked(512 + (int)((size + 511) / 512 * 512));
                }
                File.WriteAllBytes(archive, bytes);
            }
        }
        var cbt = Path.Combine(fixture, "comic.cbt"); File.Copy(archives[0], cbt); archives.Add(cbt);
        foreach (var archive in archives)
        {
            var id = Path.GetFileName(archive);
            ContentItem Item(string member, bool directory = false) => new(new(archive, member), member, directory, null);
            var root = ZipContentSource.Root(archive);
            var list = source.ListAsync(root, default); Pump(list);
            var selected = new[] { Item("章节", true), Item("empty", true), Item("literal [x] '100%'.txt") };
            var hash = SHA256.HashData(File.ReadAllBytes(archive));
            foreach (var policy in new[] { ExtractionConflict.Skip, ExtractionConflict.KeepBoth, ExtractionConflict.Replace })
            {
                var output = Path.Combine(fixture, id + "-" + policy);
                Directory.CreateDirectory(Path.Combine(output, "章节"));
                var existing = Path.Combine(output, "章节", "keep.txt"); File.WriteAllText(existing, "old");
                Pump(ZipExtraction.ExtractAsync(tool, root, selected, output, policy, default));
                Check(File.ReadAllBytes(Path.Combine(output, "章节", "02.png")).SequenceEqual(image)
                    && File.ReadAllText(Path.Combine(output, "章节", ".hidden")) == "hidden"
                    && Directory.Exists(Path.Combine(output, "章节", "empty")) && Directory.Exists(Path.Combine(output, "empty")),
                    id + "/" + policy + ": selected descendants, hidden and empty directories extract exactly");
                Check(File.ReadAllText(Path.Combine(output, "literal [x] '100%'.txt")) == "literal" && !File.Exists(Path.Combine(output, "unselected.txt"))
                    && !Directory.Exists(Path.Combine(output, "elsewhere")), id + "/" + policy + ": literal selection does not extract other content");
                Check(File.ReadAllText(existing) == (policy == ExtractionConflict.Replace ? "new" : "old")
                    && (policy != ExtractionConflict.KeepBoth || Directory.GetFiles(Path.GetDirectoryName(existing)!).Any(file => File.ReadAllText(file) == "new")),
                    id + "/" + policy + ": collision policy is respected");
                if (id.StartsWith("Pax") || id.StartsWith("Gnu") || id == "comic.cbt")
                    Check(File.ReadAllText(Path.Combine(output, "章节", longName)) == "long", id + ": extended Unicode filename extracts");
            }
            var single = Path.Combine(fixture, id + "-single");
            Pump(ZipExtraction.ExtractAsync(tool, root, new[] { Item("01.png") }, single, ExtractionConflict.Skip, default));
            Check(Directory.GetFiles(single, "*", SearchOption.AllDirectories).Length == 1, id + ": root member does not match same basename in another folder");
            var child = Path.Combine(fixture, id + "-child");
            Pump(ZipExtraction.ExtractAsync(tool, new(archive, "章节"), new[] { Item("章节/keep.txt") }, child, ExtractionConflict.Skip, default));
            Check(File.ReadAllText(Path.Combine(child, "章节", "keep.txt")) == "new", id + ": nested selection retains full internal path");
            var command = tool.CreateCommand(archive, single, Path.Combine(fixture, "unused-list.txt"), ExtractionConflict.Ask);
            Check(command.ArgumentList.Contains("-ttar") && Path.GetFileName(command.FileName) == "7zG.exe"
                && !command.ArgumentList.Any(value => value is "-y" or "-aoa" or "-aos" or "-aou"), id + ": GUI command uses TAR with native collision decisions");
            var recording = new RecordingExtractionTool();
            void Reject(ContentItem[] items, string output, string label)
            {
                try { Pump(ZipExtraction.ExtractAsync(recording, root, items, output, ExtractionConflict.Skip, default)); throw new Exception("Unsafe TAR selection accepted: " + label); }
                catch (Exception ex) when (ex is NotSupportedException or IOException or InvalidOperationException && !ex.Message.StartsWith("Unsafe TAR")) { }
                Check(recording.Calls == 0, id + ": " + label + " rejected before tool launch");
            }
            Reject(new[] { Item("bad", true) }, Path.Combine(fixture, id + "-bad"), "traversal descendant");
            Reject(new[] { Item("links", true) }, Path.Combine(fixture, id + "-links"), "symbolic link");
            Reject(new[] { Item("hardlinks", true) }, Path.Combine(fixture, id + "-hardlinks"), "hard link");
            Reject(new[] { Item(Path.GetFileName(archive)) }, Path.GetDirectoryName(archive)!, "source archive overwrite");
            Reject(new[] { Item("missing.txt") }, Path.Combine(fixture, id + "-stale"), "stale selection");
            Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(archive))), id + ": source archive remains unchanged");
        }
        foreach (var available in new[] { false, true })
        {
            var id = available ? "present" : "absent";
            var parent = Directory.CreateDirectory(Path.Combine(fixture, id + "-destination")).FullName;
            var window = new ExtractionPickerWindow(fixture, id, () => available ? tool : null)
                { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000), ExtractionFolder = parent };
            window.Show();
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            object? Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(window, args);
            try
            {
                foreach (var archive in new[] { archives[0], cbt })
                {
                    var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, null,
                        new[] { typeof(ContentLocation), typeof(ContentLocation), typeof(bool), typeof(int?), typeof(bool), typeof(bool) }, null)!;
                    Pump((Task)open.Invoke(window, new object?[] { ZipContentSource.Root(archive), null, false, null, false, true })!);
                    Layout(window, 1100, 800);
                    var entries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", flags)!.GetValue(window)!;
                    var target = entries.Single(entry => entry.Name == "章节");
                    window.FindControl<FileGrid>("FileList")!.Select(target);
                    var menu = (MenuItem)Call("CreateExtractionMenu", target)!;
                    if (available) WaitUntil(() => ExtractionDestinations(menu).All(item => item.IsEnabled));
                    Check(ExtractionDestinations(menu).All(item => item.IsEnabled == available), id + ": TAR/CBT preview extraction follows tool availability");
                    Pump((Task)Call("OpenFilePath", archive)!);
                    WaitUntil(() => window.FindControl<Image>("PageImage")!.Source is not null);
                    var readingTarget = (FileEntry)Call("ReadingOperationTarget", new object?[] { null })!;
                    var readingMenu = (MenuItem)Call("CreateExtractionMenu", readingTarget)!;
                    if (available) WaitUntil(() => ExtractionDestinations(readingMenu).All(item => item.IsEnabled));
                    Check(ExtractionDestinations(readingMenu).All(item => item.IsEnabled == available), id + ": TAR/CBT reading extraction follows tool availability");
                    if (available)
                    {
                        Pump((Task)Call("ExtractSelectionAsync", readingTarget, true)!);
                        var output = Path.Combine(parent, Path.GetFileNameWithoutExtension(archive));
                        Check(File.ReadAllBytes(Path.Combine(output, "01.png")).SequenceEqual(image)
                            && Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length == 1
                            && window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible && !window.OwnedWindows.Any(),
                            "Actual 7zG named-folder extraction writes only the current TAR/CBT page and preserves reading");
                    }
                }
            }
            finally { window.Close(); }
        }
    }
}
