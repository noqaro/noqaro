using System.Runtime.InteropServices;

namespace Noqaro.Jewel.Controls.Utils;

internal static class StableSort
{
    public static List<int> SortedMap(int count, Comparison<int> compare)
    {
        var map = new List<int>(count);

        for (var i = 0; i < count; i++)
            map.Add(i);

        CollectionsMarshal.AsSpan(map).Sort(compare);
        return map;
    }
}
