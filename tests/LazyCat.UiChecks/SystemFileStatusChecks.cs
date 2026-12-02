using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckSystemFileStatus(string fixture, string? sample = null)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var local = Path.Combine(fixture, "local-status.png");
        using (var pixels = new SkiaSharp.SKBitmap(24, 36))
        using (var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(local, encoded.ToArray());
        var native = FileAvailability.Read(local);
        Check(native.CanPreview && !native.Managed, "An ordinary local file is readable without being labeled as a cloud file");
        // A named pipe would block forever if preparation still opened the payload.
        var pipe = Path.Combine(fixture, "no-probe.pipe");
        using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/mkfifo")
            { ArgumentList = { pipe }, UseShellExecute = false }))
        { process!.WaitForExit(); if (process.ExitCode != 0) throw new IOException("Could not create the no-probe fixture"); }
        try
        {
            var request = ContentFileAvailability.Shared.PrepareAsync(ContentLocation.Local(pipe), default);
            Check(request.IsCompletedSuccessfully, "Foreground preparation never opens or drains a provider source");
            Pump(request);
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            try { ContentFileAvailability.Shared.PrepareAsync(ContentLocation.Local(pipe), cancelled.Token).GetAwaiter().GetResult(); throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { Check(true, "Removing download workers preserves request cancellation"); }
        }
        finally { File.Delete(pipe); }
        using (BackgroundFileRead.Enter())
        {
            var missing = ContentLocation.Local(Path.Combine(fixture, "not-present.png"));
            try { ContentFileAvailability.Shared.PrepareAsync(missing, default).GetAwaiter().GetResult(); throw new Exception("Missing background source accepted"); }
            catch (IOException) { Check(true, "Background work checks native metadata without probing missing or remote content"); }
        }
        var entries = new List<FileEntry> { new(new(ContentLocation.Local(local), "普通本地文件", false, null)) };
        entries[0].SetAvailability(native);
        if (sample is not null)
        {
            var before = FileAvailability.Read(sample);
            Check(before.Managed && before.CanPreview && before.Residence == FileResidence.Local,
                "The real resident cloud sample is identified through system metadata only");
            var request = ContentFileAvailability.Shared.PrepareAsync(ContentLocation.Local(sample), default);
            Check(request.IsCompletedSuccessfully && FileAvailability.Read(sample) == before,
                "Removing the download probe does not change the real sample's system status");
            entries.Add(new(new(ContentLocation.Local(sample), "已在本地的云文件", false, null)));
            entries[1].SetAvailability(before);
            if (FileFormats.CanReadInternally(sample))
            {
                var thumbnails = new ThumbnailService(new ContentSources(new LocalContentSource()), new MacSystemThumbnailProvider());
                var cover = thumbnails.ReadAsync(new(ContentLocation.Local(sample), Path.GetFileName(sample), false, null), default);
                Pump(cover, 15000);
                using var bitmap = cover.Result;
                Check(bitmap is not null && FileAvailability.Read(sample) == before,
                    "A resident File Provider image produces its thumbnail and retains local availability");
            }
        }
        else
        {
            entries.Add(new(new(ContentLocation.Local(local), "已在本地的云文件（系统状态夹具）", false, null)));
            entries[1].SetAvailability(new(FileResidence.Local, true, Managed: true));
        }
        var grid = new LazyCat.Controls.FileGrid();
        var window = new Window { Width = 900, Height = 360, Content = grid };
        try
        {
            window.Show(); grid.SetEntries(entries); Pump(grid.LayoutCompletion); Pump(Task.Delay(80));
            var badges = grid.GetVisualDescendants().OfType<Grid>().Where(control => control.Width == 22 && control.Height == 22).ToArray();
            Check(entries[1].LocallyAvailable && !entries[0].ShowAvailabilityBadge
                && badges.Single(control => ReferenceEquals(control.DataContext, entries[1])).IsVisible,
                "The resident cloud checkmark still renders while an ordinary local file has no cloud badge");
            Check(!entries[1].HasThumbnail && entries[1].Availability.CanPreview,
                "Absence of a thumbnail does not classify a file as unreadable");
            using var screenshot = new RenderTargetBitmap(new PixelSize(900, 360));
            screenshot.Render((Control)window.Content!); screenshot.Save(Path.Combine(fixture, "system-file-status.png"));
        }
        finally { window.Close(); grid.SetEntries([]); foreach (var entry in entries) entry.Dispose(); }
    }
}
