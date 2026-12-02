using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private readonly PreviewCacheSettingsStore previewCacheSettings;
    private PreviewCacheSettings previewCacheOptions;
    private readonly ThumbnailDiskCache? previewDiskCache;
    private async Task ApplyPreviewCacheSettingsAsync(PreviewCacheSettings options)
    {
        options = options.Normalize();
        var saved = false;
        ContentWorkScheduler.Shared.SetPreviewConcurrency(options.ConcurrentLoads);
        thumbnailLoader.SetConcurrentLoads(options.ConcurrentLoads);
        if (previewDiskCache is not null)
        {
            if (options.CacheDirectory != previewCacheOptions.CacheDirectory)
            {
                await thumbnailLoader.PauseAsync(null, windowCancellation.Token);
                try
                {
                    var requested = options;
                    await previewDiskCache.ChangeDirectoryAsync(options.CacheDirectory ?? ThumbnailDiskCache.DefaultDirectory,
                        (long)options.CapacityMiB << 20,
                        actual => previewCacheSettings.Save(requested with { CacheDirectory = actual }), windowCancellation.Token);
                    options = options with { CacheDirectory = previewDiskCache.DirectoryPath };
                    previewCacheOptions = options; saved = true;
                    thumbnailLoader.ClearMemoryCache(reloadVisible: true);
                }
                finally { thumbnailLoader.Resume(); FileList.RefreshVisibleEntries(); }
            }
            else await previewDiskCache.SetCapacityAsync((long)options.CapacityMiB << 20);
        }
        previewCacheOptions = options;
        if (!saved) await Task.Run(() => previewCacheSettings.Save(options));
    }
    private Task OpenPreviewCacheDirectoryAsync() => OpenStorageDirectoryAsync(
        previewDiskCache?.DirectoryPath ?? previewCacheOptions.CacheDirectory ?? ThumbnailDiskCache.DefaultDirectory, windowCancellation.Token);

    private async Task OpenStorageDirectoryAsync(string directory,CancellationToken token)
    {
        await Task.Run(() => Directory.CreateDirectory(directory), token);
        token.ThrowIfCancellationRequested();
        launcher.Open(ContentLocation.Local(FileTransfer.Physical(directory)));
    }
    private async Task ClearPreviewCacheAsync()
    {
        // The visible leases stay valid. No typography/bookmark store is involved.
        await thumbnailLoader.PauseAsync(null, windowCancellation.Token);
        try
        {
            if (previewDiskCache is not null) await previewDiskCache.ClearAsync(windowCancellation.Token);
            thumbnailLoader.ClearMemoryCache();
        }
        finally { thumbnailLoader.Resume(); FileList.RefreshVisibleEntries(); }
    }
}
