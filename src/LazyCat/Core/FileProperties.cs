namespace LazyCat.Core;

public enum PropertyField
{
    Name, Type, Size, Created, PixelDimensions, Resolution,
    Duration, Album, AlbumId, Artist
}

public sealed record PropertyDefinition(PropertyField Field, string Label);
public sealed record PropertyRow(PropertyField Field, string Label, string Value);
public sealed record ExifEntry(string Label, string Value);
public sealed record FilePropertySnapshot(ContentItem Item, IReadOnlyDictionary<PropertyField, string> Values,
    string? Notice = null, IReadOnlyList<ExifEntry>? Exif = null);

public static class PropertyFields
{
    public static IReadOnlyList<PropertyDefinition> All { get; } = Array.AsReadOnly(new[]
    {
        new PropertyDefinition(PropertyField.Name, "名称"),
        new(PropertyField.Type, "类型"), new(PropertyField.Size, "大小"),
        new(PropertyField.Created, "创建日期"),
        new(PropertyField.PixelDimensions, "像素尺寸"), new(PropertyField.Resolution, "DPI"),
        new(PropertyField.Duration, "时长"), new(PropertyField.Album, "唱片集"),
        new(PropertyField.AlbumId, "唱片集 ID"), new(PropertyField.Artist, "艺术家")
    });
    public static PropertyRow[] Rows(FilePropertySnapshot snapshot) => All
        .Where(d => snapshot.Values.TryGetValue(d.Field, out var value) && !string.IsNullOrWhiteSpace(value))
        .Select(d => new PropertyRow(d.Field, d.Label, snapshot.Values[d.Field]))
        .ToArray();
}
