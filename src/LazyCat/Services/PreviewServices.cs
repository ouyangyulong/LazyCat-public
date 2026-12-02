using Avalonia.Media.Imaging;
using LazyCat.Core;

namespace LazyCat.Services;

public interface IContentFileAvailability
{
    bool IsDataLess(ContentLocation location);
    Task PrepareAsync(ContentLocation location, CancellationToken token);
    FileAvailability ReadAvailability(ContentLocation location) => IsDataLess(location)
        ? new(FileResidence.Cloud, false, Managed: true) : FileAvailability.Read(location.FilePath);
}

public sealed class ContentFileAvailability : IContentFileAvailability
{
    public static ContentFileAvailability Shared { get; } = new();
    public FileAvailability ReadAvailability(ContentLocation location)
    {
        var availability = FileAvailability.Read(location.FilePath);
        return OperatingSystem.IsWindows() && availability.CanPreview && !WindowsVolumes.CanReadInBackground(location.FilePath)
            ? availability with { CanPreview = false } : availability;
    }
    public bool IsDataLess(ContentLocation location) => !ReadAvailability(location).CanPreview;
    public Task PrepareAsync(ContentLocation location, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Metadata and the native no-download option protect background reads.
        // Foreground reads go straight to the OS/provider; no probe or download queue.
        BackgroundFileRead.RequireResident(location.FilePath);
        return Task.CompletedTask;
    }
}

public interface IPageDecoder
{
    bool CanPrefetch(ContentLocation location) => true;
    Task<Bitmap> DecodeAsync(ContentLocation location, CancellationToken token);
    Task<Bitmap> DecodeAsync(ContentLocation location, CancellationToken token, PageDecodeSize size) => DecodeAsync(location, token);
}

public sealed class ImagePageDecoder(ContentSources sources, IContentFileAvailability? availability = null) : IPageDecoder
{
    private readonly IContentFileAvailability availability = availability ?? ContentFileAvailability.Shared;
    public bool CanPrefetch(ContentLocation location) => !FileFormats.IsMedia(location.IsLocal ? location.FilePath : location.MemberPath ?? location.FilePath)
        && !availability.IsDataLess(location);
    public Task<Bitmap> DecodeAsync(ContentLocation location, CancellationToken token) => DecodeAsync(location, token, default);
    public async Task<Bitmap> DecodeAsync(ContentLocation location, CancellationToken token, PageDecodeSize size)
    {
        using var urgency = ContentWorkScheduler.Use(ContentWorkScheduler.CurrentUrgency ?? new(ContentWorkPriority.Reading));
        token.ThrowIfCancellationRequested();
        var stamp = ContentDisplayIssues.Capture(location);
        if(OperatingSystem.IsWindows()&&location.IsLocal&&FileFormats.IsMedia(location.FilePath))
        {
            var provider=new WindowsMediaThumbnailProvider();
            Bitmap? cover=null;
            try
            {
                cover=await provider.ReadAsync(location,1024,token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if(ContentDisplayIssues.Capture(location)!=stamp)throw new ContentSourceChangedException();
                ContentDisplayIssues.Set(location,ContentDisplayScope.Reading,null,stamp);
                if(cover is not null){var result=cover;cover=null;return result;}
                return await FilePlaceholderPages.CreateAsync(location,token).ConfigureAwait(false);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception error) when(ContentDisplayIssues.IsReadFailure(error))
            {return await FilePlaceholderPages.FromFailureAsync(location,error,token,stamp).ConfigureAwait(false);}
            finally{cover?.Dispose();}
        }
        if (FilePlaceholderPages.IsUnsupported(location))
        {
            if (!location.IsLocal || !FileFormats.IsDocumentReadable(location.FilePath))
                ContentDisplayIssues.Set(location, ContentDisplayScope.Reading, ContentDisplayIssues.Unsupported(location), stamp);
            return await FilePlaceholderPages.CreateAsync(location, token);
        }
        try
        {
            // Validate the read request without downloading or probing the source.
            await availability.PrepareAsync(location, token).ConfigureAwait(false);
            stamp = ContentDisplayIssues.Capture(location);
            return await Task.Run(async () =>
            {
                var source = sources.Resolve(location);
                using var read = await ImageSourceRead.OpenAsync(source, location, token, reading: true);
                var stream = read.Stream;
                var bitmap = StreamImageDecoder.Decode(stream, !location.IsLocal, size, token, out var originalSize,
                    name: location.IsLocal ? location.FilePath : location.MemberPath);
                DecodedPageInfo.Register(bitmap, originalSize);
                if (token.IsCancellationRequested) { bitmap.Dispose(); token.ThrowIfCancellationRequested(); }
                if (ContentDisplayIssues.Capture(location) != stamp)
                {
                    bitmap.Dispose();
                    return await FilePlaceholderPages.CreateAsync(location, token, sourceChanged: true);
                }
                AnimatedImageInfo.BindSource(bitmap, stamp);
                ContentDisplayIssues.Set(location, ContentDisplayScope.Reading, null, stamp);
                return bitmap;
            }, token).ConfigureAwait(false);
        }
        catch (Exception error) when (ContentDisplayIssues.IsReadFailure(error))
        { return await FilePlaceholderPages.FromFailureAsync(location, error, token, stamp); }
    }
}

// Content thumbnails only; null permits image decoding and then the icon fallback.
public interface ISystemThumbnailProvider
{
    bool PreferAllFiles => false;
    bool Supports(ContentLocation location) => PreferAllFiles;
    Task<Bitmap?> ReadAsync(ContentLocation location, int width, CancellationToken token);
}

public sealed class ThumbnailService(ContentSources sources, ISystemThumbnailProvider? systemProvider = null,
    IContentFileAvailability? availability = null)
{
    private readonly IContentFileAvailability availability = availability ?? ContentFileAvailability.Shared;
    internal bool UsesSystemThumbnails => systemProvider?.PreferAllFiles == true;
    internal bool IsDataLess(ContentLocation location) => availability.IsDataLess(location);
    internal FileAvailability ReadAvailability(ContentLocation location) => availability.ReadAvailability(location);
    internal async Task<ContentItem?> FindLocalCoverAsync(ContentLocation location, CancellationToken token)
    {
        using var urgency=ContentWorkScheduler.Use(ContentWorkPriority.Visible);
        var source = sources.Resolve(location);
        return source is IFolderCoverSource cover
            ? await cover.FindCoverAsync(location, token).ConfigureAwait(false)
            : (await source.ListAsync(location, token).ConfigureAwait(false))
                .FirstOrDefault(entry => !entry.IsDirectory && FileFormats.CanReadInternally(entry.Name));
    }
    public Task<Bitmap?> ReadAsync(ContentItem item, CancellationToken token, int pixelSide = 192) =>
        ReadAsync(item, token, pixelSide, null);

    internal async Task<Bitmap?> ReadAsync(ContentItem item, CancellationToken token, int pixelSide, Action? confirmedNoCover,
        ContentItem? selectedFolderCover = null)
    {
        using var urgency = ContentWorkScheduler.Use(ContentWorkPriority.Visible);
        using var background = BackgroundFileRead.Enter();
        Bitmap? result = null;
        var sourceHasNoCover = false;
        var stamp = ContentDisplayIssues.Capture(item.Location);
        try
        {
            if (availability.IsDataLess(item.Location)) return null;
            token.ThrowIfCancellationRequested();
            if (item.IsPackage) return null;
            if (!UsesSystemThumbnails && !item.IsDirectory && FileFormats.Classify(item.Name) is FileFamily.Office or FileFamily.Text or FileFamily.Markdown)
            {
                ContentDisplayIssues.Set(item.Location, ContentDisplayScope.Preview, null, stamp);
                return null;
            }
            // Background eligibility comes from system metadata; do not pre-open the source.
            if (!item.IsDirectory || !item.Location.IsLocal) await availability.PrepareAsync(item.Location, token);
            token.ThrowIfCancellationRequested();
            // Compare the actual read against the current source version.
            stamp = ContentDisplayIssues.Capture(item.Location);
            if ((item.IsDirectory || item.Location.IsLocal) && FileFormats.IsReadableArchive(item.Location.FilePath) && ArchiveHealth.DamagedMember(item.Location.FilePath) is not null) return null;
            if (!item.IsDirectory && item.Location.IsLocal && FileFormats.Classify(item.Name) == FileFamily.SystemPreview)
            {
                result = await ReadSpecialThumbnailAsync(item.Location, Math.Clamp(pixelSide, 1, 1024), token);
                token.ThrowIfCancellationRequested();
                if (ContentDisplayIssues.Capture(item.Location) != stamp)
                { result?.Dispose(); result = null; throw new ContentSourceChangedException(); }
                ContentDisplayIssues.Set(item.Location, ContentDisplayScope.Preview, null, stamp);
                return result;
            }
            // Read only the declared cover for web publications.
            if(!item.IsDirectory&&item.Location.IsLocal&&FileFormats.IsWebBook(item.Name))
            {
                var absent=false;
                result=await Task.Run(async()=>
                {
                    using var cover = FileFormats.IsKindleBook(item.Name)
                        ? await KindleBookPackage.ReadCoverAsync(item.Location.FilePath, token)
                        : await EpubDocument.ReadCoverAsync(item.Location.FilePath, token);
                    if(cover is null){absent=true;return null;}
                    using var pixels=await ImageReadGate.EnterPreviewAsync(token);
                    using var stream=new MemoryStream(cover.Bytes,false);
                    return StreamImageDecoder.Decode(stream,true,default,token,out _,pixelSide,cover.Name);
                },token);
                token.ThrowIfCancellationRequested();
                if(ContentDisplayIssues.Capture(item.Location)!=stamp){result?.Dispose();result=null;throw new ContentSourceChangedException();}
                if(absent)confirmedNoCover?.Invoke();
                ContentDisplayIssues.Set(item.Location,ContentDisplayScope.Preview,null,stamp);
                return result;
            }
            // Supported archives use their bounded member reader, avoiding an
            // opaque system archive preview request ahead of ordinary thumbnails.
            var systemAttempted = !item.IsDirectory && item.Location.IsLocal && !FileFormats.IsReadableArchive(item.Name)
                && systemProvider?.Supports(item.Location)==true;
            if (systemAttempted)
            {
                result = await TrySystemThumbnailAsync(item.Location, pixelSide, token);
                token.ThrowIfCancellationRequested();
                if (result is not null)
                {
                    if (ContentDisplayIssues.Capture(item.Location) != stamp)
                    { result.Dispose(); result = null; throw new ContentSourceChangedException(); }
                    ContentDisplayIssues.Set(item.Location, ContentDisplayScope.Preview, null, stamp);
                    return result;
                }
            }
            // Dedicated PDF reading and the existing Windows cover path are independent.
            if (!UsesSystemThumbnails && !item.IsDirectory && item.Location.IsLocal && FileFormats.IsPdf(item.Name))
            {
                try
                {
                    result = await Task.Run(async () =>
                    {
                        // Opening, streaming and worker disposal must all stay off the scroll thread.
                        await using var pages = await OfficeDocumentPages.OpenPdfAsync(item.Location.FilePath, null, token, coverOnly: true).ConfigureAwait(false);
                        return await pages.RenderAsync(0, new(pixelSide, pixelSide), token, preview: true).ConfigureAwait(false);
                    }, token).ConfigureAwait(false);
                    if (ContentDisplayIssues.Capture(item.Location) != stamp)
                    { result.Dispose(); result = null; throw new ContentSourceChangedException(); }
                    ContentDisplayIssues.Set(item.Location, ContentDisplayScope.Preview, null, stamp);
                    return result;
                }
                catch (PdfPasswordException)
                {
                    ContentDisplayIssues.Set(item.Location, ContentDisplayScope.Preview, "PDF 已加密，请打开后输入密码。", stamp);
                    return null;
                }
            }
            var image = item;
            var coverRead = false;
            if (item.IsDirectory || item.Location.IsLocal && FileFormats.IsReadableArchive(item.Name))
            {
                var location = item.IsDirectory ? item.Location : ZipContentSource.Root(item.Location.FilePath);
                var source = sources.Resolve(location);
                if (source is IFolderCoverStreamSource streamed)
                {
                    result = await Task.Run(async () =>
                    {
                        // ZIP/TAR also build their index and prepare a bounded
                        // member before decoding. Never hold Pixels during this IO.
                        using var read = await PrepareArchiveCoverAsync();
                        if (read is null) { sourceHasNoCover = true; return null; }
                        using var permit = await ImageReadGate.EnterPreviewAsync(token);
                        return StreamImageDecoder.Decode(read.Stream, !read.Item.Location.IsLocal, default, token, out _, pixelSide, read.Item.Name);

                        async Task<ContentRead?> PrepareArchiveCoverAsync()
                        {
                            using var preparation = await ArchiveReadGate.EnterPreviewAsync(item, source is IBufferedArchiveContentSource, token);
                            return await streamed.OpenCoverAsync(location, token);
                        }
                    }, token);
                    coverRead = true;
                }
                else
                {
                    image = (selectedFolderCover ?? await FindLocalCoverAsync(location, token))!;
                    if (image is null) return null;
                }
            }
            if (!coverRead && image != item)
            {
                if (availability.IsDataLess(image.Location)) return null;
                await availability.PrepareAsync(image.Location, token);
            }
            if (!coverRead && !systemAttempted && systemProvider is not null
                && (UsesSystemThumbnails || !FileFormats.CanReadInternally(image.Name)))
            {
                result = await TrySystemThumbnailAsync(image.Location, pixelSide, token);
            }
            if (!coverRead && result is null && (UsesSystemThumbnails || FileFormats.CanReadInternally(image.Name)))
                result = await Task.Run(async () =>
            {
                using var permit = await ImageReadGate.EnterPreviewAsync(token);
                using var stream = await sources.Resolve(image.Location).OpenReadAsync(image.Location, token);
                try { return StreamImageDecoder.Decode(stream, !image.Location.IsLocal, default, token, out _, pixelSide, image.Name); }
                catch (InvalidDataException) when (UsesSystemThumbnails && !FileFormats.CanReadInternally(image.Name))
                { return null; } // Non-image content is a normal icon fallback, not a broken image.
            }, token);
            token.ThrowIfCancellationRequested();
            // A native/system provider may finish after an external replacement.
            // Its bitmap belongs to the old file even when this path still exists.
            if (ContentDisplayIssues.Capture(item.Location) != stamp)
            { result?.Dispose(); result = null; throw new ContentSourceChangedException(); }
            if ((item.IsDirectory || item.Location.IsLocal) && FileFormats.IsReadableArchive(item.Location.FilePath) && ArchiveHealth.DamagedMember(item.Location.FilePath) is not null)
            { result?.Dispose(); return null; }
            if (result is null && sourceHasNoCover) confirmedNoCover?.Invoke();
            if (result is not null) ContentDisplayIssues.Set(item.Location, ContentDisplayScope.Preview, null, stamp);
            else if (!item.IsDirectory && !item.IsPackage)
                ContentDisplayIssues.Set(item.Location, ContentDisplayScope.Preview,
                    !UsesSystemThumbnails && FilePlaceholderPages.IsUnsupported(item.Location) && !FileFormats.IsReadableArchive(item.Name)
                        ? ContentDisplayIssues.Unsupported(item.Location) : null, stamp);
            return result;
        }
        catch (OperationCanceledException) { result?.Dispose(); throw; }
        // A broken thumbnail must not prevent browsing other entries.
        catch (Exception error)
        {
            result?.Dispose();
            token.ThrowIfCancellationRequested();
            ContentDisplayIssues.Set(item.Location, ContentDisplayScope.Preview, ContentDisplayIssues.Reason(item.Location, error), stamp);
            return null;
        }
    }

    private async Task<Bitmap?> ReadSpecialThumbnailAsync(ContentLocation location, int side, CancellationToken token)
    {
        var extension = Path.GetExtension(location.FilePath).ToLowerInvariant();
        Bitmap? embedded = null;
        try
        {
            try
            {
                embedded = await Task.Run(() => extension switch
                {
                    ".psd" or ".psb" or ".dwg" => EmbeddedSpecialThumbnail.ReadAsync(location.FilePath, side, token),
                    _ => VectorThumbnail.ReadAsync(location.FilePath, side, token)
                }, token);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                or NotSupportedException or PdfPasswordException)
            { System.Diagnostics.Trace.WriteLine($"File thumbnail unavailable: {error.Message}"); }

            token.ThrowIfCancellationRequested();
            // As with other externally opened files, let the provider decide
            // whether it can produce a thumbnail when the built-in read falls short.
            if (systemProvider is not null && extension is not (".svg" or ".svgz") &&
                (embedded is null || Math.Max(embedded.PixelSize.Width, embedded.PixelSize.Height) < side))
            {
                // Request cancellation promptly when an embedded preview is already available.
                using var upgrade = CancellationTokenSource.CreateLinkedTokenSource(token);
                if (embedded is not null) upgrade.CancelAfter(TimeSpan.FromSeconds(1));
                try
                {
                    var native = await TrySystemThumbnailAsync(location, side, upgrade.Token);
                    if (native is not null)
                    {
                        if (!upgrade.IsCancellationRequested && (embedded is null || Area(native) > Area(embedded))) return native;
                        native.Dispose();
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested && upgrade.IsCancellationRequested) { }

                if (systemProvider is MacSystemThumbnailProvider
                    && extension is ".psd" or ".psb")
                {
                    try
                    {
                        var composite = await Task.Run(() => EmbeddedSpecialThumbnail.ReadMacPhotoshopCompositeAsync(location.FilePath, side, token), token);
                        if (composite is not null)
                        {
                            if (embedded is null || Area(composite) > Area(embedded)) return composite;
                            composite.Dispose();
                        }
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                    { System.Diagnostics.Trace.WriteLine($"Photoshop composite unavailable: {error.Message}"); }
                }
            }
            if ((embedded is null || Math.Max(embedded.PixelSize.Width, embedded.PixelSize.Height) < side)
                && extension is ".dwg" or ".dxf" or ".eps" or ".epsi" or ".epsf")
            {
                var rendered = await Task.Run(() => VectorThumbnail.TryExternalAsync(location.FilePath, side, token), token);
                if (rendered is not null)
                {
                    if (embedded is null || Area(rendered) > Area(embedded)) return rendered;
                    rendered.Dispose();
                }
            }
            var result = embedded;
            embedded = null;
            return result;
        }
        finally { embedded?.Dispose(); }
    }

    private static long Area(Bitmap bitmap) => (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height;

    private async Task<Bitmap?> TrySystemThumbnailAsync(ContentLocation location, int pixelSide, CancellationToken token)
    {
        try { return await systemProvider!.ReadAsync(location, pixelSide, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine($"System thumbnail unavailable: {error.Message}");
            return null;
        }
    }
}
