using System.Runtime.InteropServices;
using LazyCat.Core;

namespace LazyCat.Services;

// A thumbnail is not proof that a file has playable audio or video tracks.
public static class MacMediaSupport
{
    internal enum Tracks { None, Audio, Video }
    private static readonly object gate = new();
    private static readonly Dictionary<string, (SourceVersion Stamp, Tracks Kind)> cache = new(FileOrdering.PathComparer);
    public static async Task<bool> ReadAsync(ContentLocation location, CancellationToken token) =>
        await ReadTracksAsync(location, token).ConfigureAwait(false) != Tracks.None;

    internal static async Task<Tracks> ReadTracksAsync(ContentLocation location, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsMacOS() || !location.IsLocal || !FileFormats.IsMedia(location.FilePath)) return Tracks.None;
        var stamp = ContentDisplayIssues.Capture(location);
        if (!stamp.Exists || !FileAvailability.CanPreviewPath(location.FilePath)) return Tracks.None;
        lock (gate) if (cache.TryGetValue(location.FilePath, out var hit) && hit.Stamp == stamp) return hit.Kind;
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.NativePreview, token).ConfigureAwait(false);
        var supported = await Task.Run(() => Native.Read(location.FilePath), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (ContentDisplayIssues.Capture(location) != stamp) return Tracks.None;
        lock (gate)
        {
            if (cache.Count >= 256) cache.Remove(cache.Keys.First());
            cache[location.FilePath] = (stamp, supported);
        }
        return supported;
    }
    private static class Native
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private static readonly IntPtr library = NativeLibrary.Load("/System/Library/Frameworks/AVFoundation.framework/AVFoundation");
        public static Tracks Read(string path)
        {
            _ = library;
            var pool = Pool(); var asset = IntPtr.Zero;
            try
            {
                using var policy = BackgroundFileRead.DenyHydration(always: true);
                if (!FileAvailability.CanPreviewPath(path)) return Tracks.None;
                var name = Text(Class("NSString"), Sel("stringWithUTF8String:"), path);
                var url = Arg(Class("NSURL"), Sel("fileURLWithPath:"), name);
                asset = Init(Send(Class("AVURLAsset"), Sel("alloc")), Sel("initWithURL:options:"), url, IntPtr.Zero);
                if (asset == IntPtr.Zero || !Bool(asset, Sel("isPlayable"))) return Tracks.None;
                foreach (var (mediaType, kind) in new[] { ("vide", Tracks.Video), ("soun", Tracks.Audio) })
                {
                    var type = Text(Class("NSString"), Sel("stringWithUTF8String:"), mediaType);
                    var tracks = Arg(asset, Sel("tracksWithMediaType:"), type);
                    if (tracks != IntPtr.Zero && Integer(tracks, Sel("count")) > 0) return kind;
                }
                return Tracks.None;
            }
            finally { if (asset != IntPtr.Zero) Send(asset, Sel("release")); Pop(pool); }
        }
        [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern IntPtr Class(string value);
        [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern IntPtr Sel(string value);
        [DllImport(ObjC, EntryPoint = "objc_autoreleasePoolPush")] private static extern IntPtr Pool();
        [DllImport(ObjC, EntryPoint = "objc_autoreleasePoolPop")] private static extern void Pop(IntPtr value);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Integer(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool Bool(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Arg(IntPtr self, IntPtr selector, IntPtr arg);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Text(IntPtr self, IntPtr selector, string arg);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Init(IntPtr self, IntPtr selector, IntPtr url, IntPtr options);
    }
}
