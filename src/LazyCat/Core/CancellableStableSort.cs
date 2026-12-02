namespace LazyCat.Core;

// One scratch buffer, stable ties, and cancellation throughout every merge.
// Callers publish the private list only after this method returns successfully.
internal static class CancellableStableSort
{
    public static void Sort<T>(List<T> values, Comparison<T> compare, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var count = values.Count;
        if (count < 2) return;
        var scratch = new T[count];
        var fromList = true;
        T Read(int index) => fromList ? values[index] : scratch[index];
        void Write(int index, T value)
        { if (fromList) scratch[index] = value; else values[index] = value; }
        for (long width = 1; width < count; width *= 2)
        {
            for (var start = 0; start < count;)
            {
                token.ThrowIfCancellationRequested();
                var middle = (int)Math.Min(count, start + width);
                var end = (int)Math.Min(count, start + 2 * width);
                var left = start; var right = middle;
                for (var output = start; output < end; output++)
                {
                    if ((output & 255) == 0) token.ThrowIfCancellationRequested();
                    if (right >= end || left < middle && compare(Read(left), Read(right)) <= 0)
                        Write(output, Read(left++));
                    else Write(output, Read(right++));
                }
                start = end;
            }
            fromList = !fromList;
        }
        if (!fromList)
            for (var i = 0; i < count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                values[i] = scratch[i];
            }
        token.ThrowIfCancellationRequested();
    }
}
