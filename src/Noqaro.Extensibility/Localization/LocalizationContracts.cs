using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using R3;
using Zio;

namespace Noqaro.Extensibility;

public readonly struct FluentArg
{
    /// <exclude />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public enum ArgKind : byte
    {
        None = 0,
        String = 1,
        Int64 = 2,
        Double = 3,
        DateTimeOffset = 4
    }

    private readonly ArgKind _kind;
    private readonly short _offsetMinutes;
    private readonly long _int64;
    private readonly double _float64;
    private readonly string? _text;

    private FluentArg(string value)
    {
        _kind = ArgKind.String;
        _text = value;
    }

    private FluentArg(long value)
    {
        _kind = ArgKind.Int64;
        _int64 = value;
    }

    private FluentArg(double value)
    {
        _kind = ArgKind.Double;
        _float64 = value;
    }

    private FluentArg(DateTimeOffset value)
    {
        _kind = ArgKind.DateTimeOffset;
        _int64 = value.UtcTicks;
        _offsetMinutes = (short)value.Offset.TotalMinutes;
    }

    /// <exclude />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ArgKind Kind => _kind;

    /// <exclude />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public string? TextValue => _text;

    /// <exclude />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public long Int64Value => _int64;

    /// <exclude />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public double DoubleValue => _float64;

    /// <exclude />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public DateTimeOffset DateTimeOffsetValue =>
        new DateTimeOffset(_int64, TimeSpan.Zero).ToOffset(TimeSpan.FromMinutes(_offsetMinutes));

    public static implicit operator FluentArg(string value) => new(value);
    public static implicit operator FluentArg(ReadOnlySpan<char> value) => new(value.ToString());
    public static implicit operator FluentArg(int value) => new(value);
    public static implicit operator FluentArg(long value) => new(value);
    public static implicit operator FluentArg(double value) => new(value);
    public static implicit operator FluentArg(decimal value) => new((double)value);
    public static implicit operator FluentArg(DateTime value)
    {
        if (value.Kind == DateTimeKind.Utc)
            return new(new DateTimeOffset(value, TimeSpan.Zero));

        var offset = TimeZoneInfo.Local.GetUtcOffset(value);
        var utcTicks = value.Ticks - offset.Ticks;
        return utcTicks < DateTimeOffset.MinValue.Ticks || utcTicks > DateTimeOffset.MaxValue.Ticks
            ? new(new DateTimeOffset(value.Ticks, TimeSpan.Zero))
            : new(new DateTimeOffset(value, offset));
    }
    public static implicit operator FluentArg(DateTimeOffset value) => new(value);
    public static implicit operator FluentArg(ResourceUri value) => new(value.ToString());
    public static implicit operator FluentArg(UPath value) => new(value.FullName);
}

public interface ILocalization
{
    /// <summary>
    /// Active specific <see cref="CultureInfo"/> for the current UI language, suitable for formatting dates, times, and numbers.
    /// </summary>
    ReadOnlyReactiveProperty<CultureInfo> Culture { get; }

    /// <summary>Returns <see cref="LocalizationKey.Value"/> if not found.</summary>
    string this[LocalizationKey key] { get; }

    string Format(LocalizationKey key, params ReadOnlySpan<(string Name, FluentArg Value)> args);

    bool TryFormat(
        LocalizationKey key,
        ReadOnlySpan<(string Name, FluentArg Value)> args,
        [NotNullWhen(true)] out string? result);
}
