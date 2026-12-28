using System.Buffers;
using System.Collections.Immutable;
using Noqaro.Text;

namespace Noqaro.Controls.Editor.Display;

internal readonly record struct ActiveIndentGuideSpan(
    int Column,
    int StartDocumentLine,
    int EndDocumentLine);

internal static class BracketAnalyzer
{
    private const int MaxScanBytes = 16_384;
    private const int MaxIndentScanLines = 300;

    public static bool TryFindMatchingPair(
        Rope text,
        ByteOffset caret,
        ImmutableArray<DecorationLayer<StyleSpan, StylePayload>> styleLayers,
        out ByteOffset openOffset,
        out ByteOffset closeOffset)
    {
        openOffset = default;
        closeOffset = default;
        if (text.ByteLength.Value < 2)
            return false;

        if (caret < text.ByteLength &&
            TryClassifyBracketAt(text, caret, styleLayers, out byte chAt, out byte mateAt, out bool forwardAt))
        {
            return TryScanForMate(text, caret, chAt, mateAt, forwardAt, styleLayers, out openOffset, out closeOffset);
        }

        if (caret.Value > 0 &&
            TryClassifyBracketAt(text, caret - 1, styleLayers, out byte chPrev, out byte matePrev, out bool forwardPrev))
        {
            return TryScanForMate(text, caret - 1, chPrev, matePrev, forwardPrev, styleLayers, out openOffset, out closeOffset);
        }

        return false;
    }

    public static Dictionary<int, int>? ComputeVisibleBracketDepths(
        Rope text,
        Interval<ByteOffset> visibleByteWindow,
        ImmutableArray<DecorationLayer<StyleSpan, StylePayload>> styleLayers)
    {
        if (text.IsEmpty || visibleByteWindow.IsEmpty)
            return null;

        ByteOffset scanStart = text.SnapToScalarBoundary(
            new ByteOffset(Math.Max(0, visibleByteWindow.Start.Value - MaxScanBytes)),
            Affinity.Forward);
        ByteOffset scanEnd = text.SnapToScalarBoundary(
            new ByteOffset(Math.Min(text.ByteLength.Value, visibleByteWindow.End.Value)),
            Affinity.Backward);

        if (scanEnd <= scanStart)
            return null;

        Dictionary<int, int>? depths = null;
        int depth = 0;
        int cursor = scanStart.Value;

        while (cursor < scanEnd.Value)
        {
            var (chunkStart, chunk) = text.ReadChunkAt(new ByteOffset(cursor));
            if (chunk.IsEmpty)
                break;

            int localStart = cursor - chunkStart.Value;
            int take = Math.Min(scanEnd.Value - cursor, chunk.Length - localStart);
            ReadOnlySpan<byte> slice = chunk.Span.Slice(localStart, take);

            for (int i = 0; i < slice.Length; i++)
            {
                byte b = slice[i];
                bool isOpen = b is (byte)'(' or (byte)'[' or (byte)'{';
                bool isClose = !isOpen && b is (byte)')' or (byte)']' or (byte)'}';
                if (!isOpen && !isClose)
                    continue;

                var absOffset = new ByteOffset(cursor + i);
                if (IsInsideStringOrComment(absOffset, styleLayers))
                    continue;

                int bracketDepth = isOpen ? depth++ : (depth > 0 ? --depth : 0);
                if (absOffset >= visibleByteWindow.Start && absOffset < visibleByteWindow.End)
                {
                    depths ??= new Dictionary<int, int>(64);
                    depths[absOffset.Value] = bracketDepth;
                }
            }

            cursor += take;
        }

        return depths;
    }

    public static bool TryFindActiveIndentGuide(
        Rope text,
        int caretLine,
        int tabSize,
        out ActiveIndentGuideSpan guide)
    {
        guide = default;
        int lineCount = text.LineCount;
        if (lineCount <= 0 || (uint)caretLine >= (uint)lineCount)
            return false;

        int step = Math.Max(1, tabSize);
        bool caretIsBlank = !TryMeasureNonBlankIndent(text, caretLine, step, out int caretIndent);

        int effectiveIndent = caretIndent;
        if (caretIsBlank)
        {
            int prevIndent = FindNearestNonBlankIndent(text, caretLine - 1, -1, step);
            int nextIndent = FindNearestNonBlankIndent(text, caretLine + 1, 1, step);
            effectiveIndent = Math.Min(
                prevIndent < 0 ? 0 : prevIndent,
                nextIndent < 0 ? 0 : nextIndent);
            if (prevIndent > 0 && nextIndent > 0)
                effectiveIndent = Math.Max(prevIndent, nextIndent);
        }
        else if (caretLine + 1 < lineCount)
        {
            int nextNonBlank = FindNearestNonBlankIndent(text, caretLine + 1, 1, step);
            if (nextNonBlank > caretIndent)
                effectiveIndent = nextNonBlank;
        }

        if (effectiveIndent <= step)
            return false;

        int guideCol = ((effectiveIndent - 1) / step) * step;
        if (guideCol < step)
            return false;

        int startLine = caretLine;
        int minScan = Math.Max(0, caretLine - MaxIndentScanLines);
        for (int line = caretLine - 1; line >= minScan; line--)
        {
            if (TryMeasureNonBlankIndent(text, line, step, out int ind) && ind <= guideCol)
                break;
            startLine = line;
        }

        int endLine = caretLine;
        int maxScan = Math.Min(lineCount - 1, caretLine + MaxIndentScanLines);
        for (int line = caretLine + 1; line <= maxScan; line++)
        {
            if (TryMeasureNonBlankIndent(text, line, step, out int ind) && ind <= guideCol)
                break;
            endLine = line;
        }

        while (startLine < caretLine && !TryMeasureNonBlankIndent(text, startLine, step, out _))
            startLine++;
        while (endLine > caretLine && !TryMeasureNonBlankIndent(text, endLine, step, out _))
            endLine--;

        guide = new ActiveIndentGuideSpan(guideCol, startLine, endLine);
        return true;
    }

    private static int FindNearestNonBlankIndent(Rope text, int startLine, int delta, int tabSize)
    {
        int scanned = 0;
        for (int line = startLine;
             line >= 0 && line < text.LineCount && scanned < 32;
             line += delta, scanned++)
        {
            if (TryMeasureNonBlankIndent(text, line, tabSize, out int indent))
                return indent;
        }
        return -1;
    }

    internal static bool TryMeasureNonBlankIndent(Rope text, int docLine, int tabSize, out int indentColumns)
    {
        Interval<ByteOffset> span = text.GetLineSpan(docLine);
        int cols = TextSegmentation.MeasureLeadingIndentColumns(text, span, tabSize, out ByteOffset firstNonWs);
        if (firstNonWs < span.End)
        {
            indentColumns = cols;
            return true;
        }

        indentColumns = 0;
        return false;
    }

    private static bool TryClassifyBracketAt(
        Rope text,
        ByteOffset offset,
        ImmutableArray<DecorationLayer<StyleSpan, StylePayload>> styleLayers,
        out byte bracket,
        out byte mate,
        out bool scanForward)
    {
        bracket = 0;
        mate = 0;
        scanForward = true;

        if (!text.TryGetByteAt(offset, out byte b))
            return false;

        switch (b)
        {
            case (byte)'(': bracket = b; mate = (byte)')'; scanForward = true; break;
            case (byte)'[': bracket = b; mate = (byte)']'; scanForward = true; break;
            case (byte)'{': bracket = b; mate = (byte)'}'; scanForward = true; break;
            case (byte)')': bracket = b; mate = (byte)'('; scanForward = false; break;
            case (byte)']': bracket = b; mate = (byte)'['; scanForward = false; break;
            case (byte)'}': bracket = b; mate = (byte)'{'; scanForward = false; break;
            default: return false;
        }

        return !IsInsideStringOrComment(offset, styleLayers);
    }

    private static bool TryScanForMate(
        Rope text,
        ByteOffset origin,
        byte selfByte,
        byte mateByte,
        bool forward,
        ImmutableArray<DecorationLayer<StyleSpan, StylePayload>> styleLayers,
        out ByteOffset openOffset,
        out ByteOffset closeOffset)
    {
        openOffset = default;
        closeOffset = default;

        ByteOffset winStart = forward
            ? origin
            : text.SnapToScalarBoundary(new ByteOffset(Math.Max(0, origin.Value - MaxScanBytes)), Affinity.Forward);
        ByteOffset winEnd = forward
            ? text.SnapToScalarBoundary(new ByteOffset(Math.Min(text.ByteLength.Value, origin.Value + MaxScanBytes)), Affinity.Backward)
            : origin + 1;

        int len = winEnd - winStart;
        if (len <= 1)
            return false;

        byte[] rented = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            int written = text.CopyBytes(new Interval<ByteOffset>(winStart, winEnd), rented.AsSpan(0, len));
            ReadOnlySpan<byte> buf = rented.AsSpan(0, written);
            int depth = 0;

            if (forward)
            {
                for (int i = 0; i < buf.Length; i++)
                {
                    byte cur = buf[i];
                    if (cur != selfByte && cur != mateByte)
                        continue;

                    ByteOffset absOff = winStart + i;
                    if (absOff != origin && IsInsideStringOrComment(absOff, styleLayers))
                        continue;

                    if (cur == selfByte)
                        depth++;
                    else if (--depth == 0)
                    {
                        openOffset = origin;
                        closeOffset = absOff;
                        return true;
                    }
                }
            }
            else
            {
                for (int i = buf.Length - 1; i >= 0; i--)
                {
                    byte cur = buf[i];
                    if (cur != selfByte && cur != mateByte)
                        continue;

                    ByteOffset absOff = winStart + i;
                    if (absOff != origin && IsInsideStringOrComment(absOff, styleLayers))
                        continue;

                    if (cur == selfByte)
                        depth++;
                    else if (--depth == 0)
                    {
                        openOffset = absOff;
                        closeOffset = origin;
                        return true;
                    }
                }
            }

            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    internal static bool IsInsideStringOrComment(
        ByteOffset offset,
        ImmutableArray<DecorationLayer<StyleSpan, StylePayload>> styleLayers)
    {
        if (styleLayers.IsEmpty)
            return false;

        foreach (DecorationLayer<StyleSpan, StylePayload> layer in styleLayers)
        {
            foreach (var (_, info) in layer.Tree.QueryPoint(offset))
            {
                if (info.StyleClass == StyleClassId.String || info.StyleClass == StyleClassId.Comment)
                    return true;
            }
        }
        return false;
    }
}
