using System.Diagnostics;

namespace Noqaro.Jewel.Controls.Utils;

internal static class SortHelper<T>
{
    public static int BinarySearch(IReadOnlyList<T> items, T value, Comparison<T>? compare = null) =>
        BinarySearch(items, 0, items.Count, value, compare);

    public static int BinarySearch(IReadOnlyList<T> items, int index, int length, T value, Comparison<T>? compare = null)
    {
        try
        {
            compare ??= Comparer<T>.Default.Compare;
            return InternalBinarySearch(items, index, length, value, compare);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException("Failed to compare two elements in the array.", e);
        }
    }

    private static int InternalBinarySearch(IReadOnlyList<T> items, int index, int length, T value, Comparison<T> compare)
    {
        Debug.Assert(items != null, "Check the arguments in the caller!");
        Debug.Assert(index >= 0 && length >= 0 && (items.Count - index >= length), "Check the arguments in the caller!");

        var lo = index;
        var hi = index + length - 1;
        while (lo <= hi)
        {
            var i = lo + ((hi - lo) >> 1);
            var order = compare(items[i], value);

            if (order == 0) return i;
            if (order < 0)
                lo = i + 1;
            else
                hi = i - 1;
        }

        return ~lo;
    }
}
