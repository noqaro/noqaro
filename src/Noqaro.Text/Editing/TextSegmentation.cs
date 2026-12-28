using System.Buffers;
using System.Globalization;
using System.Text;

namespace Noqaro.Text;

public enum TextUnit : byte
{
    Grapheme = 0,
    Subword = 1,
    Word = 2,
    LineBoundary = 3,
    Document = 4
}

public enum StepDirection : byte
{
    Backward = 0,
    Forward = 1
}

public enum VerticalDirection : byte
{
    Up = 0,
    Down = 1
}

public enum SelectionMode : byte
{
    Collapse = 0,
    Extend = 1
}

public readonly record struct StepMotion(StepDirection Direction, TextUnit Unit);

public readonly record struct VerticalMotion(VerticalDirection Direction, int Lines = 1)
{
    public bool IsPage { get; init; }
}

public union TextMotion(StepMotion, VerticalMotion) : IEquatable<TextMotion>
{
    public static TextMotion GraphemeLeft => new StepMotion(StepDirection.Backward, TextUnit.Grapheme);
    public static TextMotion GraphemeRight => new StepMotion(StepDirection.Forward, TextUnit.Grapheme);
    public static TextMotion SubwordLeft => new StepMotion(StepDirection.Backward, TextUnit.Subword);
    public static TextMotion SubwordRight => new StepMotion(StepDirection.Forward, TextUnit.Subword);
    public static TextMotion WordLeft => new StepMotion(StepDirection.Backward, TextUnit.Word);
    public static TextMotion WordRight => new StepMotion(StepDirection.Forward, TextUnit.Word);
    public static TextMotion LineStart => new StepMotion(StepDirection.Backward, TextUnit.LineBoundary);
    public static TextMotion LineEnd => new StepMotion(StepDirection.Forward, TextUnit.LineBoundary);
    public static TextMotion DocumentStart => new StepMotion(StepDirection.Backward, TextUnit.Document);
    public static TextMotion DocumentEnd => new StepMotion(StepDirection.Forward, TextUnit.Document);
    public static TextMotion LineUp => new VerticalMotion(VerticalDirection.Up, 1);
    public static TextMotion LineDown => new VerticalMotion(VerticalDirection.Down, 1);
    public static TextMotion PageUp(int lines = 25) => new VerticalMotion(VerticalDirection.Up, Math.Max(1, lines)) { IsPage = true };
    public static TextMotion PageDown(int lines = 25) => new VerticalMotion(VerticalDirection.Down, Math.Max(1, lines)) { IsPage = true };

    public bool Equals(TextMotion other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is TextMotion other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(TextMotion left, TextMotion right) => left.Equals(right);
    public static bool operator !=(TextMotion left, TextMotion right) => !left.Equals(right);
}

public static class LineEndingExtensions
{
    public static string AsString(this LineEnding lineEnding) =>
        lineEnding == LineEnding.CrLf ? "\r\n" : "\n";
}

public static class TextSegmentation
{
    private const int StackLineThreshold = 512;

    private enum CharKind : byte
    {
        Newline,
        Whitespace,
        Identifier,
        Punctuation
    }

    public static ByteOffset Step(Rope text, ByteOffset offset, StepDirection direction, TextUnit unit) =>
        unit switch
        {
            TextUnit.Grapheme => direction == StepDirection.Forward
                ? text.NextGraphemeBoundary(offset)
                : text.PreviousGraphemeBoundary(offset),
            TextUnit.Word => direction == StepDirection.Forward
                ? NextWordBoundary(text, offset)
                : PreviousWordBoundary(text, offset),
            TextUnit.Subword => direction == StepDirection.Forward
                ? NextSubwordBoundary(text, offset)
                : PreviousSubwordBoundary(text, offset),
            TextUnit.LineBoundary => StepLineBoundary(text, offset, direction),
            TextUnit.Document => direction == StepDirection.Forward ? text.ByteLength : ByteOffset.Zero,
            _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, null)
        };

    public static int MeasureLeadingIndentColumns(
        Rope text,
        Interval<ByteOffset> lineSpan,
        int tabSize,
        out ByteOffset firstNonWhitespaceOffset)
    {
        int effectiveTab = Math.Max(1, tabSize);
        int cols = 0;
        int cursor = lineSpan.Start.Value;

        while (cursor < lineSpan.End.Value)
        {
            var (chunkStart, chunkBytes) = text.ReadChunkAt(new ByteOffset(cursor));
            if (chunkBytes.IsEmpty)
                break;

            int local = cursor - chunkStart.Value;
            int take = Math.Min(lineSpan.End.Value - cursor, chunkBytes.Length - local);
            ReadOnlySpan<byte> slice = chunkBytes.Span.Slice(local, take);
            for (int i = 0; i < slice.Length; i++)
            {
                byte b = slice[i];
                if (b == (byte)' ')
                {
                    cols++;
                }
                else if (b == (byte)'\t')
                {
                    cols += effectiveTab - (cols % effectiveTab);
                }
                else
                {
                    firstNonWhitespaceOffset = new ByteOffset(cursor + i);
                    return cols;
                }
            }

            cursor += take;
        }

        firstNonWhitespaceOffset = lineSpan.End;
        return cols;
    }

    public static Interval<ByteOffset> WordAt(Rope text, ByteOffset offset)
    {
        if (text.IsEmpty)
            return Interval<ByteOffset>.EmptyAt(ByteOffset.Zero);

        TextPosition pos = text.ToPosition(offset);
        Interval<ByteOffset> lineSpan = text.GetLineSpan(pos.Line);
        int lineLen = lineSpan.End - lineSpan.Start;
        if (lineLen == 0)
            return Interval<ByteOffset>.EmptyAt(offset);

        byte[]? rented = lineLen > StackLineThreshold ? ArrayPool<byte>.Shared.Rent(lineLen) : null;
        Span<byte> lineBytes = rented is not null ? rented.AsSpan(0, lineLen) : stackalloc byte[lineLen];
        try
        {
            text.CopyBytes(lineSpan, lineBytes);
            int local = offset - lineSpan.Start;
            if (local >= lineBytes.Length)
                local = PreviousRuneIndex(lineBytes, lineBytes.Length);

            Rune.DecodeFromUtf8(lineBytes[local..], out Rune centerRune, out _);
            CharKind targetKind = Classify(centerRune);
            if (targetKind is CharKind.Whitespace or CharKind.Newline)
                return Interval<ByteOffset>.EmptyAt(offset);

            int start = local;
            while (start > 0)
            {
                int prev = PreviousRuneIndex(lineBytes, start);
                Rune.DecodeFromUtf8(lineBytes[prev..], out Rune r, out _);
                if (Classify(r) != targetKind)
                    break;
                start = prev;
            }

            int end = local;
            while (end < lineBytes.Length)
            {
                Rune.DecodeFromUtf8(lineBytes[end..], out Rune r, out int len);
                if (Classify(r) != targetKind)
                    break;
                end += len;
            }

            return new Interval<ByteOffset>(lineSpan.Start + start, lineSpan.Start + end);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static ByteOffset StepLineBoundary(Rope text, ByteOffset offset, StepDirection direction)
    {
        TextPosition pos = text.ToPosition(offset);
        Interval<ByteOffset> lineSpan = text.GetLineSpan(pos.Line);
        if (direction == StepDirection.Forward)
            return lineSpan.End;

        MeasureLeadingIndentColumns(text, lineSpan, 4, out ByteOffset smartHome);
        return offset == smartHome || smartHome == lineSpan.End
            ? lineSpan.Start
            : smartHome;
    }

    private static ByteOffset NextWordBoundary(Rope text, ByteOffset offset)
    {
        if (offset >= text.ByteLength)
            return text.ByteLength;

        TextPosition pos = text.ToPosition(offset);
        Interval<ByteOffset> lineSpan = text.GetLineSpan(pos.Line);
        if (offset == lineSpan.End)
            return offset + 1;

        int lineLen = lineSpan.End - lineSpan.Start;
        byte[]? rented = lineLen > StackLineThreshold ? ArrayPool<byte>.Shared.Rent(lineLen) : null;
        Span<byte> lineBytes = rented is not null ? rented.AsSpan(0, lineLen) : stackalloc byte[lineLen];
        try
        {
            text.CopyBytes(lineSpan, lineBytes);
            int i = offset - lineSpan.Start;

            while (i < lineBytes.Length)
            {
                Rune.DecodeFromUtf8(lineBytes[i..], out Rune r, out int len);
                if (Classify(r) != CharKind.Whitespace)
                    break;
                i += len;
            }

            if (i >= lineBytes.Length)
                return lineSpan.End;

            Rune.DecodeFromUtf8(lineBytes[i..], out Rune first, out int firstLen);
            CharKind kind = Classify(first);
            i += firstLen;

            while (i < lineBytes.Length)
            {
                Rune.DecodeFromUtf8(lineBytes[i..], out Rune r, out int len);
                if (Classify(r) != kind)
                    break;
                i += len;
            }

            return lineSpan.Start + i;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static ByteOffset PreviousWordBoundary(Rope text, ByteOffset offset)
    {
        if (offset <= ByteOffset.Zero)
            return ByteOffset.Zero;

        TextPosition pos = text.ToPosition(offset);
        Interval<ByteOffset> lineSpan = text.GetLineSpan(pos.Line);
        if (offset == lineSpan.Start)
            return offset - 1;

        int lineLen = offset - lineSpan.Start;
        byte[]? rented = lineLen > StackLineThreshold ? ArrayPool<byte>.Shared.Rent(lineLen) : null;
        Span<byte> lineBytes = rented is not null ? rented.AsSpan(0, lineLen) : stackalloc byte[lineLen];
        try
        {
            text.CopyBytes(new Interval<ByteOffset>(lineSpan.Start, offset), lineBytes);
            int i = lineLen;

            while (i > 0)
            {
                int prev = PreviousRuneIndex(lineBytes, i);
                Rune.DecodeFromUtf8(lineBytes[prev..], out Rune r, out _);
                if (Classify(r) != CharKind.Whitespace)
                    break;
                i = prev;
            }

            if (i == 0)
                return lineSpan.Start;

            int anchorIdx = PreviousRuneIndex(lineBytes, i);
            Rune.DecodeFromUtf8(lineBytes[anchorIdx..], out Rune anchorRune, out _);
            CharKind kind = Classify(anchorRune);
            i = anchorIdx;

            while (i > 0)
            {
                int prev = PreviousRuneIndex(lineBytes, i);
                Rune.DecodeFromUtf8(lineBytes[prev..], out Rune r, out _);
                if (Classify(r) != kind)
                    break;
                i = prev;
            }

            return lineSpan.Start + i;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static ByteOffset NextSubwordBoundary(Rope text, ByteOffset offset)
    {
        if (offset >= text.ByteLength)
            return text.ByteLength;

        TextPosition pos = text.ToPosition(offset);
        Interval<ByteOffset> lineSpan = text.GetLineSpan(pos.Line);
        if (offset == lineSpan.End)
            return offset + 1;

        int lineLen = lineSpan.End - lineSpan.Start;
        byte[]? rented = lineLen > StackLineThreshold ? ArrayPool<byte>.Shared.Rent(lineLen) : null;
        Span<byte> lineBytes = rented is not null ? rented.AsSpan(0, lineLen) : stackalloc byte[lineLen];
        try
        {
            text.CopyBytes(lineSpan, lineBytes);
            return lineSpan.Start + NextSubwordOffsetInLine(lineBytes, offset - lineSpan.Start);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static ByteOffset PreviousSubwordBoundary(Rope text, ByteOffset offset)
    {
        if (offset <= ByteOffset.Zero)
            return ByteOffset.Zero;

        TextPosition pos = text.ToPosition(offset);
        Interval<ByteOffset> lineSpan = text.GetLineSpan(pos.Line);
        if (offset == lineSpan.Start)
            return offset - 1;

        int lineLen = lineSpan.End - lineSpan.Start;
        byte[]? rented = lineLen > StackLineThreshold ? ArrayPool<byte>.Shared.Rent(lineLen) : null;
        Span<byte> lineBytes = rented is not null ? rented.AsSpan(0, lineLen) : stackalloc byte[lineLen];
        try
        {
            text.CopyBytes(lineSpan, lineBytes);
            int targetLocal = offset - lineSpan.Start;
            int cursor = 0;
            int best = 0;
            while (cursor < targetLocal)
            {
                best = cursor;
                int next = NextSubwordOffsetInLine(lineBytes, cursor);
                if (next <= cursor)
                    break;
                cursor = next;
            }

            return lineSpan.Start + best;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static int NextSubwordOffsetInLine(ReadOnlySpan<byte> lineBytes, int startIndex)
    {
        int i = startIndex;
        while (i < lineBytes.Length)
        {
            Rune.DecodeFromUtf8(lineBytes[i..], out Rune r, out int len);
            if (Classify(r) != CharKind.Whitespace && r.Value != '_')
                break;
            i += len;
        }

        if (i >= lineBytes.Length)
            return lineBytes.Length;

        Rune.DecodeFromUtf8(lineBytes[i..], out Rune first, out int firstLen);
        if (Classify(first) != CharKind.Identifier)
        {
            i += firstLen;
            while (i < lineBytes.Length)
            {
                Rune.DecodeFromUtf8(lineBytes[i..], out Rune r, out int len);
                if (Classify(r) != CharKind.Punctuation)
                    break;
                i += len;
            }
            return i;
        }

        bool prevUpper = Rune.IsUpper(first);
        int runCount = 1;
        i += firstLen;

        while (i < lineBytes.Length)
        {
            Rune.DecodeFromUtf8(lineBytes[i..], out Rune r, out int len);
            if (Classify(r) != CharKind.Identifier || r.Value == '_')
                break;

            bool currUpper = Rune.IsUpper(r);
            if (!prevUpper && currUpper)
                break;

            if (prevUpper && currUpper && runCount >= 1)
            {
                int nextIdx = i + len;
                if (nextIdx < lineBytes.Length)
                {
                    Rune.DecodeFromUtf8(lineBytes[nextIdx..], out Rune lookahead, out _);
                    if (Rune.IsLower(lookahead))
                        break;
                }
            }

            prevUpper = currUpper;
            runCount++;
            i += len;
        }

        return i;
    }

    private static int PreviousRuneIndex(ReadOnlySpan<byte> utf8, int index)
    {
        int i = index - 1;
        while (i > 0 && (utf8[i] & 0xC0) == 0x80)
            i--;
        return i;
    }

    private static CharKind Classify(Rune r)
    {
        if (r.Value is '\n' or '\r')
            return CharKind.Newline;
        if (Rune.IsWhiteSpace(r))
            return CharKind.Whitespace;
        if (r.Value == '_' || Rune.IsLetterOrDigit(r))
            return CharKind.Identifier;

        return Rune.GetUnicodeCategory(r) == UnicodeCategory.ConnectorPunctuation
            ? CharKind.Identifier
            : CharKind.Punctuation;
    }
}
