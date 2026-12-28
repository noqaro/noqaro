using System.Buffers;
using System.Text;

namespace Noqaro.Text;

public readonly record struct TextSummary(
    int Bytes,
    int CharsUtf16,
    int Lines,
    int FirstLineCharsUtf16,
    int LastLineBytes,
    int LastLineCharsUtf16,
    int MaxLineCharsUtf16,
    bool IsAscii,
    RollingHash Hash,
    bool HasTab = false) : IMonoid<TextSummary>
{
    private static readonly SearchValues<byte> s_asciiBreakOrTab = SearchValues.Create("\n\t"u8);

    public static TextSummary Identity => new(
        Bytes: 0,
        CharsUtf16: 0,
        Lines: 0,
        FirstLineCharsUtf16: 0,
        LastLineBytes: 0,
        LastLineCharsUtf16: 0,
        MaxLineCharsUtf16: 0,
        IsAscii: true,
        Hash: RollingHash.Identity,
        HasTab: false);

    public static TextSummary Combine(in TextSummary left, in TextSummary right)
    {
        if (left.Bytes == 0)
            return right;
        if (right.Bytes == 0)
            return left;

        int seamLineChars = left.LastLineCharsUtf16 + right.FirstLineCharsUtf16;
        int firstLineChars = left.Lines == 0 ? seamLineChars : left.FirstLineCharsUtf16;
        int lastLineBytes = right.Lines == 0 ? left.LastLineBytes + right.LastLineBytes : right.LastLineBytes;
        int lastLineChars = right.Lines == 0 ? seamLineChars : right.LastLineCharsUtf16;
        int maxLineChars = Math.Max(Math.Max(left.MaxLineCharsUtf16, right.MaxLineCharsUtf16), seamLineChars);

        return new TextSummary(
            Bytes: left.Bytes + right.Bytes,
            CharsUtf16: left.CharsUtf16 + right.CharsUtf16,
            Lines: left.Lines + right.Lines,
            FirstLineCharsUtf16: firstLineChars,
            LastLineBytes: lastLineBytes,
            LastLineCharsUtf16: lastLineChars,
            MaxLineCharsUtf16: maxLineChars,
            IsAscii: left.IsAscii && right.IsAscii,
            Hash: RollingHash.Combine(left.Hash, right.Hash),
            HasTab: left.HasTab || right.HasTab);
    }

    public static TextSummary MeasureUtf8(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
            return Identity;

        if (Ascii.IsValid(utf8))
            return MeasureAscii(utf8);

        return MeasureGeneralUtf8(utf8);
    }

    private static TextSummary MeasureAscii(ReadOnlySpan<byte> ascii)
    {
        int bytes = ascii.Length;
        int lines = 0;
        int firstLineChars = -1;
        int maxLineChars = 0;
        int lineStart = 0;
        bool hasTab = false;
        int cursor = 0;

        while (cursor < bytes)
        {
            int rel = ascii[cursor..].IndexOfAny(s_asciiBreakOrTab);
            if (rel < 0)
                break;

            int pos = cursor + rel;
            if (ascii[pos] == (byte)'\n')
            {
                int lineLen = pos - lineStart;
                if (firstLineChars < 0)
                    firstLineChars = lineLen;
                if (lineLen > maxLineChars)
                    maxLineChars = lineLen;

                lines++;
                lineStart = pos + 1;
            }
            else
            {
                hasTab = true;
            }

            cursor = pos + 1;
        }

        int lastLineLen = bytes - lineStart;
        if (firstLineChars < 0)
            firstLineChars = lastLineLen;
        if (lastLineLen > maxLineChars)
            maxLineChars = lastLineLen;

        return new TextSummary(
            Bytes: bytes,
            CharsUtf16: bytes,
            Lines: lines,
            FirstLineCharsUtf16: firstLineChars,
            LastLineBytes: lastLineLen,
            LastLineCharsUtf16: lastLineLen,
            MaxLineCharsUtf16: maxLineChars,
            IsAscii: true,
            Hash: RollingHash.Compute(ascii),
            HasTab: hasTab);
    }

    private static unsafe TextSummary MeasureGeneralUtf8(ReadOnlySpan<byte> utf8)
    {
        int bytes = utf8.Length;
        int charsUtf16 = 0;
        int lines = 0;
        int firstLineChars = -1;
        int maxLineChars = 0;
        int currentLineChars = 0;
        int lastNewlineByteIndex = -1;
        bool hasTab = false;

        fixed (byte* ptr = utf8)
        {
            for (int i = 0; i < bytes; i++)
            {
                byte b = ptr[i];
                if (b < 0x80)
                {
                    charsUtf16++;
                    if (b == (byte)'\n')
                    {
                        if (firstLineChars < 0)
                            firstLineChars = currentLineChars;
                        if (currentLineChars > maxLineChars)
                            maxLineChars = currentLineChars;

                        lines++;
                        currentLineChars = 0;
                        lastNewlineByteIndex = i;
                    }
                    else
                    {
                        if (b == (byte)'\t')
                            hasTab = true;
                        currentLineChars++;
                    }
                }
                else if ((b & 0xC0) != 0x80)
                {
                    int width = b >= 0xF0 ? 2 : 1;
                    charsUtf16 += width;
                    currentLineChars += width;
                }
            }
        }

        if (firstLineChars < 0)
            firstLineChars = currentLineChars;
        if (currentLineChars > maxLineChars)
            maxLineChars = currentLineChars;

        int lastLineBytes = lastNewlineByteIndex < 0
            ? bytes
            : bytes - (lastNewlineByteIndex + 1);

        return new TextSummary(
            Bytes: bytes,
            CharsUtf16: charsUtf16,
            Lines: lines,
            FirstLineCharsUtf16: firstLineChars,
            LastLineBytes: lastLineBytes,
            LastLineCharsUtf16: currentLineChars,
            MaxLineCharsUtf16: maxLineChars,
            IsAscii: false,
            Hash: RollingHash.Compute(utf8),
            HasTab: hasTab);
    }
}

public readonly record struct LineBreakCount(int Value) : IComparable<LineBreakCount>, IMonoid<LineBreakCount>
{
    public static LineBreakCount Identity => new(0);
    public static LineBreakCount Combine(in LineBreakCount left, in LineBreakCount right) => new(left.Value + right.Value);
    public int CompareTo(LineBreakCount other) => Value.CompareTo(other.Value);
}

internal readonly struct ByteDimension : IDimension<TextSummary, ByteOffset>
{
    public static ByteOffset Project(in TextSummary summary) => new(summary.Bytes);
}

internal readonly struct Utf16Dimension : IDimension<TextSummary, Utf16Offset>
{
    public static Utf16Offset Project(in TextSummary summary) => new(summary.CharsUtf16);
}

internal readonly struct TextPositionDimension : IDimension<TextSummary, TextPosition>
{
    public static TextPosition Project(in TextSummary summary) => new(summary.Lines, summary.LastLineCharsUtf16);
}

internal readonly struct Utf8PositionDimension : IDimension<TextSummary, Utf8Position>
{
    public static Utf8Position Project(in TextSummary summary) => new(summary.Lines, summary.LastLineBytes);
}

internal readonly struct LineBreakDimension : IDimension<TextSummary, LineBreakCount>
{
    public static LineBreakCount Project(in TextSummary summary) => new(summary.Lines);
}

internal readonly struct TextChunk : ISummarizable<TextSummary>, ICoalescable<TextChunk>
{
    public const int TargetMergeBytes = 2048;
    public const int MaxChunkBytes = 4096;

    public ReadOnlyMemory<byte> Bytes { get; }
    public TextSummary Summary { get; }

    public TextChunk(ReadOnlyMemory<byte> bytes)
    {
        Bytes = bytes;
        Summary = TextSummary.MeasureUtf8(bytes.Span);
    }

    public TextChunk(ReadOnlyMemory<byte> bytes, TextSummary summary)
    {
        Bytes = bytes;
        Summary = summary;
    }

    public static bool TryMerge(in TextChunk left, in TextChunk right, out TextChunk merged)
    {
        int combinedLength = left.Bytes.Length + right.Bytes.Length;
        if (combinedLength > TargetMergeBytes)
        {
            merged = default;
            return false;
        }

        byte[] buffer = new byte[combinedLength];
        left.Bytes.Span.CopyTo(buffer);
        right.Bytes.Span.CopyTo(buffer.AsSpan(left.Bytes.Length));
        TextSummary leftSum = left.Summary;
        TextSummary rightSum = right.Summary;
        merged = new TextChunk(buffer, TextSummary.Combine(in leftSum, in rightSum));
        return true;
    }

    public TextChunk Slice(int startByte, int length) =>
        startByte == 0 && length == Bytes.Length
            ? this
            : new TextChunk(Bytes.Slice(startByte, length));
}
