using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;

namespace Noqaro.Text;

public sealed record RopeDecoded(Rope Text, TextEncoding Encoding, LineEnding LineEnding);
public sealed record RopeDecodeMalformed(ByteOffset At, string Reason);

public union RopeDecodeResult(RopeDecoded, RopeDecodeMalformed) : IEquatable<RopeDecodeResult>
{
    public bool Equals(RopeDecodeResult other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is RopeDecodeResult other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(RopeDecodeResult left, RopeDecodeResult right) => left.Equals(right);
    public static bool operator !=(RopeDecodeResult left, RopeDecodeResult right) => !left.Equals(right);
}

/// <summary>
/// Immutable UTF-8 text sequence with line breaks normalized to <c>\n</c>.
/// </summary>
public sealed class Rope : IEquatable<Rope>
{
    public static Rope Empty { get; } = new(SumTree<TextChunk, TextSummary>.Empty);
    public static Rope Newline { get; } = new(SumTree<TextChunk, TextSummary>.FromItem(new TextChunk("\n"u8.ToArray())));

    internal SumTree<TextChunk, TextSummary> Tree { get; }

    internal Rope(SumTree<TextChunk, TextSummary> tree)
    {
        Tree = tree;
    }

    public TextSummary Summary => Tree.Summary;
    public ByteOffset ByteLength => new(Tree.Summary.Bytes);
    public Utf16Offset Utf16Length => new(Tree.Summary.CharsUtf16);
    public int LineCount => Tree.Summary.Lines + 1;
    public int MaxLineUtf16Length => Tree.Summary.MaxLineCharsUtf16;
    public bool IsEmpty => Tree.IsEmpty;
    public bool IsAscii => Tree.Summary.IsAscii;
    public bool HasTab => Tree.Summary.HasTab;
    public RollingHash Hash => Tree.Summary.Hash;

    public static RopeDecodeResult Decode(ReadOnlySpan<byte> rawBytes)
    {
        if (rawBytes.IsEmpty)
            return new RopeDecoded(Empty, TextEncoding.Utf8, LineEnding.Lf);

        if (rawBytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            return DecodeUtf8Core(rawBytes[3..], TextEncoding.Utf8Bom, byteBaseOffset: 3);

        if (rawBytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
            return DecodeUtf16Core(rawBytes[2..], bigEndian: false, TextEncoding.Utf16Le, byteBaseOffset: 2);

        if (rawBytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
            return DecodeUtf16Core(rawBytes[2..], bigEndian: true, TextEncoding.Utf16Be, byteBaseOffset: 2);

        return DecodeUtf8Core(rawBytes, TextEncoding.Utf8, byteBaseOffset: 0);
    }

    public static Rope FromUtf8(ReadOnlySpan<byte> utf8)
    {
        RopeDecodeResult decoded = DecodeUtf8Core(utf8, TextEncoding.Utf8, byteBaseOffset: 0);
        if (decoded.Value is RopeDecoded valid)
            return valid.Text;

        var malformed = (RopeDecodeMalformed)decoded.Value!;
        throw new ArgumentException($"Invalid UTF-8 sequence at byte {malformed.At}: {malformed.Reason}", nameof(utf8));
    }

    public static Rope FromChars(ReadOnlySpan<char> chars)
    {
        if (chars.IsEmpty)
            return Empty;

        int maxBytes = Encoding.UTF8.GetMaxByteCount(chars.Length);
        byte[]? rented = maxBytes > 1024 ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
        Span<byte> utf8Buffer = rented is not null ? rented.AsSpan(0, maxBytes) : stackalloc byte[maxBytes];

        try
        {
            OperationStatus status = Utf8.FromUtf16(chars, utf8Buffer, out _, out int bytesWritten, replaceInvalidSequences: false);
            if (status != OperationStatus.Done)
                throw new ArgumentException("Input span contains unpaired UTF-16 surrogates.", nameof(chars));

            return BuildNormalizedUtf8Rope(utf8Buffer[..bytesWritten], out _);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static Rope Concat(Rope left, Rope right)
    {
        if (left.IsEmpty)
            return right;
        if (right.IsEmpty)
            return left;

        return new Rope(SumTree<TextChunk, TextSummary>.Concat(left.Tree, right.Tree));
    }

    public static Rope operator +(Rope left, Rope right) => Concat(left, right);

    public Rope Slice(Interval<ByteOffset> span)
    {
        ValidateIntervalOnScalarBoundaries(span);
        if (span.IsEmpty)
            return Empty;
        if (span.Start.Value == 0 && span.End == ByteLength)
            return this;

        var (_, suffix) = SplitAtByte(span.Start);
        var (middle, _) = suffix.SplitAtByte(new ByteOffset(span.End - span.Start));
        return middle;
    }

    public Rope Replace(Interval<ByteOffset> span, Rope inserted)
    {
        ValidateIntervalOnScalarBoundaries(span);
        if (span.IsEmpty && inserted.IsEmpty)
            return this;

        var (prefix, rest) = SplitAtByte(span.Start);
        var (_, suffix) = rest.SplitAtByte(new ByteOffset(span.End - span.Start));
        return Concat(Concat(prefix, inserted), suffix);
    }

    public Interval<ByteOffset> GetLineSpan(int line)
    {
        int totalLines = LineCount;
        if ((uint)line >= (uint)totalLines)
            throw new ArgumentOutOfRangeException(nameof(line));

        ByteOffset start = line == 0 ? ByteOffset.Zero : LineStartByteOffset(line);
        ByteOffset end = line == totalLines - 1
            ? ByteLength
            : new ByteOffset(LineStartByteOffset(line + 1).Value - 1);

        return new Interval<ByteOffset>(start, end);
    }

    public Interval<ByteOffset> GetLineSpanIncludingDelimiter(int line)
    {
        Interval<ByteOffset> span = GetLineSpan(line);
        return line + 1 < LineCount
            ? new Interval<ByteOffset>(span.Start, span.End + 1)
            : span;
    }

    public Rope SliceLine(int line) => Slice(GetLineSpan(line));

    public bool TryGetByteAt(ByteOffset offset, out byte value)
    {
        if ((uint)offset.Value >= (uint)ByteLength.Value)
        {
            value = 0;
            return false;
        }

        Tree.TrySeekClamped<ByteDimension, ByteOffset>(offset, Affinity.Forward, out TextSummary prefix, out TextChunk chunk);
        int local = offset.Value - prefix.Bytes;
        value = chunk.Bytes.Span[local];
        return true;
    }

    public int CopyBytes(Interval<ByteOffset> span, Span<byte> destination)
    {
        if (span.End > ByteLength)
            throw new ArgumentOutOfRangeException(nameof(span));

        int total = span.End - span.Start;
        if (total == 0)
            return 0;
        if (destination.Length < total)
            throw new ArgumentException("Destination span is too short.", nameof(destination));

        int written = 0;
        foreach (var (prefix, chunk) in Tree.EnumerateFrom<ByteDimension, ByteOffset>(span.Start, Affinity.Forward))
        {
            int chunkStart = prefix.Bytes;
            if (chunkStart >= span.End.Value)
                break;

            ReadOnlySpan<byte> bytes = chunk.Bytes.Span;
            int localStart = Math.Max(0, span.Start.Value - chunkStart);
            int localEnd = Math.Min(bytes.Length, span.End.Value - chunkStart);
            int len = localEnd - localStart;
            if (len > 0)
            {
                bytes.Slice(localStart, len).CopyTo(destination.Slice(written, len));
                written += len;
            }
        }

        return written;
    }

    public string DecodeSlice(Interval<ByteOffset> span)
    {
        ValidateIntervalOnScalarBoundaries(span);
        int byteLen = span.End - span.Start;
        if (byteLen == 0)
            return string.Empty;

        var (firstStart, firstChunk) = ReadChunkAt(span.Start);
        int firstLocal = span.Start.Value - firstStart.Value;
        if (!firstChunk.IsEmpty && firstChunk.Length - firstLocal >= byteLen)
            return Encoding.UTF8.GetString(firstChunk.Span.Slice(firstLocal, byteLen));

        byte[]? rented = byteLen > 1024 ? ArrayPool<byte>.Shared.Rent(byteLen) : null;
        Span<byte> buf = rented is not null ? rented.AsSpan(0, byteLen) : stackalloc byte[byteLen];
        try
        {
            CopyBytes(span, buf);
            return Encoding.UTF8.GetString(buf);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public void CollectWrapCandidateLines(int maxColumns, int tabSize, ICollection<int> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (IsEmpty || maxColumns < 1)
            return;

        int effectiveTabSize = Math.Max(1, tabSize);
        var state = new WrapPruneState(maxColumns, effectiveTabSize, destination);
        Tree.TraversePruned(ref state, TryPruneWrapSubtree, ScanChunkWrapCandidates);
        if (state.CarryUpperCols > state.MaxColumns)
            destination.Add(state.CarryLine);
    }

    private struct WrapPruneState(int maxColumns, int tabSize, ICollection<int> destination)
    {
        public readonly int MaxColumns = maxColumns;
        public readonly int TabSize = tabSize;
        public readonly ICollection<int> Destination = destination;
        public int CarryLine;
        public long CarryUpperCols;
    }

    private static long ComputeColumnUpperBound(int charsUtf16, bool isAscii, bool hasTab, int tabSize)
    {
        int factor = hasTab
            ? Math.Max(isAscii ? 1 : 2, tabSize)
            : (isAscii ? 1 : 2);
        return (long)charsUtf16 * factor;
    }

    private static bool TryPruneWrapSubtree(ref WrapPruneState s, in TextSummary prefix, in TextSummary sub)
    {
        if (sub.Bytes == 0)
            return true;

        long firstUpper = ComputeColumnUpperBound(sub.FirstLineCharsUtf16, sub.IsAscii, sub.HasTab, s.TabSize);
        if (sub.Lines == 0)
        {
            s.CarryUpperCols += firstUpper;
            return true;
        }

        long maxUpper = ComputeColumnUpperBound(sub.MaxLineCharsUtf16, sub.IsAscii, sub.HasTab, s.TabSize);
        if (maxUpper <= s.MaxColumns)
        {
            if (s.CarryUpperCols + firstUpper > s.MaxColumns)
                s.Destination.Add(s.CarryLine);

            s.CarryLine = prefix.Lines + sub.Lines;
            s.CarryUpperCols = ComputeColumnUpperBound(sub.LastLineCharsUtf16, sub.IsAscii, sub.HasTab, s.TabSize);
            return true;
        }

        return false;
    }

    private static void ScanChunkWrapCandidates(ref WrapPruneState s, in TextSummary prefix, TextChunk chunk)
    {
        ReadOnlySpan<byte> bytes = chunk.Bytes.Span;
        int tabSize = s.TabSize;
        int maxCols = s.MaxColumns;
        int line = s.CarryLine;
        long cols = s.CarryUpperCols;

        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            if (b < 0x80)
            {
                if (b == (byte)'\n')
                {
                    if (cols > maxCols)
                        s.Destination.Add(line);
                    line++;
                    cols = 0;
                }
                else if (b == (byte)'\t')
                {
                    cols += tabSize - (cols % tabSize);
                }
                else
                {
                    cols++;
                }
            }
            else if ((b & 0xC0) != 0x80)
            {
                cols += 2;
            }
        }

        s.CarryLine = line;
        s.CarryUpperCols = cols;
    }

    public TextPosition ToPosition(ByteOffset offset)
    {
        ValidateScalarBoundary(offset);
        if (offset.Value == 0)
            return TextPosition.Zero;
        if (offset == ByteLength)
            return TextPositionDimension.Project(Tree.Summary);

        Tree.TrySeekClamped<ByteDimension, ByteOffset>(offset, Affinity.Forward, out TextSummary prefix, out TextChunk chunk);
        int localBytes = offset.Value - prefix.Bytes;
        TextSummary localSummary = TextSummary.MeasureUtf8(chunk.Bytes.Span[..localBytes]);
        TextSummary combined = TextSummary.Combine(in prefix, in localSummary);
        return TextPositionDimension.Project(in combined);
    }

    public Utf8Position ToUtf8Position(ByteOffset offset)
    {
        ValidateScalarBoundary(offset);
        if (offset.Value == 0)
            return Utf8Position.Zero;
        if (offset == ByteLength)
            return Utf8PositionDimension.Project(Tree.Summary);

        Tree.TrySeekClamped<ByteDimension, ByteOffset>(offset, Affinity.Forward, out TextSummary prefix, out TextChunk chunk);
        int localBytes = offset.Value - prefix.Bytes;
        TextSummary localSummary = TextSummary.MeasureUtf8(chunk.Bytes.Span[..localBytes]);
        TextSummary combined = TextSummary.Combine(in prefix, in localSummary);
        return Utf8PositionDimension.Project(in combined);
    }

    public ByteOffset ToByteOffset(TextPosition position)
    {
        if (position.Line < 0 || position.Column < 0)
            throw new ArgumentOutOfRangeException(nameof(position));
        if (IsEmpty || (position.Line == 0 && position.Column == 0))
            return ByteOffset.Zero;
        if (position.Line >= LineCount)
            return ByteLength;

        Interval<ByteOffset> lineSpan = GetLineSpan(position.Line);
        if (position.Column == 0 || lineSpan.IsEmpty)
            return lineSpan.Start;

        Utf16Offset lineStartUtf16 = ToUtf16Offset(lineSpan.Start);
        Utf16Offset lineEndUtf16 = ToUtf16Offset(lineSpan.End);
        int maxCols = lineEndUtf16 - lineStartUtf16;
        int clampedCol = Math.Min(position.Column, maxCols);
        return ToByteOffset(lineStartUtf16 + clampedCol);
    }

    public ByteOffset ToByteOffset(Utf8Position position)
    {
        if (position.Line < 0 || position.ByteColumn < 0)
            throw new ArgumentOutOfRangeException(nameof(position));
        if (IsEmpty || (position.Line == 0 && position.ByteColumn == 0))
            return ByteOffset.Zero;
        if (position.Line >= LineCount)
            return ByteLength;

        Interval<ByteOffset> lineSpan = GetLineSpan(position.Line);
        int maxBytes = lineSpan.End - lineSpan.Start;
        int clamped = Math.Min(position.ByteColumn, maxBytes);
        return SnapToScalarBoundary(lineSpan.Start + clamped, Affinity.Backward);
    }

    public Utf16Offset ToUtf16Offset(ByteOffset offset)
    {
        ValidateScalarBoundary(offset);
        if (offset.Value == 0)
            return Utf16Offset.Zero;
        if (offset == ByteLength)
            return Utf16Length;

        Tree.TrySeekClamped<ByteDimension, ByteOffset>(offset, Affinity.Forward, out TextSummary prefix, out TextChunk chunk);
        int localBytes = offset.Value - prefix.Bytes;
        TextSummary localSummary = TextSummary.MeasureUtf8(chunk.Bytes.Span[..localBytes]);
        return new Utf16Offset(prefix.CharsUtf16 + localSummary.CharsUtf16);
    }

    public ByteOffset ToByteOffset(Utf16Offset utf16Offset, Affinity surrogateAffinity = Affinity.Backward)
    {
        if ((uint)utf16Offset.Value > (uint)Utf16Length.Value)
            throw new ArgumentOutOfRangeException(nameof(utf16Offset));
        if (utf16Offset.Value == 0)
            return ByteOffset.Zero;
        if (utf16Offset == Utf16Length)
            return ByteLength;

        Tree.TrySeekClamped<Utf16Dimension, Utf16Offset>(utf16Offset, Affinity.Forward, out TextSummary prefix, out TextChunk chunk);
        int targetLocalUtf16 = utf16Offset.Value - prefix.CharsUtf16;
        ReadOnlySpan<byte> span = chunk.Bytes.Span;

        if (chunk.Summary.IsAscii)
            return new ByteOffset(prefix.Bytes + Math.Min(targetLocalUtf16, span.Length));

        int byteIdx = 0;
        int accUtf16 = 0;
        while (byteIdx < span.Length && accUtf16 < targetLocalUtf16)
        {
            int seqLen = Utf8SequenceLength(span[byteIdx]);
            int charWidth = seqLen == 4 ? 2 : 1;
            if (accUtf16 + charWidth > targetLocalUtf16)
            {
                if (surrogateAffinity == Affinity.Forward)
                    byteIdx += seqLen;
                break;
            }

            accUtf16 += charWidth;
            byteIdx += seqLen;
        }

        return new ByteOffset(prefix.Bytes + byteIdx);
    }

    public ByteOffset SnapToScalarBoundary(ByteOffset offset, Affinity affinity)
    {
        int clamped = Math.Clamp(offset.Value, 0, ByteLength.Value);
        if (clamped == 0 || clamped == ByteLength.Value || IsAscii)
            return new ByteOffset(clamped);

        Tree.TrySeekClamped<ByteDimension, ByteOffset>(new ByteOffset(clamped), Affinity.Forward, out TextSummary prefix, out TextChunk chunk);
        ReadOnlySpan<byte> span = chunk.Bytes.Span;
        int local = clamped - prefix.Bytes;

        if ((span[local] & 0xC0) != 0x80)
            return new ByteOffset(clamped);

        if (affinity == Affinity.Backward)
        {
            while (local > 0 && (span[local] & 0xC0) == 0x80)
                local--;
        }
        else
        {
            while (local < span.Length && (span[local] & 0xC0) == 0x80)
                local++;
        }

        return new ByteOffset(prefix.Bytes + local);
    }

    public ByteOffset NextGraphemeBoundary(ByteOffset offset)
    {
        ValidateScalarBoundary(offset);
        if (offset >= ByteLength)
            return ByteLength;

        if (IsAscii)
            return offset + 1;

        if (TryGetByteAt(offset, out byte b0) && b0 < 0x80)
        {
            if (offset.Value + 1 == ByteLength.Value || (TryGetByteAt(offset + 1, out byte b1) && b1 < 0x80))
                return offset + 1;
        }

        int remaining = ByteLength.Value - offset.Value;
        int windowBytes = Math.Min(remaining, 128);
        ByteOffset windowEnd = SnapToScalarBoundary(offset + windowBytes, Affinity.Backward);
        if (windowEnd == offset)
            windowEnd = SnapToScalarBoundary(offset + Math.Min(remaining, 4), Affinity.Forward);

        int len = windowEnd - offset;
        Span<byte> utf8Buf = stackalloc byte[len];
        CopyBytes(new Interval<ByteOffset>(offset, windowEnd), utf8Buf);

        Span<char> charBuf = stackalloc char[len];
        Utf8.ToUtf16(utf8Buf, charBuf, out _, out int charsWritten, replaceInvalidSequences: false);
        int elemChars = StringInfo.GetNextTextElementLength(charBuf[..charsWritten]);

        int byteAdvance = Encoding.UTF8.GetByteCount(charBuf[..elemChars]);
        return offset + byteAdvance;
    }

    public ByteOffset PreviousGraphemeBoundary(ByteOffset offset)
    {
        ValidateScalarBoundary(offset);
        if (offset.Value == 0)
            return ByteOffset.Zero;

        if (IsAscii || (TryGetByteAt(offset - 1, out byte prevByte) && prevByte < 0x80))
            return offset - 1;

        int windowBytes = Math.Min(offset.Value, 128);
        ByteOffset windowStart = SnapToScalarBoundary(offset - windowBytes, Affinity.Forward);
        if (windowStart == offset)
            windowStart = SnapToScalarBoundary(offset - Math.Min(offset.Value, 4), Affinity.Backward);

        int len = offset - windowStart;
        Span<byte> utf8Buf = len <= 256 ? stackalloc byte[len] : new byte[len];
        CopyBytes(new Interval<ByteOffset>(windowStart, offset), utf8Buf);

        Span<char> charBuf = len <= 256 ? stackalloc char[len] : new char[len];
        Utf8.ToUtf16(utf8Buf, charBuf, out _, out int charsWritten, replaceInvalidSequences: false);

        int pos = 0;
        int lastStart = 0;
        ReadOnlySpan<char> slice = charBuf[..charsWritten];
        while (pos < slice.Length)
        {
            lastStart = pos;
            pos += StringInfo.GetNextTextElementLength(slice[pos..]);
        }

        int byteRetreat = Encoding.UTF8.GetByteCount(slice[lastStart..]);
        return offset - byteRetreat;
    }

    public (ByteOffset ChunkStart, ReadOnlyMemory<byte> Bytes) ReadChunkAt(ByteOffset offset)
    {
        if ((uint)offset.Value >= (uint)ByteLength.Value)
            return (ByteLength, ReadOnlyMemory<byte>.Empty);

        Tree.TrySeekClamped<ByteDimension, ByteOffset>(offset, Affinity.Forward, out TextSummary prefix, out TextChunk chunk);
        return (new ByteOffset(prefix.Bytes), chunk.Bytes);
    }

    public ChunkEnumerator EnumerateChunks() => new(Tree.GetEnumerator());

    public bool TryFindNext(
        ReadOnlySpan<char> needle,
        ByteOffset startOffset,
        bool wrapAround,
        out Interval<ByteOffset> match)
    {
        ValidateScalarBoundary(startOffset);
        if (needle.IsEmpty)
        {
            match = Interval<ByteOffset>.EmptyAt(startOffset);
            return true;
        }

        int maxBytes = Encoding.UTF8.GetMaxByteCount(needle.Length);
        byte[]? rented = maxBytes > 512 ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
        Span<byte> utf8Needle = rented is not null ? rented.AsSpan(0, maxBytes) : stackalloc byte[maxBytes];
        try
        {
            OperationStatus status = Utf8.FromUtf16(needle, utf8Needle, out _, out int written, replaceInvalidSequences: false);
            if (status != OperationStatus.Done || written == 0)
            {
                match = default;
                return false;
            }

            return TryFindNext(utf8Needle[..written], startOffset, wrapAround, out match);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public bool TryFindNext(
        ReadOnlySpan<byte> utf8Needle,
        ByteOffset startOffset,
        bool wrapAround,
        out Interval<ByteOffset> match)
    {
        if ((uint)startOffset.Value > (uint)ByteLength.Value)
            throw new ArgumentOutOfRangeException(nameof(startOffset));

        if (utf8Needle.IsEmpty)
        {
            match = Interval<ByteOffset>.EmptyAt(startOffset);
            return true;
        }

        if (utf8Needle.Length > ByteLength.Value)
        {
            match = default;
            return false;
        }

        if (TryFindInByteWindow(utf8Needle, new Interval<ByteOffset>(startOffset, ByteLength), out match))
            return true;

        if (!wrapAround || startOffset.Value == 0)
            return false;

        int wrapEnd = Math.Min(ByteLength.Value, startOffset.Value + utf8Needle.Length - 1);
        return TryFindInByteWindow(utf8Needle, new Interval<ByteOffset>(ByteOffset.Zero, new ByteOffset(wrapEnd)), out match);
    }

    public ImmutableArray<Interval<ByteOffset>> FindAll(
        ReadOnlySpan<byte> utf8Needle,
        int maxMatches = int.MaxValue) =>
        FindAllInRange(utf8Needle, new Interval<ByteOffset>(ByteOffset.Zero, ByteLength), maxMatches);

    public ImmutableArray<Interval<ByteOffset>> FindAllInRange(
        ReadOnlySpan<byte> utf8Needle,
        Interval<ByteOffset> searchRange,
        int maxMatches = int.MaxValue)
    {
        if (utf8Needle.IsEmpty || maxMatches <= 0 || utf8Needle.Length > ByteLength.Value)
            return [];

        Interval<ByteOffset> bounds = searchRange.End > ByteLength
            ? new Interval<ByteOffset>(searchRange.Start, ByteLength)
            : searchRange;

        var results = ImmutableArray.CreateBuilder<Interval<ByteOffset>>();
        ByteOffset cursor = bounds.Start;

        while (results.Count < maxMatches && cursor.Value + utf8Needle.Length <= bounds.End.Value)
        {
            if (!TryFindInByteWindow(utf8Needle, new Interval<ByteOffset>(cursor, bounds.End), out Interval<ByteOffset> match))
                break;

            results.Add(match);
            cursor = match.End;
        }

        return results.ToImmutable();
    }

    private bool TryFindInByteWindow(
        ReadOnlySpan<byte> needle,
        Interval<ByteOffset> window,
        out Interval<ByteOffset> match)
    {
        int m = needle.Length;
        if (window.End - window.Start < m)
        {
            match = default;
            return false;
        }

        if (m == 1)
        {
            byte target = needle[0];
            foreach (var (prefix, chunk) in Tree.EnumerateFrom<ByteDimension, ByteOffset>(window.Start, Affinity.Forward))
            {
                int chunkGlobalStart = prefix.Bytes;
                if (chunkGlobalStart >= window.End.Value)
                    break;

                ReadOnlySpan<byte> bytes = chunk.Bytes.Span;
                int localStart = Math.Max(0, window.Start.Value - chunkGlobalStart);
                int localEnd = Math.Min(bytes.Length, window.End.Value - chunkGlobalStart);
                int idx = bytes[localStart..localEnd].IndexOf(target);
                if (idx >= 0)
                {
                    var at = new ByteOffset(chunkGlobalStart + localStart + idx);
                    match = new Interval<ByteOffset>(at, at + 1);
                    return true;
                }
            }

            match = default;
            return false;
        }

        int carryCapacity = (2 * m) - 2;
        byte[]? rented = carryCapacity > 512 ? ArrayPool<byte>.Shared.Rent(carryCapacity) : null;
        Span<byte> carry = rented is not null ? rented.AsSpan(0, carryCapacity) : stackalloc byte[carryCapacity];
        int carryLen = 0;

        try
        {
            foreach (var (prefix, chunk) in Tree.EnumerateFrom<ByteDimension, ByteOffset>(window.Start, Affinity.Forward))
            {
                int chunkGlobalStart = prefix.Bytes;
                if (chunkGlobalStart >= window.End.Value)
                    break;

                ReadOnlySpan<byte> bytes = chunk.Bytes.Span;
                int localStart = Math.Max(0, window.Start.Value - chunkGlobalStart);
                int localEnd = Math.Min(bytes.Length, window.End.Value - chunkGlobalStart);
                ReadOnlySpan<byte> slice = bytes[localStart..localEnd];
                if (slice.IsEmpty)
                    continue;

                int sliceGlobalStart = chunkGlobalStart + localStart;

                if (carryLen > 0)
                {
                    int take = Math.Min(slice.Length, m - 1);
                    slice[..take].CopyTo(carry[carryLen..]);
                    int combinedLen = carryLen + take;

                    if (combinedLen >= m)
                    {
                        int crossIdx = carry[..combinedLen].IndexOf(needle);
                        if (crossIdx >= 0)
                        {
                            var at = new ByteOffset((sliceGlobalStart - carryLen) + crossIdx);
                            match = new Interval<ByteOffset>(at, at + m);
                            return true;
                        }
                    }

                    if (slice.Length < m)
                    {
                        if (combinedLen > m - 1)
                        {
                            int drop = combinedLen - (m - 1);
                            carry.Slice(drop, m - 1).CopyTo(carry);
                            carryLen = m - 1;
                        }
                        else
                        {
                            carryLen = combinedLen;
                        }
                        continue;
                    }
                }
                else if (slice.Length < m)
                {
                    slice.CopyTo(carry);
                    carryLen = slice.Length;
                    continue;
                }

                int inSliceIdx = slice.IndexOf(needle);
                if (inSliceIdx >= 0)
                {
                    var at = new ByteOffset(sliceGlobalStart + inSliceIdx);
                    match = new Interval<ByteOffset>(at, at + m);
                    return true;
                }

                slice[^(m - 1)..].CopyTo(carry);
                carryLen = m - 1;
            }

            match = default;
            return false;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static (bool InsertSpaces, int TabSize) DetectIndentation(
        Rope text,
        bool fallbackInsertSpaces = true,
        int fallbackTabSize = 4)
    {
        int defaultWidth = fallbackTabSize is >= 1 and <= 16 ? fallbackTabSize : 4;
        if (text.IsEmpty)
            return (fallbackInsertSpaces, defaultWidth);

        int sampleLines = Math.Min(text.LineCount, 128);
        int tabIndentedLines = 0;
        int spaceIndentedLines = 0;
        int twoSpaceHits = 0;
        int fourSpaceHits = 0;
        int prevSpaces = 0;
        Span<byte> probe = stackalloc byte[64];

        for (int i = 0; i < sampleLines; i++)
        {
            Interval<ByteOffset> lineSpan = text.GetLineSpan(i);
            if (lineSpan.IsEmpty)
                continue;

            int take = Math.Min(lineSpan.End - lineSpan.Start, probe.Length);
            text.CopyBytes(new Interval<ByteOffset>(lineSpan.Start, lineSpan.Start + take), probe[..take]);
            ReadOnlySpan<byte> slice = probe[..take];

            int ws = 0;
            while (ws < slice.Length && (slice[ws] == (byte)' ' || slice[ws] == (byte)'\t'))
                ws++;

            if (ws == slice.Length && take == lineSpan.End - lineSpan.Start)
                continue;

            if (slice[0] == (byte)'\t')
            {
                tabIndentedLines++;
                prevSpaces = 0;
                continue;
            }

            int spaces = 0;
            while (spaces < slice.Length && slice[spaces] == (byte)' ')
                spaces++;

            if (spaces > 0)
            {
                spaceIndentedLines++;
                int diff = Math.Abs(spaces - prevSpaces);
                if (diff == 2)
                    twoSpaceHits++;
                else if (diff == 4)
                    fourSpaceHits++;
            }

            prevSpaces = spaces;
        }

        if (tabIndentedLines == 0 && spaceIndentedLines == 0)
            return (fallbackInsertSpaces, defaultWidth);
        if (tabIndentedLines > spaceIndentedLines)
            return (false, defaultWidth);

        int detectedWidth = twoSpaceHits > fourSpaceHits * 2
            ? 2
            : fourSpaceHits > 0
                ? 4
                : defaultWidth;
        return (true, detectedWidth);
    }

    public void WriteTo(IBufferWriter<byte> output, LineEnding lineEnding = LineEnding.Lf)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (IsEmpty)
            return;

        if (lineEnding == LineEnding.Lf)
        {
            foreach (ReadOnlyMemory<byte> chunk in EnumerateChunks())
                output.Write(chunk.Span);
            return;
        }

        foreach (ReadOnlyMemory<byte> chunk in EnumerateChunks())
        {
            ReadOnlySpan<byte> span = chunk.Span;
            while (!span.IsEmpty)
            {
                int lfIndex = span.IndexOf((byte)'\n');
                if (lfIndex < 0)
                {
                    output.Write(span);
                    break;
                }

                if (lfIndex > 0)
                    output.Write(span[..lfIndex]);

                Span<byte> crlf = output.GetSpan(2);
                crlf[0] = (byte)'\r';
                crlf[1] = (byte)'\n';
                output.Advance(2);
                span = span[(lfIndex + 1)..];
            }
        }
    }

    public byte[] ToUtf8Array(LineEnding lineEnding = LineEnding.Lf)
    {
        if (IsEmpty)
            return [];

        if (lineEnding == LineEnding.Lf)
        {
            byte[] result = new byte[ByteLength.Value];
            CopyBytes(new Interval<ByteOffset>(ByteOffset.Zero, ByteLength), result);
            return result;
        }

        var writer = new ArrayBufferWriter<byte>(ByteLength.Value + Tree.Summary.Lines);
        WriteTo(writer, lineEnding);
        return writer.WrittenSpan.ToArray();
    }

    public override string ToString()
    {
        if (IsEmpty)
            return string.Empty;

        return string.Create(Utf16Length.Value, this, static (dest, rope) =>
        {
            int writtenTotal = 0;
            foreach (ReadOnlyMemory<byte> chunk in rope.EnumerateChunks())
            {
                Utf8.ToUtf16(chunk.Span, dest[writtenTotal..], out _, out int charsWritten, replaceInvalidSequences: false);
                writtenTotal += charsWritten;
            }
        });
    }

    public bool Equals(Rope? other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null)
            return false;
        if (ReferenceEquals(Tree.Root, other.Tree.Root))
            return true;
        if (ByteLength != other.ByteLength || Hash != other.Hash)
            return false;

        return SequenceEqualChunks(this, other);
    }

    public override bool Equals(object? obj) => obj is Rope other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(ByteLength.Value, Hash.Value);
    public static bool operator ==(Rope? left, Rope? right) => Equals(left, right);
    public static bool operator !=(Rope? left, Rope? right) => !Equals(left, right);

    internal bool IsScalarBoundary(ByteOffset offset)
    {
        if (offset.Value < 0 || offset.Value > ByteLength.Value)
            return false;
        if (offset.Value == 0 || offset.Value == ByteLength.Value || IsAscii)
            return true;

        Tree.TrySeekClamped<ByteDimension, ByteOffset>(offset, Affinity.Forward, out TextSummary prefix, out TextChunk chunk);
        int local = offset.Value - prefix.Bytes;
        return (chunk.Bytes.Span[local] & 0xC0) != 0x80;
    }

    private (Rope Left, Rope Right) SplitAtByte(ByteOffset offset)
    {
        if (offset.Value == 0)
            return (Empty, this);
        if (offset == ByteLength)
            return (this, Empty);

        int targetByte = offset.Value;
        var (leftTree, rightTree) = Tree.Split<ByteDimension, ByteOffset>(
            offset,
            Affinity.Forward,
            (chunk, prefix) =>
            {
                int splitLocal = targetByte - prefix.Bytes;
                if (splitLocal <= 0)
                    return ItemSplit<TextChunk>.RightOnly(chunk);
                if (splitLocal >= chunk.Bytes.Length)
                    return ItemSplit<TextChunk>.LeftOnly(chunk);

                return ItemSplit<TextChunk>.Both(
                    chunk.Slice(0, splitLocal),
                    chunk.Slice(splitLocal, chunk.Bytes.Length - splitLocal));
            });

        return (new Rope(leftTree), new Rope(rightTree));
    }

    private ByteOffset LineStartByteOffset(int line)
    {
        var targetBreaks = new LineBreakCount(line);
        Tree.TrySeekClamped<LineBreakDimension, LineBreakCount>(targetBreaks, Affinity.Backward, out TextSummary prefix, out TextChunk chunk);
        int neededInChunk = line - prefix.Lines;
        ReadOnlySpan<byte> span = chunk.Bytes.Span;

        int pos = 0;
        while (neededInChunk > 0 && pos < span.Length)
        {
            int idx = span[pos..].IndexOf((byte)'\n');
            pos += idx + 1;
            neededInChunk--;
        }

        return new ByteOffset(prefix.Bytes + pos);
    }

    private void ValidateScalarBoundary(ByteOffset offset)
    {
        if ((uint)offset.Value > (uint)ByteLength.Value)
            throw new ArgumentOutOfRangeException(nameof(offset));
        if (!IsScalarBoundary(offset))
            throw new ArgumentException($"ByteOffset {offset} splits a multi-byte UTF-8 scalar.", nameof(offset));
    }

    private void ValidateIntervalOnScalarBoundaries(Interval<ByteOffset> span)
    {
        if (span.End > ByteLength)
            throw new ArgumentOutOfRangeException(nameof(span));
        if (!IsScalarBoundary(span.Start) || !IsScalarBoundary(span.End))
            throw new ArgumentException($"Interval {span} splits a multi-byte UTF-8 scalar.", nameof(span));
    }

    private static int Utf8SequenceLength(byte leadByte) => leadByte switch
    {
        < 0x80 => 1,
        < 0xE0 => 2,
        < 0xF0 => 3,
        _ => 4
    };

    private static bool SequenceEqualChunks(Rope a, Rope b)
    {
        ChunkEnumerator enumA = a.EnumerateChunks();
        ChunkEnumerator enumB = b.EnumerateChunks();
        ReadOnlySpan<byte> remA = default;
        ReadOnlySpan<byte> remB = default;

        while (true)
        {
            if (remA.IsEmpty)
            {
                if (!enumA.MoveNext())
                    return remB.IsEmpty && !enumB.MoveNext();
                remA = enumA.Current.Span;
            }

            if (remB.IsEmpty)
            {
                if (!enumB.MoveNext())
                    return false;
                remB = enumB.Current.Span;
            }

            int step = Math.Min(remA.Length, remB.Length);
            if (!remA[..step].SequenceEqual(remB[..step]))
                return false;

            remA = remA[step..];
            remB = remB[step..];
        }
    }

    private static RopeDecodeResult DecodeUtf8Core(ReadOnlySpan<byte> bytes, TextEncoding encoding, int byteBaseOffset)
    {
        if (!Utf8.IsValid(bytes))
        {
            int pos = 0;
            while (pos < bytes.Length)
            {
                OperationStatus status = Rune.DecodeFromUtf8(bytes[pos..], out _, out int consumed);
                if (status != OperationStatus.Done)
                    return new RopeDecodeMalformed(new ByteOffset(byteBaseOffset + pos), "Invalid UTF-8 byte sequence.");
                pos += consumed;
            }
        }

        Rope rope = BuildNormalizedUtf8Rope(bytes, out LineEnding lineEnding);
        return new RopeDecoded(rope, encoding, lineEnding);
    }

    private static RopeDecodeResult DecodeUtf16Core(ReadOnlySpan<byte> bytes, bool bigEndian, TextEncoding encoding, int byteBaseOffset)
    {
        if ((bytes.Length & 1) != 0)
            return new RopeDecodeMalformed(new ByteOffset(byteBaseOffset + bytes.Length - 1), "Odd byte length in UTF-16 stream.");

        int charCount = bytes.Length / 2;
        char[] rentedChars = ArrayPool<char>.Shared.Rent(charCount);
        try
        {
            Span<char> chars = rentedChars.AsSpan(0, charCount);
            for (int i = 0; i < charCount; i++)
            {
                byte b0 = bytes[i * 2];
                byte b1 = bytes[(i * 2) + 1];
                chars[i] = bigEndian
                    ? (char)((b0 << 8) | b1)
                    : (char)((b1 << 8) | b0);
            }

            int maxUtf8 = Encoding.UTF8.GetMaxByteCount(charCount);
            byte[] rentedUtf8 = ArrayPool<byte>.Shared.Rent(maxUtf8);
            try
            {
                OperationStatus status = Utf8.FromUtf16(chars, rentedUtf8, out int charsRead, out int bytesWritten, replaceInvalidSequences: false);
                if (status != OperationStatus.Done)
                {
                    return new RopeDecodeMalformed(
                        new ByteOffset(byteBaseOffset + (charsRead * 2)),
                        "Unpaired UTF-16 surrogate code unit.");
                }

                Rope rope = BuildNormalizedUtf8Rope(rentedUtf8.AsSpan(0, bytesWritten), out LineEnding lineEnding);
                return new RopeDecoded(rope, encoding, lineEnding);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rentedUtf8);
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rentedChars);
        }
    }

    private static Rope BuildNormalizedUtf8Rope(ReadOnlySpan<byte> validUtf8, out LineEnding predominantEol)
    {
        if (validUtf8.IsEmpty)
        {
            predominantEol = LineEnding.Lf;
            return Empty;
        }

        if (!validUtf8.Contains((byte)'\r'))
        {
            predominantEol = LineEnding.Lf;
            return ChunkCleanUtf8(validUtf8);
        }

        int crlfCount = 0;
        int lfOnlyCount = 0;
        byte[] normalized = new byte[validUtf8.Length];
        int writePos = 0;

        for (int i = 0; i < validUtf8.Length; i++)
        {
            byte b = validUtf8[i];
            if (b == (byte)'\r')
            {
                if (i + 1 < validUtf8.Length && validUtf8[i + 1] == (byte)'\n')
                    i++;
                crlfCount++;
                normalized[writePos++] = (byte)'\n';
            }
            else
            {
                if (b == (byte)'\n')
                    lfOnlyCount++;
                normalized[writePos++] = b;
            }
        }

        predominantEol = crlfCount > lfOnlyCount ? LineEnding.CrLf : LineEnding.Lf;
        return ChunkCleanUtf8(normalized.AsSpan(0, writePos));
    }

    private static Rope ChunkCleanUtf8(ReadOnlySpan<byte> cleanUtf8)
    {
        if (cleanUtf8.IsEmpty)
            return Empty;

        if (cleanUtf8.Length <= TextChunk.MaxChunkBytes)
            return new Rope(SumTree<TextChunk, TextSummary>.FromItem(new TextChunk(cleanUtf8.ToArray())));

        var chunks = new List<TextChunk>((cleanUtf8.Length + TextChunk.MaxChunkBytes - 1) / TextChunk.MaxChunkBytes);
        int pos = 0;
        while (pos < cleanUtf8.Length)
        {
            int len = Math.Min(TextChunk.MaxChunkBytes, cleanUtf8.Length - pos);
            if (pos + len < cleanUtf8.Length)
            {
                while (len > 0 && (cleanUtf8[pos + len] & 0xC0) == 0x80)
                    len--;
            }

            chunks.Add(new TextChunk(cleanUtf8.Slice(pos, len).ToArray()));
            pos += len;
        }

        return new Rope(SumTree<TextChunk, TextSummary>.FromItems(CollectionsMarshal.AsSpan(chunks)));
    }

    public struct ChunkEnumerator
    {
        private SumTree<TextChunk, TextSummary>.ItemEnumerator _inner;

        internal ChunkEnumerator(SumTree<TextChunk, TextSummary>.ItemEnumerator inner)
        {
            _inner = inner;
        }

        public readonly ReadOnlyMemory<byte> Current => _inner.Current.Bytes;
        public bool MoveNext() => _inner.MoveNext();
        public readonly ChunkEnumerator GetEnumerator() => this;
    }
}
