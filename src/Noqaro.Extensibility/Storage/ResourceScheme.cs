using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json.Serialization;

namespace Noqaro.Extensibility;

internal sealed class ResourceSchemeJsonConverter : IdentifierJsonConverter<ResourceScheme>;

[JsonConverter(typeof(ResourceSchemeJsonConverter))]
public readonly record struct ResourceScheme : IIdentifier<ResourceScheme>
{
    public const int MaxLength = 64;

    private static readonly SearchValues<char> TailChars =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+-.");
    private static readonly SearchValues<byte> TailBytes =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+-."u8);

    private readonly string? _value;

    public ResourceScheme(string value)
    {
        if (value is null || !TryNormalize(value.AsSpan(), out var normalized))
            throw new ArgumentException($"Invalid resource scheme '{value}'.", nameof(value));

        _value = normalized;
    }

    private ResourceScheme(string normalized, bool trusted) => _value = normalized;

    public static ResourceScheme File { get; } = new("file", trusted: true);
    public static ResourceScheme Untitled { get; } = new("untitled", trusted: true);

    public bool IsInitialized => _value is { Length: > 0 };
    public string Value => _value ?? throw new InvalidOperationException("ResourceScheme is uninitialized.");
    public bool IsReserved => _value is "file" or "untitled";

    public static bool IsValid([NotNullWhen(true)] string? value) =>
        value is not null && IsValid(value.AsSpan());

    public static bool IsValid(ReadOnlySpan<char> value) =>
        !value.IsEmpty &&
        value.Length <= MaxLength &&
        char.IsAsciiLetter(value[0]) &&
        value[1..].IndexOfAnyExcept(TailChars) < 0;

    public static ResourceScheme Parse(string s, IFormatProvider? provider = null) => new(s);

    public static ResourceScheme Parse(ReadOnlySpan<char> s, IFormatProvider? provider = null) =>
        TryParse(s, provider, out var result)
            ? result
            : throw new ArgumentException($"Invalid resource scheme '{s}'.", nameof(s));

    public static ResourceScheme Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider = null) =>
        TryParse(utf8Text, provider, out var result)
            ? result
            : throw new FormatException($"Invalid UTF-8 resource scheme '{Encoding.UTF8.GetString(utf8Text)}'.");

    public static bool TryParse([NotNullWhen(true)] string? s, out ResourceScheme result) =>
        TryParse(s, null, out result);

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out ResourceScheme result)
    {
        if (s is not null && TryNormalize(s.AsSpan(), out var normalized))
        {
            result = new ResourceScheme(normalized, trusted: true);
            return true;
        }

        result = default;
        return false;
    }

    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out ResourceScheme result)
    {
        if (TryNormalize(s, out var normalized))
        {
            result = new ResourceScheme(normalized, trusted: true);
            return true;
        }

        result = default;
        return false;
    }

    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out ResourceScheme result)
    {
        if (!utf8Text.IsEmpty &&
            utf8Text.Length <= MaxLength &&
            char.IsAsciiLetter((char)utf8Text[0]) &&
            utf8Text[1..].IndexOfAnyExcept(TailBytes) < 0)
        {
            string normalized = string.Create(utf8Text.Length, utf8Text, static (dst, src) =>
            {
                for (int i = 0; i < src.Length; i++)
                {
                    byte b = src[i];
                    dst[i] = (char)(b is >= (byte)'A' and <= (byte)'Z' ? b + 32 : b);
                }
            });
            result = new ResourceScheme(normalized, trusted: true);
            return true;
        }

        result = default;
        return false;
    }

    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        ReadOnlySpan<char> src = (_value ?? string.Empty).AsSpan();
        if (!src.TryCopyTo(destination))
        {
            charsWritten = 0;
            return false;
        }

        charsWritten = src.Length;
        return true;
    }

    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        ReadOnlySpan<char> src = (_value ?? string.Empty).AsSpan();
        if (utf8Destination.Length < src.Length)
        {
            bytesWritten = 0;
            return false;
        }

        bytesWritten = Encoding.ASCII.GetBytes(src, utf8Destination);
        return true;
    }

    public string ToString(string? format, IFormatProvider? formatProvider) => ToString();
    public int CompareTo(ResourceScheme other) => string.CompareOrdinal(_value, other._value);
    public override string ToString() => _value ?? string.Empty;

    private static bool TryNormalize(ReadOnlySpan<char> value, [NotNullWhen(true)] out string? normalized)
    {
        if (!IsValid(value))
        {
            normalized = null;
            return false;
        }

        normalized = value switch
        {
            "file" => "file",
            "untitled" => "untitled",
            _ => string.Create(value.Length, value, static (dst, src) =>
            {
                for (int i = 0; i < src.Length; i++)
                {
                    char c = src[i];
                    dst[i] = c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
                }
            })
        };
        return true;
    }
}
