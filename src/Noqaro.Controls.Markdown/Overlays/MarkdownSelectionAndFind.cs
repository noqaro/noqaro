using System.Text;
using Noqaro.Controls.Markdown.Layout;

namespace Noqaro.Controls.Markdown;

public readonly record struct DocumentTextPosition(int BlockIndex, int RegionIndex, int CharIndex)
    : IComparable<DocumentTextPosition>
{
    public int CompareTo(DocumentTextPosition other)
    {
        int c = BlockIndex.CompareTo(other.BlockIndex);
        if (c != 0)
            return c;
        c = RegionIndex.CompareTo(other.RegionIndex);
        return c != 0 ? c : CharIndex.CompareTo(other.CharIndex);
    }
}

public readonly record struct DocumentSelection(DocumentTextPosition Anchor, DocumentTextPosition Active)
{
    public bool IsEmpty => Anchor == Active;

    public (DocumentTextPosition Start, DocumentTextPosition End) Normalized =>
        Anchor.CompareTo(Active) <= 0 ? (Anchor, Active) : (Active, Anchor);
}

public readonly record struct FindMatch(int BlockIndex, int RegionIndex, int Start, int Length);

internal static class MarkdownSelectionHelper
{
    public static string ExtractText(
        DocumentSelection selection,
        Func<int, BlockVisualLayout?> getBlockLayout,
        int blockCount)
    {
        if (selection.IsEmpty || blockCount == 0)
            return string.Empty;

        var (start, end) = selection.Normalized;
        var sb = new StringBuilder();
        bool first = true;

        int maxBlock = Math.Min(end.BlockIndex, blockCount - 1);
        for (int b = Math.Max(0, start.BlockIndex); b <= maxBlock; b++)
        {
            var layout = getBlockLayout(b);
            if (layout is null)
                continue;

            int rStart = b == start.BlockIndex ? Math.Max(0, start.RegionIndex) : 0;
            int rEnd = b == end.BlockIndex ? Math.Min(end.RegionIndex, layout.TextRegions.Count - 1) : layout.TextRegions.Count - 1;

            for (int r = rStart; r <= rEnd; r++)
            {
                string text = layout.TextRegions[r].PlainText;
                if (text.Length == 0)
                    continue;

                int cStart = b == start.BlockIndex && r == start.RegionIndex
                    ? Math.Clamp(start.CharIndex, 0, text.Length)
                    : 0;
                int cEnd = b == end.BlockIndex && r == end.RegionIndex
                    ? Math.Clamp(end.CharIndex, 0, text.Length)
                    : text.Length;

                if (cEnd <= cStart)
                    continue;

                if (!first)
                    sb.Append('\n');
                first = false;
                sb.Append(text, cStart, cEnd - cStart);
            }
        }

        return sb.ToString().Replace("\uFFFC", string.Empty, StringComparison.Ordinal);
    }

    public static List<FindMatch> FindAll(
        string? query,
        Func<int, BlockVisualLayout?> getBlockLayout,
        int blockCount)
    {
        var matches = new List<FindMatch>();
        if (string.IsNullOrEmpty(query) || blockCount == 0)
            return matches;

        for (int b = 0; b < blockCount; b++)
        {
            var layout = getBlockLayout(b);
            if (layout is null)
                continue;

            for (int r = 0; r < layout.TextRegions.Count; r++)
            {
                string text = layout.TextRegions[r].PlainText;
                if (text.Length == 0)
                    continue;

                int idx = 0;
                while ((idx = text.IndexOf(query, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    matches.Add(new FindMatch(b, r, idx, query.Length));
                    idx += Math.Max(1, query.Length);
                }
            }
        }

        return matches;
    }
}
