using System.Buffers.Binary;
using Avalonia;

namespace LazyCat.Services;

// Each UTF-16 unit can carry a rectangle in the rendered page's top-left coordinate system.
internal sealed record PdfPageText(string Text, byte[] Bounds, bool Recognized = false, bool RecognitionUnavailable = false,
    string? RecognitionBackend = null, bool ScanImage = false)
{
    internal const int MaximumCharacters = 100_000;
    internal const int CoordinateScale = ushort.MaxValue;
    internal static bool HasText(string text) => text.Any(IsTextCharacter);
    internal bool HasSelectableText => SelectableBoxes().Any();
    internal bool NeedsRecognition => ScanImage || !HasSelectableText;

    internal bool HasSubstantialBodyLayer()
    {
        var body = default(Rect);
        var count = 0;
        foreach (var box in SelectableBoxes())
        {
            var center = box.Center;
            if (center.X is < .12 or > .88 || center.Y is < .15 or > .85) continue;
            body = count == 0 ? box : body.Union(box);
            // A short mark or a single narrow strip cannot stand in for a body.
            if (++count >= 48 && body.Width >= .22 && body.Height >= .06) return true;
        }
        return false;
    }

    internal bool HasSelectableTextOutside(PdfPageText native)
    {
        const int gridSize = 64;
        Span<ulong> coveredRows = stackalloc ulong[gridSize];
        coveredRows.Clear();
        // Track the individual native text regions so a header and an edge label
        // do not mask all the space between them. Leave a small margin for OCR jitter.
        foreach (var box in native.BoxesFor(0, native.Text.Length))
        {
            var left = Cell(box.Left - .004);
            var right = Cell(box.Right + .004);
            var columns = (ulong.MaxValue << left) & (ulong.MaxValue >> (gridSize - 1 - right));
            var bottom = Cell(box.Bottom + .004);
            for (var row = Cell(box.Top - .004); row <= bottom; row++) coveredRows[row] |= columns;
        }
        foreach (var box in SelectableBoxes())
        {
            var center = box.Center;
            if ((coveredRows[Cell(center.Y)] & (1UL << Cell(center.X))) == 0) return true;
        }
        return false;

        static int Cell(double coordinate) => Math.Clamp((int)(coordinate * gridSize), 0, gridSize - 1);
    }

    private IEnumerable<Rect> SelectableBoxes()
    {
        for (var index = 0; index < Text.Length; index++)
        {
            if (!IsTextCharacter(Text[index]) || char.IsLowSurrogate(Text[index])) continue;
            var box = BoxAt(index);
            if (box.Width > 0) yield return box;
        }
    }

    private static bool IsTextCharacter(char value) => !char.IsWhiteSpace(value) && !char.IsControl(value) && value != '\uFFFD'
        && char.GetUnicodeCategory(value) != System.Globalization.UnicodeCategory.Format;
    internal Rect BoxAt(int index)
    {
        if ((uint)index >= (uint)(Bounds.Length / 8)) return default;
        var box = Bounds.AsSpan(index * 8, 8);
        var x = BinaryPrimitives.ReadUInt16LittleEndian(box);
        var y = BinaryPrimitives.ReadUInt16LittleEndian(box[2..]);
        var right = BinaryPrimitives.ReadUInt16LittleEndian(box[4..]);
        var bottom = BinaryPrimitives.ReadUInt16LittleEndian(box[6..]);
        return right > x && bottom > y
            ? new Rect((double)x / CoordinateScale, (double)y / CoordinateScale,
                (double)(right - x) / CoordinateScale, (double)(bottom - y) / CoordinateScale)
            : default;
    }

    internal IEnumerable<Rect> BoxesFor(int start, int length)
    {
        var pending = default(Rect);
        for (var index = start; index < start + length; index++)
        {
            var box = BoxAt(index);
            if (box.Width <= 0) continue;
            var overlap = Math.Min(pending.Bottom, box.Bottom) - Math.Max(pending.Top, box.Top);
            var tolerance = Math.Min(pending.Height, box.Height) * .45;
            if (pending.Width > 0 && overlap > tolerance && pending.Left - tolerance <= box.Right && box.Left <= pending.Right + tolerance)
                pending = pending.Union(box);
            else
            {
                if (pending.Width > 0) yield return pending;
                pending = box;
            }
        }
        if (pending.Width > 0) yield return pending;
    }

    internal static void StoreBox(byte[] bounds, int index, double x, double y, double right, double bottom)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(right) || !double.IsFinite(bottom)) return;
        var box = bounds.AsSpan(index * 8, 8);
        BinaryPrimitives.WriteUInt16LittleEndian(box, Coordinate(x));
        BinaryPrimitives.WriteUInt16LittleEndian(box[2..], Coordinate(y));
        BinaryPrimitives.WriteUInt16LittleEndian(box[4..], Coordinate(right));
        BinaryPrimitives.WriteUInt16LittleEndian(box[6..], Coordinate(bottom));

        static ushort Coordinate(double value) => (ushort)Math.Round(Math.Clamp(value, 0, 1) * CoordinateScale);
    }
}
