using Avalonia.Media.Imaging;
using System.ComponentModel;
using LazyCat.Core;
using Avalonia.Media;

namespace LazyCat;

public sealed class FileEntry : INotifyPropertyChanged, IDisposable
{
    private static readonly IBrush SelectedBackground = new SolidColorBrush(Color.Parse("#355F80"));
    private Bitmap? thumbnail;
    private LazyCat.Services.PageBitmapLease? thumbnailLease;
    private Bitmap? systemIcon;
    private IDisposable? thumbnailBudget;
    private IDisposable? iconBudget;
    private IDisposable? metadataBudget;
    public event PropertyChangedEventHandler? PropertyChanged;
    public Bitmap? Thumbnail => thumbnail;
    public bool HasThumbnail => thumbnail is not null;
    public bool CanPreviewMedia { get; private set; }
    public bool ShowMediaIndicator => CanPreviewMedia;
    public Avalonia.Thickness MediaIndicatorMargin
    {
        get
        {
            var source = Thumbnail ?? SystemIcon;
            var width = 72d; var height = 88d;
            if (source is not null)
            {
                var widthLimit = HasThumbnail ? ThumbnailWidth : SystemIconSide;
                var heightLimit = HasThumbnail ? ThumbnailHeight : SystemIconSide;
                var scale = Math.Min(widthLimit / source.Size.Width, heightLimit / source.Size.Height);
                width = source.Size.Width * scale; height = source.Size.Height * scale;
            }
            return new(0, 0, Math.Max(4, (ThumbnailWidth - width) / 2 + 4), Math.Max(4, (ThumbnailHeight - height) / 2 + 4));
        }
    }
    public void SetMediaSupport(bool supported)
    {
        if (CanPreviewMedia == supported) return;
        CanPreviewMedia = supported;
        PropertyChanged?.Invoke(this, new(nameof(CanPreviewMedia)));
        PropertyChanged?.Invoke(this, new(nameof(ShowMediaIndicator)));
    }
    public FileAvailability Availability { get; private set; } = new(FileResidence.Unknown, false);
    private bool availabilityChecked;
    // Residence controls safe reading; badges additionally need affirmative
    // provider metadata. A virtual member has no independent cloud state.
    public bool ShowAvailabilityBadge => Location.IsLocal && Availability.Managed;
    public bool LocallyAvailable => ShowAvailabilityBadge && !Availability.Syncing && Availability.Residence == FileResidence.Local;
    public bool AlwaysAvailable => ShowAvailabilityBadge && !Availability.Syncing && Availability.Residence == FileResidence.Pinned;
    public bool CloudOnly => ShowAvailabilityBadge && !Availability.Syncing && Availability.Residence == FileResidence.Cloud;
    public bool Syncing => ShowAvailabilityBadge && Availability.Syncing;
    public bool AvailabilityUnknown => ShowAvailabilityBadge && !Availability.Syncing && Availability.Residence == FileResidence.Unknown;
    public string AvailabilityNotice => !ShowAvailabilityBadge ? "" : Syncing ? "同步中" : Availability.Residence switch
    { FileResidence.Local => "已在本地", FileResidence.Pinned => "始终保留在本地", FileResidence.Cloud => "内容尚未在本地就绪", _ => "本地可用状态未知" };
    public void SetAvailability(FileAvailability value)
    {
        availabilityChecked = true;
        if (Availability == value) return;
        Availability = value;
        if (!value.CanPreview) { SetThumbnail(null); SetMediaSupport(false); }
        foreach (var property in new[] { nameof(Availability), nameof(ShowAvailabilityBadge), nameof(LocallyAvailable), nameof(AlwaysAvailable), nameof(CloudOnly), nameof(Syncing), nameof(AvailabilityUnknown), nameof(AvailabilityNotice) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
    public bool IsArchiveDamaged { get; private set; }
    public void RefreshArchiveHealth()
    {
        IsArchiveDamaged = (IsDirectory || Location.IsLocal) && FileFormats.IsReadableArchive(Location.FilePath) && ArchiveHealth.DamagedMember(Location.FilePath) is not null;
        if (IsArchiveDamaged) SetThumbnail(null);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsArchiveDamaged)));
    }
    public Bitmap? SystemIcon => systemIcon;
    public bool HasSystemIcon => !HasThumbnail && systemIcon is not null;
    public bool ShowFolderIcon => IsDirectory && !HasThumbnail && systemIcon is null;
    public bool ShowFileIcon => !IsDirectory && !HasThumbnail && systemIcon is null;
    public ContentItem Item { get; }
    public ContentLocation Location => Item.Location;
    public IBrush SelectionBackground { get; private set; } = Brushes.Transparent;
    public bool IsSelected { get; private set; }
    public bool IsCurrent { get; private set; }
    internal void SetCurrent(bool current)
    {
        if (IsCurrent == current) return;
        IsCurrent = current;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCurrent)));
    }
    public string SearchFolder { get; private set; } = "";
    public bool ShowSearchFolder => SearchFolder.Length > 0;
    public string? SearchResultHint => ShowSearchFolder ? $"{Name}\n{Location.DisplayPath}" : null;
    public void SetSearchRoot(ContentLocation root)
    {
        var relative = System.IO.Path.GetRelativePath(root.FilePath, System.IO.Path.GetDirectoryName(Location.FilePath)!);
        SearchFolder = relative == "." ? "当前文件夹" : relative;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SearchFolder)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowSearchFolder)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SearchResultHint)));
    }
    public double TileHeight { get; private set; } = 244;
    public double ThumbnailWidth { get; private set; } = 190;
    public double ThumbnailHeight { get; private set; } = 190;
    public double ThumbnailSide => ThumbnailWidth;
    public double TileWidth => ThumbnailSide + 16;
    public double ItemWidth => TileWidth + 32;
    public double SystemIconSide => Math.Min(ThumbnailWidth, ThumbnailHeight) / 2;
    public void SetThumbnailSide(double side) => SetThumbnailDimensions(side, side);
    public void SetThumbnailDimensions(double width, double height)
    {
        if (ThumbnailWidth == width && ThumbnailHeight == height) return;
        ThumbnailWidth = width; ThumbnailHeight = height;
        foreach (var property in new[] { nameof(ThumbnailWidth), nameof(ThumbnailHeight), nameof(ThumbnailSide), nameof(TileWidth), nameof(ItemWidth), nameof(SystemIconSide), nameof(MediaIndicatorMargin) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
    public void SetTileHeight(double value)
    {
        if (TileHeight == value) return;
        TileHeight = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TileHeight)));
    }

    public void SetSelected(bool selected)
    {
        if (IsSelected == selected) return;
        IsSelected = selected;
        SelectionBackground = selected ? SelectedBackground : Brushes.Transparent;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectionBackground)));
    }

    public void SetThumbnail(Bitmap? value)
    {
        if (availabilityChecked && !Availability.CanPreview) { value?.Dispose(); value = null; }
        if (IsArchiveDamaged) { value?.Dispose(); value = null; }
        IDisposable? reservation = null;
        try { if (value is not null) reservation = ResourceBudget.Shared.Reserve("preview-pixels", checked((long)value.PixelSize.Width * value.PixelSize.Height * 4)); }
        catch { value?.Dispose(); throw; }
        if (thumbnailLease is not null) { thumbnailLease.Dispose(); thumbnailLease = null; }
        else thumbnail?.Dispose();
        thumbnailBudget?.Dispose(); thumbnailBudget = reservation;
        thumbnail = value;
        foreach (var property in new[] { nameof(Thumbnail), nameof(HasThumbnail), nameof(HasSystemIcon), nameof(ShowFolderIcon), nameof(ShowFileIcon), nameof(MediaIndicatorMargin) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
    public void SetThumbnailLease(LazyCat.Services.PageBitmapLease? value)
    {
        SetThumbnail(null);
        if (value is not null && (IsArchiveDamaged || availabilityChecked && !Availability.CanPreview)) { value.Dispose(); return; }
        thumbnailLease = value; thumbnail = value?.Bitmap;
        PropertyChanged?.Invoke(this, new(nameof(ShowMediaIndicator)));
        foreach (var property in new[] { nameof(Thumbnail), nameof(HasThumbnail), nameof(HasSystemIcon), nameof(ShowFolderIcon), nameof(ShowFileIcon), nameof(MediaIndicatorMargin) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
    public void SetSystemIcon(Bitmap? value)
    {
        IDisposable? reservation = null;
        try { if (value is not null) reservation = ResourceBudget.Shared.Reserve("icon-pixels", checked((long)value.PixelSize.Width * value.PixelSize.Height * 4)); }
        catch { value?.Dispose(); throw; }
        systemIcon?.Dispose();
        iconBudget?.Dispose(); iconBudget = reservation;
        systemIcon = value;
        foreach (var property in new[] { nameof(SystemIcon), nameof(HasSystemIcon), nameof(ShowFolderIcon), nameof(ShowFileIcon), nameof(MediaIndicatorMargin) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
    public void Dispose() { if (thumbnailLease is not null) thumbnailLease.Dispose(); else thumbnail?.Dispose(); thumbnailLease = null; thumbnail = null; thumbnailBudget?.Dispose(); thumbnailBudget = null; systemIcon?.Dispose(); systemIcon = null; iconBudget?.Dispose(); iconBudget = null; metadataBudget?.Dispose(); metadataBudget = null; }
    public string Path => Location.DisplayPath;
    public string Name => Item.Name;
    public string DisplayName => LazyCat.Services.GlyphSafeText.ForLayout(Item.DisplayName);
    public bool IsDirectory => Item.IsDirectory;
    public string Kind => Item.IsPackage ? (System.IO.Path.GetExtension(Name).Equals(".app", StringComparison.OrdinalIgnoreCase) ? "应用程序" : "macOS 软件包")
        : IsDirectory ? "文件夹" : System.IO.Path.GetExtension(Name).ToLowerInvariant() switch
    {
        ".doc" or ".docx" => "Word 文档",
        ".xls" or ".xlsx" or ".csv" => "表格",
        ".pdf" => "PDF 文档",
        ".ofd" => "OFD 文档",
        ".txt" => "文本文档",
        ".md" => "Markdown 文档",
        ".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp" or ".gif" => "图片",
        "" => "文件",
        var extension => extension.TrimStart('.').ToUpperInvariant() + " 文件"
    };
    public string Size { get; }

    public FileEntry(ContentItem item)
    {
        metadataBudget = ResourceBudget.Shared.Reserve("directory-view", 2048L + item.Name.Length * 4L);
        Item = item;
        try
        {
            RefreshArchiveHealth();
            Size = item.Size is long size ? FormatSize(size) : "";
        }
        catch { metadataBudget.Dispose(); metadataBudget = null; throw; }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:0.#} KB",
        < 1024 * 1024 * 1024 => $"{bytes / (1024d * 1024):0.#} MB",
        _ => $"{bytes / (1024d * 1024 * 1024):0.#} GB"
    };
}
