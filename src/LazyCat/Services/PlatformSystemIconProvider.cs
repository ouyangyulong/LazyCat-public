using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LazyCat.Core;
using static LazyCat.Core.WindowsShellFileInfo;

namespace LazyCat.Services;

public interface ISystemIconProvider
{
    Task<Bitmap?> ReadAsync(ContentItem item, CancellationToken token);
    Task<Bitmap?> ReadTypeAsync(ContentItem item, CancellationToken token) => ReadAsync(item, token);
}

public sealed class PlatformSystemIconProvider(int macPixelWidth = 256, bool sidebarSymbols = false) : ISystemIconProvider
{
    public static async Task<Bitmap?> ReadDefaultDriveIconAsync(CancellationToken token)
    {
        if(!OperatingSystem.IsWindows())return null;
        using var admission=await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Icons,token,ContentWorkPriority.Visible);
        var result=await Task.Run(WindowsIcon.ReadDefaultDriveIcon,token);
        if(token.IsCancellationRequested){result?.Dispose();token.ThrowIfCancellationRequested();}
        return result;
    }
    public Task<Bitmap?> ReadAsync(ContentItem item, CancellationToken token) => ReadAsync(item, false, token);
    public Task<Bitmap?> ReadTypeAsync(ContentItem item, CancellationToken token) => ReadAsync(item, true, token);

    private async Task<Bitmap?> ReadAsync(ContentItem item, bool typeOnly, CancellationToken token)
    {
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Icons, token, ContentWorkPriority.Visible);
        token.ThrowIfCancellationRequested();
        Bitmap? result = null;
        try
        {
            if (OperatingSystem.IsWindows())
                result = await Task.Run(() => OperatingSystem.IsWindows()
                    ? !typeOnly && sidebarSymbols && !item.IsDirectory && FileFormats.IsReadableArchive(item.Location.FilePath)
                        ? WindowsIcon.ReadArchiveType() : typeOnly || !item.Location.IsLocal || !WindowsVolumes.CanReadInBackground(item.Location.FilePath)
                            || !FileAvailability.CanPreviewPath(item.Location.FilePath)
                            ? WindowsIcon.Read(item.IsDirectory ? "folder" : Path.GetExtension(item.Name), item.IsDirectory, true)
                            : WindowsIcon.Read(item.Location.FilePath, item.IsDirectory) : null, token);
            else if (OperatingSystem.IsMacOS())
            {
                using var image = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    token.ThrowIfCancellationRequested();
                    var useType = typeOnly || !item.Location.IsLocal;
                    return MacIcon.Capture(useType ? item.Name : item.Location.FilePath, macPixelWidth, sidebarSymbols && !useType, useType);
                });
                // Only the retained CGImage crosses threads. NSWorkspace, NSImage and
                // representation selection stay on AppKit's thread. Keep ownership
                // until the worker really finishes, even when cancellation arrives.
                if (image is not null)
                    result = await Task.Run(() => MacIcon.Render(image, macPixelWidth, token), token);
            }
            if (token.IsCancellationRequested)
            {
                result?.Dispose();
                token.ThrowIfCancellationRequested();
            }
            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"System icon unavailable: {item.Name}: {ex.Message}"); result?.Dispose(); return null; }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static class WindowsIcon
    {
        // ZIP and CBZ are reading folders in the sidebar. A CBZ with no file
        // association must still look like an archive, rather than a blank page.
        public static Bitmap? ReadArchiveType()
        {
            var initialized = CoInitializeEx(IntPtr.Zero, 2) >= 0;
            var info = new ShellFileInfo();
            try
            {
                if (SHGetFileInfoW(".zip", 0x80, ref info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x4110) == IntPtr.Zero
                    || info.Icon == IntPtr.Zero) return null;
                return ConvertIcon(info.Icon, 32, false);
            }
            finally
            {
                if (info.Icon != IntPtr.Zero) DestroyIcon(info.Icon);
                if (initialized) CoUninitialize();
            }
        }
        public static Bitmap? Read(string path, bool directory, bool typeOnly = false)
        {
            // Use the real path, not SHGFI_USEFILEATTRIBUTES: customized folders and
            // per-file icons must come from the Shell's current icon selection.
            var initialized = CoInitializeEx(IntPtr.Zero, 2) >= 0;
            var info = new ShellFileInfo();
            try
            {
                var root = !typeOnly && directory && FileOrdering.PathComparer.Equals(Path.TrimEndingDirectorySeparator(path),
                    Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path) ?? ""));
                // Drive roots use their real Shell identity, never a generic directory image.
                var factoryImage = root || typeOnly ? null : ReadShellImage(path);
                if (factoryImage is not null) return factoryImage;
                var size = (uint)Marshal.SizeOf<ShellFileInfo>();
                if (SHGetFileInfoW(path, typeOnly ? directory ? 0x10u : 0x80u : 0, ref info, size, typeOnly ? 0x4110u : 0x4100u) == IntPtr.Zero || info.Icon == IntPtr.Zero)
                {
                    if (info.Icon != IntPtr.Zero) DestroyIcon(info.Icon);
                    info = new ShellFileInfo();
                    if (root) return ReadDriveFallback(path);
                    // Some handlers fail for unreadable/corrupt files. Only after
                    // real-path lookup fails, ask for the registered type icon.
                    var typePath = directory ? path : Path.GetExtension(path);
                    if (string.IsNullOrEmpty(typePath)) typePath = "file";
                    if (SHGetFileInfoW(typePath, directory ? 0x10u : 0x80u, ref info, size, 0x4110) == IntPtr.Zero || info.Icon == IntPtr.Zero)
                    {
                        if (info.Icon != IntPtr.Zero) DestroyIcon(info.Icon);
                        info = new ShellFileInfo();
                        // Last native fallback: Windows' generic file/folder icon.
                        if (SHGetFileInfoW("file", directory ? 0x10u : 0x80u, ref info, size, 0x4110) == IntPtr.Zero || info.Icon == IntPtr.Zero)
                            return null;
                    }
                }
                // The Shell image lists expose native 256/48 px artwork. If a
                // jumbo list merely pads a small icon, prefer the 48 px list.
                foreach (var (list, pixels) in new[] { (4, 256), (2, 48) })
                {
                    var iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
                    IntPtr images = IntPtr.Zero, icon = IntPtr.Zero;
                    try
                    {
                        if (SHGetImageList(list, ref iid, out images) < 0 || images == IntPtr.Zero) continue;
                        // Microsoft documents IImageList as castable to HIMAGELIST.
                        icon = ImageList_GetIcon(images, info.IconIndex, 1);
                        if (icon == IntPtr.Zero) continue;
                        var large = ConvertIcon(icon, pixels, list == 4);
                        if (large is not null) return large;
                    }
                    finally
                    {
                        if (icon != IntPtr.Zero) DestroyIcon(icon);
                        if (images != IntPtr.Zero) Marshal.Release(images);
                    }
                }
                return ConvertIcon(info.Icon, 64, false);
            }
            finally
            {
                if (info.Icon != IntPtr.Zero) DestroyIcon(info.Icon);
                if (initialized) CoUninitialize();
            }
        }

        internal static Bitmap? ReadDefaultDriveIcon() => ReadStockIcon(8); // SIID_DRIVEFIXED

        private static Bitmap? ReadDriveFallback(string path)
        {
            var kind = 58; // SIID_DRIVEUNKNOWN; never SIID_FOLDER.
            try
            {
                kind = new DriveInfo(path).DriveType switch
                {
                    DriveType.Fixed => 8, DriveType.Removable => 7, DriveType.Network => 9,
                    DriveType.CDRom => 11, DriveType.Ram => 12, _ => 58
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            return ReadStockIcon(kind);
        }

        private static Bitmap? ReadStockIcon(int kind)
        {
            var stock = new StockIconInfo { Size = (uint)Marshal.SizeOf<StockIconInfo>() };
            try
            {
                return SHGetStockIconInfo(kind, 0x100, ref stock) >= 0 && stock.Icon != IntPtr.Zero
                    ? ConvertIcon(stock.Icon, 32, false) : null;
            }
            finally { if (stock.Icon != IntPtr.Zero) DestroyIcon(stock.Icon); }
        }

        private static Bitmap? ReadShellImage(string path)
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            IShellItemImageFactory? factory = null;
            try
            {
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory) < 0 || factory is null) return null;
                foreach (var size in new[] { 256 })
                {
                    IntPtr handle = IntPtr.Zero, dc = IntPtr.Zero;
                    try
                    {
                        // ICONONLY preserves custom icons; do not request cached-only
                        // results, since a new process must also extract uncached icons.
                        if (factory.GetImage(new NativeSize { Width = size, Height = size }, 5, out handle) < 0 || handle == IntPtr.Zero) continue;
                        if (GetObjectW(handle, Marshal.SizeOf<NativeBitmap>(), out var native) == 0 || native.Width <= 0 || native.Height <= 0 || native.Width > 512 || native.Height > 512) continue;
                        var header = new BitmapInfoHeader { Size = 40, Width = native.Width, Height = -native.Height, Planes = 1, BitCount = 32 };
                        var bytes = new byte[native.Width * native.Height * 4];
                        dc = CreateCompatibleDC(IntPtr.Zero);
                        if (dc == IntPtr.Zero || GetDIBits(dc, handle, 0, (uint)native.Height, bytes, ref header, 0) == 0) continue;
                        if (!Enumerable.Range(0, bytes.Length / 4).Any(i => bytes[i * 4 + 3] != 0)) continue;
                        // A successful GetImage can return a tiny class icon inside
                        // a jumbo canvas, sometimes with a white frame. Validate the
                        // artwork, then use the native 48px list if it is only padding.
                        var bitmap = CreateIconBitmap(bytes, native.Width, native.Height, requireLargeArtwork: true);
                        if (bitmap is not null) return bitmap;
                    }
                    finally { if (handle != IntPtr.Zero) DeleteObject(handle); if (dc != IntPtr.Zero) DeleteDC(dc); }
                }
                return null;
            }
            catch (COMException) { return null; }
            finally { if (factory is not null) Marshal.ReleaseComObject(factory); }
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(NativeSize size, uint flags, out IntPtr bitmap);
        }
        [StructLayout(LayoutKind.Sequential)] private struct NativeSize { public int Width, Height; }
        [StructLayout(LayoutKind.Sequential)] private struct NativeBitmap
        {
            public int Type, Width, Height, WidthBytes;
            public ushort Planes, BitsPixel;
            public IntPtr Bits;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? factory);
        [DllImport("gdi32.dll", ExactSpelling = true)] private static extern int GetObjectW(IntPtr bitmap, int size, out NativeBitmap value);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint rows, [Out] byte[] bytes, ref BitmapInfoHeader info, uint usage);

        private static Bitmap? ConvertIcon(IntPtr icon, int size, bool rejectPadded)
        {
                var black = Render(icon, 0, size);
                var white = Render(icon, 255, size);
                if (black is null || white is null) return null;
                // Two backgrounds reconstruct transparency for both alpha and
                // legacy mask icons. Black RGB is already premultiplied.
                for (var i = 0; i < black.Length; i += 4)
                    black[i + 3] = (byte)Math.Clamp(255 - white[i] + black[i], 0, 255);
                return CreateIconBitmap(black, size, size, rejectPadded);
        }

        private static Bitmap? CreateIconBitmap(byte[] bytes, int width, int height, bool requireLargeArtwork)
        {
                var minX = width; var minY = height; var maxX = -1; var maxY = -1; var occupied = 0;
                for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                        if (bytes[(y * width + x) * 4 + 3] > 16)
                        {
                            minX = Math.Min(minX, x); minY = Math.Min(minY, y);
                            maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); occupied++;
                        }
                if (maxX < 0 || (requireLargeArtwork &&
                    (Math.Max(maxX - minX + 1, maxY - minY + 1) < 96 || occupied < width * height * 0.15))) return null;
                // Preserve a small antialiasing margin, not the Shell's jumbo padding.
                minX = Math.Max(0, minX - 2); minY = Math.Max(0, minY - 2);
                maxX = Math.Min(width - 1, maxX + 2); maxY = Math.Min(height - 1, maxY + 2);
                var croppedWidth = maxX - minX + 1; var croppedHeight = maxY - minY + 1;
                var bitmap = new WriteableBitmap(new PixelSize(croppedWidth, croppedHeight), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                try
                {
                    using var pixels = bitmap.Lock();
                    for (var row = 0; row < croppedHeight; row++)
                        Marshal.Copy(bytes, ((row + minY) * width + minX) * 4, IntPtr.Add(pixels.Address, row * pixels.RowBytes), croppedWidth * 4);
                    return bitmap;
                }
                catch { bitmap.Dispose(); throw; }
        }

        private static byte[]? Render(IntPtr icon, byte background, int size)
        {
            var dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            var header = new BitmapInfoHeader
            {
                Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32, ImageSize = (uint)(size * size * 4)
            };
            IntPtr dib = IntPtr.Zero, previous = IntPtr.Zero;
            try
            {
                dib = CreateDIBSection(dc, ref header, 0, out var bits, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero || bits == IntPtr.Zero) return null;
                previous = SelectObject(dc, dib);
                if (previous == IntPtr.Zero || previous == new IntPtr(-1)) return null;
                var bytes = Enumerable.Repeat(background, size * size * 4).ToArray();
                Marshal.Copy(bytes, 0, bits, bytes.Length);
                if (!DrawIconEx(dc, 0, 0, icon, size, size, 0, IntPtr.Zero, 3)) return null;
                GdiFlush();
                Marshal.Copy(bits, bytes, 0, bytes.Length);
                return bytes;
            }
            finally
            {
                if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
                if (dib != IntPtr.Zero) DeleteObject(dib);
                DeleteDC(dc);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StockIconInfo
        {
            public uint Size;
            public IntPtr Icon;
            public int SystemImageIndex, IconIndex;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string? Path;
        }
        [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int SHGetStockIconInfo(int kind, uint flags, ref StockIconInfo info);

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            public uint Size;
            public int Width, Height;
            public ushort Planes, BitCount;
            public uint Compression, ImageSize;
            public int XPelsPerMeter, YPelsPerMeter;
            public uint ColorsUsed, ColorsImportant;
        }
        [DllImport("shell32.dll", ExactSpelling = true)] private static extern int SHGetImageList(int list, ref Guid iid, out IntPtr images);
        [DllImport("comctl32.dll", ExactSpelling = true)] private static extern IntPtr ImageList_GetIcon(IntPtr images, int index, uint flags);
        [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint flags);
        [DllImport("ole32.dll")] private static extern void CoUninitialize();
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, uint step, IntPtr brush, uint flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    }

    private static class MacIcon
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        private static readonly IntPtr AppKit = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        private static readonly IntPtr CoreGraphics = NativeLibrary.Load(CG);
        private static readonly IntPtr SrgbName = Marshal.ReadIntPtr(NativeLibrary.GetExport(CoreGraphics, "kCGColorSpaceSRGB"));
        public sealed class ImageHandle : Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid
        {
            // Own a retain independently of the main-thread autorelease pool.
            public static ImageHandle Retain(IntPtr image) => new(CGImageRetain(image));
            private ImageHandle(IntPtr image) : base(true) => SetHandle(image);
            public IntPtr Image => handle;
            protected override bool ReleaseHandle() { CGImageRelease(handle); return true; }
        }

        public static ImageHandle? Capture(string path, int pixelWidth, bool sidebarSymbol, bool typeOnly)
        {
            using var policy = BackgroundFileRead.DenyHydration(always: true);
            Dispatcher.UIThread.VerifyAccess();
            if (pixelWidth is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(pixelWidth));
            // AppKit work stays on the main thread; the pool owns temporary Cocoa objects.
            _ = AppKit;
            var pool = objc_autoreleasePoolPush();
            var ownedSymbol = IntPtr.Zero;
            try
            {
                IntPtr TypeIcon()
                {
                    var workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
                    var extension = SendString(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), Path.GetExtension(path).TrimStart('.'));
                    return SendArg(workspace, sel_registerName("iconForFileType:"), extension);
                }
                IntPtr icon;
                if (typeOnly) icon = TypeIcon();
                else if (sidebarSymbol)
                {
                    if (!OperatingSystem.IsMacOSVersionAtLeast(11)) return null;
                    var kind = FileFormats.IsReadableArchive(path) && !Directory.Exists(path) ? FolderTreeIcons.Archive
                        : FolderTreeIcons.ForMacPath(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                    var name = SendString(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), kind.SystemSymbol);
                    icon = SendSymbol(objc_getClass("NSImage"), sel_registerName("imageWithSystemSymbolName:accessibilityDescription:"), name, IntPtr.Zero);
                    if (icon == IntPtr.Zero) return null;
                    // Copy before sizing: system images may be shared/cached by AppKit.
                    icon = ownedSymbol = Send(icon, sel_registerName("copy"));
                    if (icon == IntPtr.Zero) return null;
                    SendSize(icon, sel_registerName("setSize:"), new NativeImageSize { Width = pixelWidth, Height = pixelWidth });
                }
                else
                {
                    var workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
                    var name = SendString(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), path);
                    icon = SendArg(workspace, sel_registerName("iconForFile:"), name);
                }
                if (icon == IntPtr.Zero && !typeOnly && !sidebarSymbol && !Directory.Exists(path)) icon = TypeIcon();
                if (icon == IntPtr.Zero) return null;
                // Ask AppKit for the representation at the requested size. Taking the first
                // image from a multi-resolution TIFF can enlarge a tiny cached representation.
                var rectangle = new NativeImageRect { Width = pixelWidth, Height = pixelWidth };
                var cgImage = SendCGImage(icon, sel_registerName("CGImageForProposedRect:context:hints:"),
                    ref rectangle, IntPtr.Zero, IntPtr.Zero);
                if (cgImage == IntPtr.Zero && !typeOnly && !sidebarSymbol && !Directory.Exists(path))
                {
                    var typeIcon = TypeIcon();
                    if (typeIcon != IntPtr.Zero)
                        cgImage = SendCGImage(typeIcon, sel_registerName("CGImageForProposedRect:context:hints:"), ref rectangle, IntPtr.Zero, IntPtr.Zero);
                }
                if (cgImage == IntPtr.Zero) return null;
                return ImageHandle.Retain(cgImage);
            }
            finally
            {
                if (ownedSymbol != IntPtr.Zero) Send(ownedSymbol, sel_registerName("release"));
                objc_autoreleasePoolPop(pool);
            }
        }

        public static Bitmap? Render(ImageHandle image, int pixelWidth, CancellationToken token)
        {
            using var policy = BackgroundFileRead.DenyHydration(always: true);
            token.ThrowIfCancellationRequested();
            var sourceWidth = CGImageGetWidth(image.Image); var sourceHeight = CGImageGetHeight(image.Image);
            if (sourceWidth == 0 || sourceHeight == 0) return null;
            var height = Math.Max(1, (int)Math.Round(pixelWidth * (double)sourceHeight / sourceWidth));
            if (height > 1024) return null;
            var bitmap = new WriteableBitmap(new PixelSize(pixelWidth, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            try
            {
                using var pixels = bitmap.Lock();
                var color = CGColorSpaceCreateWithName(SrgbName);
                if (color == IntPtr.Zero) throw new IOException("Cannot create icon color space.");
                IntPtr context;
                try { context = CGBitmapContextCreate(pixels.Address, (nuint)pixelWidth, (nuint)height, 8, (nuint)pixels.RowBytes, color, 0x2002); }
                finally { CGColorSpaceRelease(color); }
                if (context == IntPtr.Zero) throw new IOException("Cannot create icon bitmap context.");
                try
                {
                    var rect = new NativeImageRect { Width = pixelWidth, Height = height };
                    CGContextClearRect(context, rect);
                    CGContextSetInterpolationQuality(context, 3); // kCGInterpolationHigh
                    CGContextDrawImage(context, rect, image.Image);
                }
                finally { CGContextRelease(context); }
                token.ThrowIfCancellationRequested();
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        [DllImport(CG)] private static extern IntPtr CGImageRetain(IntPtr image);
        [DllImport(CG)] private static extern void CGImageRelease(IntPtr image);
        [DllImport(CG)] private static extern nuint CGImageGetWidth(IntPtr image);
        [DllImport(CG)] private static extern nuint CGImageGetHeight(IntPtr image);
        [DllImport(CG)] private static extern IntPtr CGColorSpaceCreateWithName(IntPtr name);
        [DllImport(CG)] private static extern void CGColorSpaceRelease(IntPtr space);
        [DllImport(CG)] private static extern IntPtr CGBitmapContextCreate(IntPtr data, nuint width, nuint height, nuint bits, nuint stride, IntPtr color, uint flags);
        [DllImport(CG)] private static extern void CGContextClearRect(IntPtr context, NativeImageRect rect);
        [DllImport(CG)] private static extern void CGContextSetInterpolationQuality(IntPtr context, int quality);
        [DllImport(CG)] private static extern void CGContextDrawImage(IntPtr context, NativeImageRect rect, IntPtr image);
        [DllImport(CG)] private static extern void CGContextRelease(IntPtr context);
        [StructLayout(LayoutKind.Sequential)] private struct NativeImageSize { public double Width, Height; }
        [StructLayout(LayoutKind.Sequential)] private struct NativeImageRect { public double X, Y, Width, Height; }
        [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendArg(IntPtr receiver, IntPtr selector, IntPtr argument);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendSymbol(IntPtr receiver, IntPtr selector, IntPtr name, IntPtr description);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendSize(IntPtr receiver, IntPtr selector, NativeImageSize size);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendCGImage(IntPtr receiver, IntPtr selector,
            ref NativeImageRect rectangle, IntPtr context, IntPtr hints);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendString(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string argument);
    }
}
