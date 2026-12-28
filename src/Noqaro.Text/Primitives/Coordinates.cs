using System.Globalization;
using System.Runtime.CompilerServices;

namespace Noqaro.Text;

public enum Affinity : byte
{
    Backward = 0,
    Forward = 1
}

public enum LineEnding : byte
{
    Lf = 0,
    CrLf = 1
}

public enum TextEncoding : byte
{
    Utf8 = 0,
    Utf8Bom = 1,
    Utf16Le = 2,
    Utf16Be = 3
}

public readonly record struct ByteOffset(int Value)
    : IComparable<ByteOffset>, IMonoid<ByteOffset>, ISpanFormattable, IUtf8SpanFormattable
{
    public static ByteOffset Zero => new(0);
    public static ByteOffset Identity => new(0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ByteOffset Combine(in ByteOffset left, in ByteOffset right) =>
        new(left.Value + right.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ByteOffset Clamp(ByteOffset min, ByteOffset max) =>
        new(Math.Clamp(Value, min.Value, max.Value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ByteOffset Min(ByteOffset left, ByteOffset right) =>
        left.Value <= right.Value ? left : right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ByteOffset Max(ByteOffset left, ByteOffset right) =>
        left.Value >= right.Value ? left : right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CompareTo(ByteOffset other) => Value.CompareTo(other.Value);

    public static ByteOffset operator +(ByteOffset left, ByteOffset right) => new(left.Value + right.Value);
    public static ByteOffset operator +(ByteOffset left, int bytes) => new(left.Value + bytes);
    public static int operator -(ByteOffset left, ByteOffset right) => left.Value - right.Value;
    public static ByteOffset operator -(ByteOffset left, int bytes) => new(left.Value - bytes);
    public static bool operator <(ByteOffset left, ByteOffset right) => left.Value < right.Value;
    public static bool operator <=(ByteOffset left, ByteOffset right) => left.Value <= right.Value;
    public static bool operator >(ByteOffset left, ByteOffset right) => left.Value > right.Value;
    public static bool operator >=(ByteOffset left, ByteOffset right) => left.Value >= right.Value;

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);

    public string ToString(string? format, IFormatProvider? formatProvider) =>
        Value.ToString(format, formatProvider);

    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        Value.TryFormat(destination, out charsWritten, format, provider);

    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        Value.TryFormat(utf8Destination, out bytesWritten, format, provider);
}

public readonly record struct Utf16Offset(int Value)
    : IComparable<Utf16Offset>, IMonoid<Utf16Offset>, ISpanFormattable, IUtf8SpanFormattable
{
    public static Utf16Offset Zero => new(0);
    public static Utf16Offset Identity => new(0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf16Offset Combine(in Utf16Offset left, in Utf16Offset right) =>
        new(left.Value + right.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CompareTo(Utf16Offset other) => Value.CompareTo(other.Value);

    public static Utf16Offset operator +(Utf16Offset left, Utf16Offset right) => new(left.Value + right.Value);
    public static Utf16Offset operator +(Utf16Offset left, int chars) => new(left.Value + chars);
    public static int operator -(Utf16Offset left, Utf16Offset right) => left.Value - right.Value;
    public static Utf16Offset operator -(Utf16Offset left, int chars) => new(left.Value - chars);
    public static bool operator <(Utf16Offset left, Utf16Offset right) => left.Value < right.Value;
    public static bool operator <=(Utf16Offset left, Utf16Offset right) => left.Value <= right.Value;
    public static bool operator >(Utf16Offset left, Utf16Offset right) => left.Value > right.Value;
    public static bool operator >=(Utf16Offset left, Utf16Offset right) => left.Value >= right.Value;

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);

    public string ToString(string? format, IFormatProvider? formatProvider) =>
        Value.ToString(format, formatProvider);

    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        Value.TryFormat(destination, out charsWritten, format, provider);

    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        Value.TryFormat(utf8Destination, out bytesWritten, format, provider);
}

public readonly record struct TextPosition(int Line, int Column)
    : IComparable<TextPosition>, IMonoid<TextPosition>
{
    public static TextPosition Zero => new(0, 0);
    public static TextPosition Identity => new(0, 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TextPosition Combine(in TextPosition left, in TextPosition right) =>
        right.Line == 0
            ? new TextPosition(left.Line, left.Column + right.Column)
            : new TextPosition(left.Line + right.Line, right.Column);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CompareTo(TextPosition other)
    {
        int lineCmp = Line.CompareTo(other.Line);
        return lineCmp != 0 ? lineCmp : Column.CompareTo(other.Column);
    }

    public static bool operator <(TextPosition left, TextPosition right) => left.CompareTo(right) < 0;
    public static bool operator <=(TextPosition left, TextPosition right) => left.CompareTo(right) <= 0;
    public static bool operator >(TextPosition left, TextPosition right) => left.CompareTo(right) > 0;
    public static bool operator >=(TextPosition left, TextPosition right) => left.CompareTo(right) >= 0;

    public override string ToString() => $"{Line}:{Column}";
}

public readonly record struct Utf8Position(int Line, int ByteColumn)
    : IComparable<Utf8Position>, IMonoid<Utf8Position>
{
    public static Utf8Position Zero => new(0, 0);
    public static Utf8Position Identity => new(0, 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf8Position Combine(in Utf8Position left, in Utf8Position right) =>
        right.Line == 0
            ? new Utf8Position(left.Line, left.ByteColumn + right.ByteColumn)
            : new Utf8Position(left.Line + right.Line, right.ByteColumn);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CompareTo(Utf8Position other)
    {
        int lineCmp = Line.CompareTo(other.Line);
        return lineCmp != 0 ? lineCmp : ByteColumn.CompareTo(other.ByteColumn);
    }

    public static bool operator <(Utf8Position left, Utf8Position right) => left.CompareTo(right) < 0;
    public static bool operator <=(Utf8Position left, Utf8Position right) => left.CompareTo(right) <= 0;
    public static bool operator >(Utf8Position left, Utf8Position right) => left.CompareTo(right) > 0;
    public static bool operator >=(Utf8Position left, Utf8Position right) => left.CompareTo(right) >= 0;

    public override string ToString() => $"{Line}:{ByteColumn}";
}

/// <summary>
/// Half-open interval <c>[Start, End)</c>.
/// </summary>
public readonly record struct Interval<T>
    where T : struct, IComparable<T>
{
    public T Start { get; }
    public T End { get; }

    public Interval(T start, T end)
    {
        if (start.CompareTo(end) > 0)
            throw new ArgumentOutOfRangeException(nameof(end), "Interval Start must not exceed End.");

        Start = start;
        End = end;
    }

    public bool IsEmpty => Start.CompareTo(End) == 0;

    public static Interval<T> EmptyAt(T point) => new(point, point);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(T point) =>
        Start.CompareTo(point) <= 0 && point.CompareTo(End) < 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsInclusive(T point) =>
        Start.CompareTo(point) <= 0 && point.CompareTo(End) <= 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Overlaps(Interval<T> other) =>
        Start.CompareTo(other.End) < 0 && other.Start.CompareTo(End) < 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryIntersect(Interval<T> other, out Interval<T> intersection)
    {
        T maxStart = Start.CompareTo(other.Start) >= 0 ? Start : other.Start;
        T minEnd = End.CompareTo(other.End) <= 0 ? End : other.End;
        if (maxStart.CompareTo(minEnd) <= 0)
        {
            intersection = new Interval<T>(maxStart, minEnd);
            return true;
        }

        intersection = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Interval<T> Hull(Interval<T> other)
    {
        T minStart = Start.CompareTo(other.Start) <= 0 ? Start : other.Start;
        T maxEnd = End.CompareTo(other.End) >= 0 ? End : other.End;
        return new Interval<T>(minStart, maxEnd);
    }

    public override string ToString() => $"[{Start}..{End})";
}
