namespace LazyCat.Core;

public static class GridLayout
{
    public static int Columns(double width, int thumbnailSide = 190) =>
        Math.Max(1, (int)Math.Floor(Math.Max(0, width - 24) / (thumbnailSide + 64)));

    public static IReadOnlyList<T[]> Rows<T>(IReadOnlyList<T> items, int columns)
    {
        if (columns < 1) throw new ArgumentOutOfRangeException(nameof(columns));
        return items.Chunk(columns).ToArray();
    }

    public static int Move(int index, int delta, int count) => count == 0 ? -1
        : Math.Clamp(index < 0 ? 0 : index + delta, 0, count - 1);
}
