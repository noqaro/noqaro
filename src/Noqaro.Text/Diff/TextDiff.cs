using System.Collections.Immutable;
using Generator.Equals;

namespace Noqaro.Text;

public enum DiffHunkKind : byte
{
    Insertion = 0,
    Deletion = 1,
    Modification = 2
}

[Equatable]
public sealed partial record DiffHunk(
    int OriginalStartLine,
    int OriginalLineCount,
    int ModifiedStartLine,
    int ModifiedLineCount,
    [property: OrderedEquality] ImmutableArray<Interval<ByteOffset>> OriginalWordChanges,
    [property: OrderedEquality] ImmutableArray<Interval<ByteOffset>> ModifiedWordChanges)
{
    public int OriginalEndLine => OriginalStartLine + OriginalLineCount;
    public int ModifiedEndLine => ModifiedStartLine + ModifiedLineCount;

    public DiffHunkKind Kind =>
        OriginalLineCount == 0
            ? DiffHunkKind.Insertion
            : ModifiedLineCount == 0
                ? DiffHunkKind.Deletion
                : DiffHunkKind.Modification;
}

[Equatable]
public sealed partial record TextDiffResult(
    [property: OrderedEquality] ImmutableArray<DiffHunk> Hunks,
    int AddedLineCount,
    int DeletedLineCount)
{
    public static TextDiffResult Empty { get; } = new([], 0, 0);
    public bool IsIdentical => Hunks.IsEmpty;
}

public readonly record struct TextDiffOptions(
    bool IgnoreTrimWhitespace = false,
    bool ComputeWordDiffs = true)
{
    public TextDiffOptions() : this(false, true) { }
    public static TextDiffOptions Default => new(false, true);
}

public static class TextDiff
{
    private const int MaxWordDiffLinesPerHunk = 32;
    private const int MaxWordTokensPerSide = 256;
    private const int MaxDpCells = 65_536;

    public static TextDiffResult Compute(Rope original, Rope modified) =>
        Compute(original, modified, TextDiffOptions.Default);

    public static TextDiffResult Compute(
        Rope original,
        Rope modified,
        TextDiffOptions options)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(modified);

        if (original.Equals(modified))
            return TextDiffResult.Empty;

        ulong[] origHashes = BuildLineHashes(original, options.IgnoreTrimWhitespace);
        ulong[] modHashes = BuildLineHashes(modified, options.IgnoreTrimWhitespace);

        int n = origHashes.Length;
        int m = modHashes.Length;

        int prefix = 0;
        while (prefix < n && prefix < m &&
               origHashes[prefix] == modHashes[prefix] &&
               LinesEqual(original, prefix, modified, prefix, options.IgnoreTrimWhitespace))
        {
            prefix++;
        }

        if (prefix == n && prefix == m)
            return TextDiffResult.Empty;

        int suffix = 0;
        while (n - 1 - suffix >= prefix &&
               m - 1 - suffix >= prefix &&
               origHashes[n - 1 - suffix] == modHashes[m - 1 - suffix] &&
               IsNonTrivialLine(original, n - 1 - suffix) &&
               LinesEqual(original, n - 1 - suffix, modified, m - 1 - suffix, options.IgnoreTrimWhitespace))
        {
            suffix++;
        }

        int subN = n - prefix - suffix;
        int subM = m - prefix - suffix;

        bool[] origChanged = new bool[subN];
        bool[] modChanged = new bool[subM];

        DiffSlicePatience(
            original,
            modified,
            origHashes,
            modHashes,
            baseOrig: prefix,
            baseMod: prefix,
            origStart: prefix,
            origLen: subN,
            modStart: prefix,
            modLen: subM,
            options.IgnoreTrimWhitespace,
            origChanged,
            modChanged,
            depth: 0);

        var hunks = ImmutableArray.CreateBuilder<DiffHunk>();
        int addedTotal = 0;
        int deletedTotal = 0;

        int i = 0;
        int j = 0;
        while (i < subN || j < subM)
        {
            if (i < subN && !origChanged[i] && j < subM && !modChanged[j])
            {
                i++;
                j++;
                continue;
            }

            int iStart = i;
            int jStart = j;
            while (i < subN && origChanged[i])
                i++;
            while (j < subM && modChanged[j])
                j++;

            int origLen = i - iStart;
            int modLen = j - jStart;
            if (origLen == 0 && modLen == 0)
            {
                if (i < subN) i++;
                if (j < subM) j++;
                continue;
            }

            int absOrigStart = prefix + iStart;
            int absModStart = prefix + jStart;
            deletedTotal += origLen;
            addedTotal += modLen;

            ImmutableArray<Interval<ByteOffset>> origWords = [];
            ImmutableArray<Interval<ByteOffset>> modWords = [];
            if (options.ComputeWordDiffs &&
                origLen > 0 &&
                modLen > 0 &&
                origLen <= MaxWordDiffLinesPerHunk &&
                modLen <= MaxWordDiffLinesPerHunk)
            {
                (origWords, modWords) = ComputeIntraHunkWordChanges(
                    original,
                    absOrigStart,
                    origLen,
                    modified,
                    absModStart,
                    modLen);
            }

            hunks.Add(new DiffHunk(
                absOrigStart,
                origLen,
                absModStart,
                modLen,
                origWords,
                modWords));
        }

        return new TextDiffResult(hunks.ToImmutable(), addedTotal, deletedTotal);
    }

    public static ChangeSet CreateRevertHunkChangeSet(Rope original, Rope modified, DiffHunk hunk)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(modified);
        ArgumentNullException.ThrowIfNull(hunk);

        return CreateTransferChangeSet(
            source: original,
            sourceStartLine: hunk.OriginalStartLine,
            sourceLineCount: hunk.OriginalLineCount,
            target: modified,
            targetStartLine: hunk.ModifiedStartLine,
            targetLineCount: hunk.ModifiedLineCount);
    }

    public static ChangeSet CreateAcceptHunkChangeSet(Rope original, Rope modified, DiffHunk hunk)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(modified);
        ArgumentNullException.ThrowIfNull(hunk);

        return CreateTransferChangeSet(
            source: modified,
            sourceStartLine: hunk.ModifiedStartLine,
            sourceLineCount: hunk.ModifiedLineCount,
            target: original,
            targetStartLine: hunk.OriginalStartLine,
            targetLineCount: hunk.OriginalLineCount);
    }

    private static ChangeSet CreateTransferChangeSet(
        Rope source,
        int sourceStartLine,
        int sourceLineCount,
        Rope target,
        int targetStartLine,
        int targetLineCount)
    {
        if (sourceLineCount > 0 && targetLineCount > 0)
        {
            ByteOffset srcStart = source.GetLineSpan(sourceStartLine).Start;
            ByteOffset srcEnd = source.GetLineSpan(sourceStartLine + sourceLineCount - 1).End;
            Rope replacement = source.Slice(new Interval<ByteOffset>(srcStart, srcEnd));

            ByteOffset tgtStart = target.GetLineSpan(targetStartLine).Start;
            ByteOffset tgtEnd = target.GetLineSpan(targetStartLine + targetLineCount - 1).End;
            var delSpan = new Interval<ByteOffset>(tgtStart, tgtEnd);
            return ChangeSet.Single(target.ByteLength, new Splice(tgtStart, target.Slice(delSpan), replacement));
        }

        if (sourceLineCount == 0 && targetLineCount > 0)
        {
            Interval<ByteOffset> delSpan;
            if (targetStartLine + targetLineCount < target.LineCount)
            {
                delSpan = new Interval<ByteOffset>(
                    target.GetLineSpan(targetStartLine).Start,
                    target.GetLineSpan(targetStartLine + targetLineCount).Start);
            }
            else if (targetStartLine > 0)
            {
                delSpan = new Interval<ByteOffset>(
                    target.GetLineSpan(targetStartLine - 1).End,
                    target.ByteLength);
            }
            else
            {
                delSpan = new Interval<ByteOffset>(ByteOffset.Zero, target.ByteLength);
            }

            return ChangeSet.Single(target.ByteLength, new Splice(delSpan.Start, target.Slice(delSpan), Rope.Empty));
        }

        if (sourceLineCount > 0 && targetLineCount == 0)
        {
            ByteOffset srcStart = source.GetLineSpan(sourceStartLine).Start;
            ByteOffset srcEnd = source.GetLineSpan(sourceStartLine + sourceLineCount - 1).End;
            Rope slice = source.Slice(new Interval<ByteOffset>(srcStart, srcEnd));

            if (targetStartLine < target.LineCount)
            {
                ByteOffset insertAt = target.GetLineSpan(targetStartLine).Start;
                return ChangeSet.Single(target.ByteLength, new Splice(insertAt, Rope.Empty, slice + Rope.Newline));
            }

            return ChangeSet.Single(target.ByteLength, new Splice(target.ByteLength, Rope.Empty, Rope.Newline + slice));
        }

        return ChangeSet.Identity(target.ByteLength);
    }

    private static void DiffSlicePatience(
        Rope original,
        Rope modified,
        ulong[] origHashes,
        ulong[] modHashes,
        int baseOrig,
        int baseMod,
        int origStart,
        int origLen,
        int modStart,
        int modLen,
        bool ignoreTrim,
        bool[] origChanged,
        bool[] modChanged,
        int depth)
    {
        while (origLen > 0 && modLen > 0 &&
               origHashes[origStart] == modHashes[modStart] &&
               LinesEqual(original, origStart, modified, modStart, ignoreTrim))
        {
            origStart++;
            modStart++;
            origLen--;
            modLen--;
        }

        while (origLen > 0 && modLen > 0 &&
               origHashes[origStart + origLen - 1] == modHashes[modStart + modLen - 1] &&
               IsNonTrivialLine(original, origStart + origLen - 1) &&
               LinesEqual(original, origStart + origLen - 1, modified, modStart + modLen - 1, ignoreTrim))
        {
            origLen--;
            modLen--;
        }

        if (origLen == 0)
        {
            for (int j = 0; j < modLen; j++)
                modChanged[modStart - baseMod + j] = true;
            return;
        }

        if (modLen == 0)
        {
            for (int i = 0; i < origLen; i++)
                origChanged[origStart - baseOrig + i] = true;
            return;
        }

        if (depth < 8 && origLen > 2 && modLen > 2)
        {
            List<(int OrigLine, int ModLine)> anchors = FindUniquePatienceAnchors(
                original,
                modified,
                origHashes,
                modHashes,
                origStart,
                origLen,
                modStart,
                modLen,
                ignoreTrim);

            if (anchors.Count > 0)
            {
                int curO = origStart;
                int curM = modStart;
                int endO = origStart + origLen;
                int endM = modStart + modLen;

                foreach (var (anchorO, anchorM) in anchors)
                {
                    DiffSlicePatience(
                        original, modified, origHashes, modHashes,
                        baseOrig, baseMod, curO, anchorO - curO, curM, anchorM - curM,
                        ignoreTrim, origChanged, modChanged, depth + 1);
                    curO = anchorO + 1;
                    curM = anchorM + 1;
                }

                DiffSlicePatience(
                    original, modified, origHashes, modHashes,
                    baseOrig, baseMod, curO, endO - curO, curM, endM - curM,
                    ignoreTrim, origChanged, modChanged, depth + 1);
                return;
            }
        }

        if ((long)origLen * modLen <= MaxDpCells)
        {
            ComputeExactLcsSlice(
                original, modified, origHashes, modHashes,
                baseOrig, baseMod, origStart, origLen, modStart, modLen,
                ignoreTrim, origChanged, modChanged);
            return;
        }

        for (int i = 0; i < origLen; i++)
            origChanged[origStart - baseOrig + i] = true;
        for (int j = 0; j < modLen; j++)
            modChanged[modStart - baseMod + j] = true;
    }

    private static bool IsNonTrivialLine(Rope text, int line)
    {
        Interval<ByteOffset> span = text.GetLineSpan(line);
        if (span.IsEmpty)
            return false;

        int limit = Math.Min(span.End.Value, span.Start.Value + 128);
        int cursor = span.Start.Value;
        while (cursor < limit)
        {
            var (cStart, cBytes) = text.ReadChunkAt(new ByteOffset(cursor));
            if (cBytes.IsEmpty)
                break;

            int local = cursor - cStart.Value;
            int take = Math.Min(limit - cursor, cBytes.Length - local);
            ReadOnlySpan<byte> slice = cBytes.Span.Slice(local, take);
            for (int i = 0; i < slice.Length; i++)
            {
                byte b = slice[i];
                if (b > (byte)' ' && b is not (byte)'{' and not (byte)'}' and not (byte)'(' and not (byte)')' and not (byte)'[' and not (byte)']' and not (byte)';')
                    return true;
            }

            cursor += take;
        }

        return false;
    }

    private static List<(int OrigLine, int ModLine)> FindUniquePatienceAnchors(
        Rope original,
        Rope modified,
        ulong[] origHashes,
        ulong[] modHashes,
        int origStart,
        int origLen,
        int modStart,
        int modLen,
        bool ignoreTrim)
    {
        var origUnique = new Dictionary<ulong, int>(Math.Min(origLen, 1024));
        for (int i = 0; i < origLen; i++)
        {
            int line = origStart + i;
            ulong h = origHashes[line];
            origUnique[h] = origUnique.ContainsKey(h) ? -1 : line;
        }

        var modUnique = new Dictionary<ulong, int>(Math.Min(modLen, 1024));
        for (int j = 0; j < modLen; j++)
        {
            int line = modStart + j;
            ulong h = modHashes[line];
            if (!origUnique.TryGetValue(h, out int oLine) || oLine < 0)
                continue;

            modUnique[h] = modUnique.ContainsKey(h) ? -1 : line;
        }

        var pairs = new List<(int OrigLine, int ModLine)>();
        for (int i = 0; i < origLen; i++)
        {
            int oLine = origStart + i;
            ulong h = origHashes[oLine];
            if (origUnique.TryGetValue(h, out int uo) && uo == oLine &&
                modUnique.TryGetValue(h, out int mLine) && mLine >= 0 &&
                LinesEqual(original, oLine, modified, mLine, ignoreTrim))
            {
                pairs.Add((oLine, mLine));
            }
        }

        if (pairs.Count <= 1)
            return pairs;

        var tails = new int[pairs.Count];
        var prev = new int[pairs.Count];
        Array.Fill(prev, -1);
        int lisLen = 0;

        for (int idx = 0; idx < pairs.Count; idx++)
        {
            int val = pairs[idx].ModLine;
            int lo = 0;
            int hi = lisLen;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (pairs[tails[mid]].ModLine < val)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            if (lo > 0)
                prev[idx] = tails[lo - 1];
            tails[lo] = idx;
            if (lo == lisLen)
                lisLen++;
        }

        var result = new List<(int OrigLine, int ModLine)>(lisLen);
        int cur = tails[lisLen - 1];
        while (cur >= 0)
        {
            result.Add(pairs[cur]);
            cur = prev[cur];
        }

        result.Reverse();
        return result;
    }

    private static void ComputeExactLcsSlice(
        Rope original,
        Rope modified,
        ulong[] origHashes,
        ulong[] modHashes,
        int baseOrig,
        int baseMod,
        int origStart,
        int origLen,
        int modStart,
        int modLen,
        bool ignoreTrim,
        bool[] origChanged,
        bool[] modChanged)
    {
        int stride = modLen + 1;
        int[] dp = new int[(origLen + 1) * stride];

        for (int i = origLen - 1; i >= 0; i--)
        {
            int oLine = origStart + i;
            ulong oh = origHashes[oLine];
            int row = i * stride;
            int nextRow = (i + 1) * stride;

            for (int j = modLen - 1; j >= 0; j--)
            {
                int mLine = modStart + j;
                if (oh == modHashes[mLine] && LinesEqual(original, oLine, modified, mLine, ignoreTrim))
                {
                    dp[row + j] = dp[nextRow + j + 1] + 1;
                }
                else
                {
                    int down = dp[nextRow + j];
                    int right = dp[row + j + 1];
                    dp[row + j] = down >= right ? down : right;
                }
            }
        }

        int oi = 0;
        int mj = 0;
        while (oi < origLen && mj < modLen)
        {
            int oLine = origStart + oi;
            int mLine = modStart + mj;
            if (origHashes[oLine] == modHashes[mLine] && LinesEqual(original, oLine, modified, mLine, ignoreTrim))
            {
                oi++;
                mj++;
            }
            else if (dp[(oi + 1) * stride + mj] >= dp[oi * stride + mj + 1])
            {
                origChanged[origStart - baseOrig + oi] = true;
                oi++;
            }
            else
            {
                modChanged[modStart - baseMod + mj] = true;
                mj++;
            }
        }

        while (oi < origLen)
            origChanged[origStart - baseOrig + oi++] = true;
        while (mj < modLen)
            modChanged[modStart - baseMod + mj++] = true;
    }

    private static (ImmutableArray<Interval<ByteOffset>> OrigWords, ImmutableArray<Interval<ByteOffset>> ModWords)
        ComputeIntraHunkWordChanges(
            Rope original,
            int origStartLine,
            int origLineCount,
            Rope modified,
            int modStartLine,
            int modLineCount)
    {
        var origSpan = new Interval<ByteOffset>(
            original.GetLineSpan(origStartLine).Start,
            original.GetLineSpan(origStartLine + origLineCount - 1).End);
        var modSpan = new Interval<ByteOffset>(
            modified.GetLineSpan(modStartLine).Start,
            modified.GetLineSpan(modStartLine + modLineCount - 1).End);

        List<(Interval<ByteOffset> Span, string Text)> origTokens = TokenizeWords(original, origSpan, MaxWordTokensPerSide + 1);
        List<(Interval<ByteOffset> Span, string Text)> modTokens = TokenizeWords(modified, modSpan, MaxWordTokensPerSide + 1);

        if (origTokens.Count > MaxWordTokensPerSide || modTokens.Count > MaxWordTokensPerSide)
            return ([], []);

        int n = origTokens.Count;
        int m = modTokens.Count;
        int pre = 0;
        while (pre < n && pre < m && string.Equals(origTokens[pre].Text, modTokens[pre].Text, StringComparison.Ordinal))
            pre++;

        int suf = 0;
        while (n - 1 - suf >= pre && m - 1 - suf >= pre &&
               string.Equals(origTokens[n - 1 - suf].Text, modTokens[m - 1 - suf].Text, StringComparison.Ordinal))
        {
            suf++;
        }

        int subN = n - pre - suf;
        int subM = m - pre - suf;
        if (subN == 0 && subM == 0)
            return ([], []);

        int stride = subM + 1;
        int[] dp = new int[(subN + 1) * stride];
        for (int i = subN - 1; i >= 0; i--)
        {
            int row = i * stride;
            int nextRow = (i + 1) * stride;
            for (int j = subM - 1; j >= 0; j--)
            {
                if (string.Equals(origTokens[pre + i].Text, modTokens[pre + j].Text, StringComparison.Ordinal))
                    dp[row + j] = dp[nextRow + j + 1] + 1;
                else
                    dp[row + j] = Math.Max(dp[nextRow + j], dp[row + j + 1]);
            }
        }

        var origBuilder = new List<Interval<ByteOffset>>();
        var modBuilder = new List<Interval<ByteOffset>>();
        int oi = 0;
        int mj = 0;
        while (oi < subN && mj < subM)
        {
            if (string.Equals(origTokens[pre + oi].Text, modTokens[pre + mj].Text, StringComparison.Ordinal))
            {
                oi++;
                mj++;
            }
            else if (dp[(oi + 1) * stride + mj] >= dp[oi * stride + mj + 1])
            {
                AppendMergedInterval(origBuilder, origTokens[pre + oi++].Span);
            }
            else
            {
                AppendMergedInterval(modBuilder, modTokens[pre + mj++].Span);
            }
        }

        while (oi < subN)
            AppendMergedInterval(origBuilder, origTokens[pre + oi++].Span);
        while (mj < subM)
            AppendMergedInterval(modBuilder, modTokens[pre + mj++].Span);

        return ([.. origBuilder], [.. modBuilder]);
    }

    private static void AppendMergedInterval(List<Interval<ByteOffset>> list, Interval<ByteOffset> next)
    {
        if (next.IsEmpty)
            return;
        if (list.Count > 0 && list[^1].End == next.Start)
            list[^1] = new Interval<ByteOffset>(list[^1].Start, next.End);
        else
            list.Add(next);
    }

    private static List<(Interval<ByteOffset> Span, string Text)> TokenizeWords(
        Rope rope,
        Interval<ByteOffset> range,
        int maxTokens)
    {
        var result = new List<(Interval<ByteOffset> Span, string Text)>(32);
        string raw = rope.DecodeSlice(range);
        int charPos = 0;
        int relByte = 0;

        while (charPos < raw.Length && result.Count < maxTokens)
        {
            int startChar = charPos;
            int kind = ClassifyTokenChar(raw[charPos++]);
            while (charPos < raw.Length && ClassifyTokenChar(raw[charPos]) == kind && kind != 2)
                charPos++;

            string tokenStr = raw[startChar..charPos];
            int byteCount = System.Text.Encoding.UTF8.GetByteCount(tokenStr);
            ByteOffset s = range.Start + relByte;
            result.Add((new Interval<ByteOffset>(s, s + byteCount), tokenStr));
            relByte += byteCount;
        }

        return result;
    }

    private static int ClassifyTokenChar(char c) =>
        (char.IsLetterOrDigit(c) || c == '_') ? 0 : char.IsWhiteSpace(c) ? 1 : 2;

    private static ulong[] BuildLineHashes(Rope rope, bool ignoreTrim)
    {
        int count = rope.LineCount;
        var hashes = new ulong[count];
        for (int i = 0; i < count; i++)
        {
            Interval<ByteOffset> span = TrimLineSpanIfRequested(rope, rope.GetLineSpan(i), ignoreTrim);
            hashes[i] = HashByteSpan(rope, span);
        }
        return hashes;
    }

    private static bool LinesEqual(Rope a, int lineA, Rope b, int lineB, bool ignoreTrim)
    {
        Interval<ByteOffset> spanA = TrimLineSpanIfRequested(a, a.GetLineSpan(lineA), ignoreTrim);
        Interval<ByteOffset> spanB = TrimLineSpanIfRequested(b, b.GetLineSpan(lineB), ignoreTrim);
        int len = spanA.End - spanA.Start;
        if (len != (spanB.End - spanB.Start))
            return false;
        if (len == 0)
            return true;

        return a.Slice(spanA).Equals(b.Slice(spanB));
    }

    private static Interval<ByteOffset> TrimLineSpanIfRequested(Rope rope, Interval<ByteOffset> span, bool ignoreTrim)
    {
        if (!ignoreTrim || span.IsEmpty)
            return span;

        int start = span.Start.Value;
        int end = span.End.Value;
        while (start < end && rope.TryGetByteAt(new ByteOffset(start), out byte b) && (b == (byte)' ' || b == (byte)'\t'))
            start++;
        while (end > start && rope.TryGetByteAt(new ByteOffset(end - 1), out byte tb) && (tb == (byte)' ' || tb == (byte)'\t'))
            end--;

        return new Interval<ByteOffset>(new ByteOffset(start), new ByteOffset(end));
    }

    private static ulong HashByteSpan(Rope rope, Interval<ByteOffset> span)
    {
        const ulong OffsetBasis = 14695981039346656037UL;
        const ulong Prime = 1099511628211UL;

        int remaining = span.End - span.Start;
        if (remaining <= 0)
            return 0UL;

        ulong hash = OffsetBasis;
        int cursor = span.Start.Value;
        while (remaining > 0)
        {
            var (cStart, cBytes) = rope.ReadChunkAt(new ByteOffset(cursor));
            if (cBytes.IsEmpty)
                break;

            int local = cursor - cStart.Value;
            int take = Math.Min(remaining, cBytes.Length - local);
            ReadOnlySpan<byte> slice = cBytes.Span.Slice(local, take);
            for (int i = 0; i < slice.Length; i++)
            {
                hash ^= slice[i];
                hash *= Prime;
            }

            cursor += take;
            remaining -= take;
        }

        return hash;
    }
}
