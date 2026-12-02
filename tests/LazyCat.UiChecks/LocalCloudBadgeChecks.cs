using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Core;

internal static partial class Program
{
    private static void CheckLocalFilesHaveNoCloudBadges(string fixture, string imagePath)
    {
        var folder = Directory.CreateDirectory(Path.Combine(fixture, "ordinary-local-folder")).FullName;
        var missing = Path.Combine(fixture, "missing-local-file.png");
        var entries = new[]
        {
            new FileEntry(new(ContentLocation.Local(imagePath), "普通本地图片", false, null)),
            new FileEntry(new(ContentLocation.Local(folder), "普通本地文件夹", true, null)),
            new FileEntry(new(ContentLocation.Local(missing), "尚未取得状态", false, null)),
            new FileEntry(new(new(imagePath, "page.png"), "压缩包内部图片", false, null))
        };
        var grid = new LazyCat.Controls.FileGrid();
        var window = new Window { Width = 1100, Height = 360, Content = grid };
        try
        {
            Check(entries.All(entry => !entry.ShowAvailabilityBadge && !entry.AvailabilityUnknown), "Unqueried entries never flash a cloud-state question badge");
            for (var i = 0; i < 3; i++) entries[i].SetAvailability(FileAvailability.Read(entries[i].Location.FilePath));
            entries[3].SetAvailability(new(FileResidence.Local, true, Managed: true));
            entries[0].SetThumbnail(new Bitmap(imagePath)); entries[3].SetThumbnail(new Bitmap(imagePath));
            Check(entries.All(entry => !entry.ShowAvailabilityBadge && !entry.LocallyAvailable && !entry.AlwaysAvailable
                && !entry.CloudOnly && !entry.Syncing && !entry.AvailabilityUnknown && entry.AvailabilityNotice.Length == 0),
                "Ordinary local, unknown and virtual entries show no cloud-state artwork or tooltip");
            Check(entries[0].HasThumbnail && entries[3].HasThumbnail, "Hiding cloud badges does not change thumbnail read eligibility");
            window.Show(); grid.SetEntries(entries); Pump(grid.LayoutCompletion); Pump(Task.Delay(80));
            var badges = grid.GetVisualDescendants().OfType<Grid>().Where(control => control.Width == 22 && control.Height == 22).ToArray();
            Check(badges.Length == entries.Length && badges.All(control => !control.IsVisible), "Actual local grid templates hide the complete badge and hit target");
            using (var screenshot = new RenderTargetBitmap(new PixelSize(1100, 360)))
            { screenshot.Render((Control)window.Content!); screenshot.Save(Path.Combine(fixture, "local-files-without-cloud-badges.png")); }
            entries[0].SetAvailability(new(FileResidence.Local, true, Managed: true)); Pump(Task.Delay(20));
            Check(entries[0].LocallyAvailable && badges.Single(control => ReferenceEquals(control.DataContext, entries[0])).IsVisible,
                "Affirmative managed metadata can enable the resident cloud badge");
            entries[0].SetAvailability(new(FileResidence.Local, true)); Pump(Task.Delay(20));
            Check(!entries[0].ShowAvailabilityBadge && badges.All(control => !control.IsVisible), "Returning to ordinary local metadata removes a previously displayed badge");
        }
        finally { window.Close(); grid.SetEntries([]); foreach (var entry in entries) entry.Dispose(); }
    }
}
