using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckFolderSize(string area)
    {
        var folder = Directory.CreateDirectory(Path.Combine(area, "选中 '目录'")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(folder, "child")).FullName;
        var empty = Directory.CreateDirectory(Path.Combine(area, "empty")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "visible.bin"), new byte[10]);
        File.WriteAllBytes(Path.Combine(child, ".hidden.bin"), new byte[25]);

        var folderReader = typeof(MainWindow).Assembly.GetType("LazyCat.Services.FolderSizeReader", throwOnError: true)!;
        var reader = folderReader.GetMethod("Read", BindingFlags.Static | BindingFlags.NonPublic)!;
        string? ReadSize(string path, CancellationToken token = default) =>
            ((Task<string?>)reader.Invoke(null, [path, token])!).GetAwaiter().GetResult();

        Check(ReadSize(folder) == "35 字节", "The system size includes nested and hidden files and handles Unicode and quotes in the path");
        Check(ReadSize(empty) == "0 字节", "The system reports an exact zero for an empty folder");
        Check(ReadSize(Path.GetPathRoot(folder)!) is null
            && DriveInfo.GetDrives().All(drive => ReadSize(drive.RootDirectory.FullName) is null),
            "Filesystem and mounted-volume roots return no size");
        if (OperatingSystem.IsMacOS())
        {
            var link = Path.Combine(area, "directory-link");
            Directory.CreateSymbolicLink(link, folder);
            Check(ReadSize(link) is null, "A selected directory link is skipped");
            var large = Directory.CreateDirectory(Path.Combine(area, "large")).FullName;
            using (var file = File.Create(Path.Combine(large, "sparse.bin"))) file.SetLength(3_145_727_999);
            Check(ReadSize(large) == FilePropertyReader.FormatBytes(3_145_727_999),
                "Large logical folder sizes preserve the exact byte count");

            var childMode = File.GetUnixFileMode(child);
            try
            {
                File.SetUnixFileMode(child, UnixFileMode.None);
                Check(ReadSize(folder) == "统计未完成", "A system query with an unreadable child reports no partial byte count");
            }
            finally { File.SetUnixFileMode(child, childMode); }

            var slow = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "-c", "sleep 4; printf 321" }
            };
            var systemRead = folderReader.GetMethod("ReadSystemSizeAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
            var result = (Task<long?>)systemRead.Invoke(null, [slow, CancellationToken.None])!;
            Check(result.GetAwaiter().GetResult() == 321, "A system result arriving after three seconds is kept");
        }
        var cloud = Environment.GetEnvironmentVariable("LAZYCAT_FOLDER_SIZE_CLOUD_TEST_PATH");
        if (!string.IsNullOrEmpty(cloud))
            Check(ReadSize(cloud) == "统计未完成", "A system-managed cloud folder reports incomplete statistics");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            ReadSize(folder, cancellation.Token);
            throw new Exception("Cancelled system size query unexpectedly ran");
        }
        catch (OperationCanceledException)
        { Check(true, "Cancellation stops the request before starting the system tool"); }

        using var panel = new FilePropertiesPanel();
        using var owner = new TestWindow(panel);
        var rows = panel.FindControl<ItemsControl>("PropertyRows")!;
        string? Size() => rows.Items.OfType<PropertyRow>().FirstOrDefault(row => row.Field == PropertyField.Size)?.Value;
        var setVisible = typeof(FilePropertiesPanel).GetMethod("SetFolderSizeVisibility", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void SetVisible(bool visible) => setVisible.Invoke(panel, [visible]);
        var item = new ContentItem(ContentLocation.Local(folder), "selected", true, null);
        SetVisible(false);
        Pump(panel.SelectAsync(item));
        Check(Size() is null && rows.Items.OfType<PropertyRow>().Any(row => row.Field == PropertyField.Type),
            "A hidden folder-size host reads basic properties without a system size request");

        SetVisible(true);
        WaitUntil(() => Size() == "35 字节");
        Check(!rows.Items.OfType<PropertyRow>().Any(row => row.Label == "占用空间"),
            "The displayed folder size is based on logical bytes");

        var old = panel.SelectAsync(item);
        SetVisible(false);
        var next = panel.SelectAsync(new(ContentLocation.Local(empty), "empty", true, null));
        Pump(next);
        Pump(old);
        Check(Size() is null, "Hiding the panel and changing selection rejects the old size");
        SetVisible(true);
        WaitUntil(() => Size() == "0 字节");

        Pump(panel.SelectAsync(new(new(Path.Combine(area, "example.cbz"), "virtual"), "virtual", true, null)));
        Check(Size() is null, "Virtual archive folders have no system folder size");
        Pump(panel.SelectAsync(item with { IsPackage = true }));
        Check(Size() is null, "Packages have no folder size in their own property panel");
        if (!string.IsNullOrEmpty(cloud))
        {
            Pump(panel.SelectAsync(new(ContentLocation.Local(cloud), "网盘目录", true, null)));
            Check(Size() == "统计未完成", "The inspector shows the exact incomplete-statistics label for a cloud folder");
        }
    }
}
