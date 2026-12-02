using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LazyCat.Core;

namespace LazyCat.Services;

// Each attached image owns one request/bitmap. No path cache survives recycling or refresh.
public sealed class TreeSystemIconLoader(ISystemIconProvider? provider = null) : IDisposable
{
    private readonly ISystemIconProvider provider = provider ?? new PlatformSystemIconProvider(32, sidebarSymbols: true);
    private readonly Dictionary<Image, Request> active = new();
    private readonly ResourceLoadGate slots = new(2);
    private bool stopped;
    private Bitmap? defaultDriveIcon;
    private readonly CancellationTokenSource driveLifetime=new();
    private bool driveIconRequested,driveIconCompleted;
    private readonly HashSet<Image> driveImages = new();

    private sealed class Request(FolderNode node)
    {
        public FolderNode Node { get; } = node;
        public CancellationTokenSource Cancellation { get; } = new();
        public Bitmap? Bitmap { get; set; }
        public bool Completed { get; set; }
    }

    public void Attach(Image image, FolderNode node)
    {
        if (stopped) return;
        // All Windows drives share one native stock icon and one admitted request.
        if (OperatingSystem.IsWindows() && node.IsDriveRoot)
        {
            Detach(image);
            driveImages.Add(image);
            image.Source = defaultDriveIcon;
            if(!driveIconRequested){driveIconRequested=true;_=LoadDriveIconAsync();}
            return;
        }
        if (node.IsSection || node.IsPlaceholder || !node.Location.IsLocal && !node.IsArchiveRoot) { Detach(image); return; }
        if (active.TryGetValue(image, out var existing) && ReferenceEquals(existing.Node, node)) return;
        Detach(image);
        var request = new Request(node);
        active.Add(image, request);
        _ = LoadAsync(image, request);
    }
    private async Task LoadDriveIconAsync()
    {
        try
        {
            var bitmap=await PlatformSystemIconProvider.ReadDefaultDriveIconAsync(driveLifetime.Token);
            if(stopped){bitmap?.Dispose();return;}
            defaultDriveIcon=bitmap;
            foreach(var image in driveImages)image.Source=bitmap;
        }
        catch(OperationCanceledException){}
        catch(Exception error){System.Diagnostics.Trace.WriteLine("Drive icon unavailable: "+error.Message);}
        finally{driveIconCompleted=true;if(stopped)driveLifetime.Dispose();}
    }

    public void Detach(Image image)
    {
        if (driveImages.Remove(image)) image.Source = null;
        if (!active.Remove(image, out var request)) return;
        image.Source = null;
        if (!request.Completed) request.Cancellation.Cancel();
        request.Bitmap?.Dispose();
    }

    public void Refresh()
    {
        foreach (var (image, request) in active.ToArray())
        {
            Detach(image);
            Attach(image, request.Node);
        }
    }

    private async Task LoadAsync(Image image, Request request)
    {
        IDisposable? admission = null;
        try
        {
            var token = request.Cancellation.Token;
            using var urgency = ContentWorkScheduler.Use(ContentWorkPriority.Visible);
            admission = await slots.EnterAsync(token);
            var node = request.Node;
            var bitmap = await provider.ReadAsync(new ContentItem(node.IsArchiveRoot ? ContentLocation.Local(node.Location.FilePath) : node.Location,
                node.Name, !node.IsArchiveRoot, null), token);
            if (token.IsCancellationRequested || !active.TryGetValue(image, out var current) || !ReferenceEquals(current, request))
                bitmap?.Dispose();
            else
            {
                request.Bitmap = bitmap;
                image.Source = bitmap;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"Tree icon unavailable: {ex.Message}"); }
        finally
        {
            admission?.Dispose();
            request.Completed = true;
            request.Cancellation.Dispose();
        }
    }

    public void Dispose()
    {
        if (stopped) return;
        stopped = true;
        driveLifetime.Cancel();
        if(!driveIconRequested||driveIconCompleted)driveLifetime.Dispose();
        foreach (var image in active.Keys.ToArray()) Detach(image);
        foreach (var image in driveImages.ToArray()) Detach(image);
        defaultDriveIcon?.Dispose();
        defaultDriveIcon = null;
    }
}
