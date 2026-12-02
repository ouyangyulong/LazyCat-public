using System.Globalization;

namespace LazyCat.Core;

public enum ContentGroupField { None, Name, Type, Modified, Size }
public sealed record ContentGroup(string Title, IReadOnlyList<ContentItem> Items);
public sealed record ContentGroup<T>(string Title, IReadOnlyList<T> Items);

public static class ContentGrouping
{
    public static IReadOnlyList<ContentGroup<T>> Groups<T>(IReadOnlyList<T> items, Func<T, ContentItem> describe,
        ContentGroupField field, bool descending = false)
    {
        if (field == ContentGroupField.None) return new[] { new ContentGroup<T>("", items) };
        var date = DateTime.Today;
        var groups = items.GroupBy(item => Key(describe(item), field, date))
            .OrderBy(group => group.Key.Order).ThenBy(group => group.Key.Title, Comparer<string>.Create(FileOrdering.CompareNames))
            .Select(group => new ContentGroup<T>(group.Key.Title, group.ToArray())).ToArray();
        return descending ? groups.Reverse().ToArray() : groups;
    }
    public static IReadOnlyList<ContentGroup> Groups(IEnumerable<ContentItem> items, ContentGroupField field, DateTime? today = null, bool descending = false)
    {
        var date = (today ?? DateTime.Today).Date;
        if (field == ContentGroupField.None) return new[] { new ContentGroup("", items.ToArray()) };
        var groups = items.GroupBy(item => Key(item, field, date))
            .OrderBy(group => group.Key.Order).ThenBy(group => group.Key.Title, Comparer<string>.Create(FileOrdering.CompareNames))
            .Select(group => new ContentGroup(group.Key.Title, group.ToArray())).ToArray();
        return descending ? groups.Reverse().ToArray() : groups;
    }

    private static (int Order, string Title) Key(ContentItem item, ContentGroupField field, DateTime today)
    {
        switch (field)
        {
            case ContentGroupField.Name:
                var first = item.DisplayName.Length == 0 ? "#" : StringInfo.GetNextTextElement(item.DisplayName).ToUpperInvariant();
                return char.IsDigit(first[0]) ? (0, "0–9") : (1, first);
            case ContentGroupField.Type:
                var extension = Path.GetExtension(item.Name).TrimStart('.').ToUpperInvariant();
                return item.IsDirectory ? (0, "文件夹") : extension.Length == 0 ? (2, "无扩展名") : (1, extension + " 文件");
            case ContentGroupField.Size:
                if (item.IsDirectory) return (0, "文件夹");
                return item.Size switch
                {
                    null => (-1, "大小未知"), 0 => (1, "空文件"), < 1024 * 1024 => (2, "小于 1 MB"),
                    < 100 * 1024 * 1024 => (3, "1 MB 至 100 MB"), _ => (4, "100 MB 及以上")
                };
            case ContentGroupField.Modified:
                if (item.ModifiedUtc is not { } modified) return (-1, "日期未知");
                var day = modified.ToLocalTime().Date;
                if (day > today) return (4, "未来日期");
                if (day == today) return (3, "今天");
                if (day >= today.AddDays(-7)) return (2, "最近 7 天");
                if (day >= today.AddDays(-30)) return (1, "最近 30 天");
                return (0, "更早");
            default: return (0, "");
        }
    }
}
