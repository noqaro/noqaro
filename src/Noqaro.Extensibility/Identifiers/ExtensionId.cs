using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json.Serialization;

namespace Noqaro.Extensibility;

[JsonConverter(typeof(ExtensionIdJsonConverter))]
public readonly record struct ExtensionId : IIdentifier<ExtensionId>
{
    private readonly string? _value;

    public ExtensionId(string value)
    {
        IdentifierError error = IdentifierGrammar.ValidateExtensionId(value);
        if (error != IdentifierError.None)
        {
            throw new ArgumentException(
                $"Invalid extension identifier '{value}': {IdentifierGrammar.Describe(error)}.",
                nameof(value));
        }

        _value = value;
    }

    private ExtensionId(string value, bool trusted) => _value = value;

    public bool IsInitialized => _value is { Length: > 0 };
    public string Value => _value ?? throw new InvalidOperationException("ExtensionId is uninitialized.");
    public bool IsReserved => IsInitialized && IdentifierGrammar.IsReservedOwner(_value!);

    public static ExtensionId Parse(string s, IFormatProvider? provider = null) => new(s);

    public static ExtensionId Parse(ReadOnlySpan<char> s, IFormatProvider? provider = null)
    {
        IdentifierError error = IdentifierGrammar.ValidateExtensionId(s);
        if (error != IdentifierError.None)
            throw new ArgumentException($"Invalid extension identifier '{s}': {IdentifierGrammar.Describe(error)}.", nameof(s));

        return new ExtensionId(s.ToString(), trusted: true);
    }

    public static ExtensionId Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider = null) =>
        TryParse(utf8Text, provider, out var result)
            ? result
            : throw new FormatException($"Invalid UTF-8 extension identifier '{Encoding.UTF8.GetString(utf8Text)}'.");

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out ExtensionId result)
    {
        if (IdentifierGrammar.IsValidExtensionId(s))
        {
            result = new ExtensionId(s!, trusted: true);
            return true;
        }

        result = default;
        return false;
    }

    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out ExtensionId result)
    {
        if (IdentifierGrammar.ValidateExtensionId(s) == IdentifierError.None)
        {
            result = new ExtensionId(s.ToString(), trusted: true);
            return true;
        }

        result = default;
        return false;
    }

    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out ExtensionId result)
    {
        if (IdentifierGrammar.ValidateExtensionId(utf8Text) == IdentifierError.None)
        {
            result = new ExtensionId(Encoding.ASCII.GetString(utf8Text), trusted: true);
            return true;
        }

        result = default;
        return false;
    }

    internal static ExtensionId FromValidated(string value) => new(value, trusted: true);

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
    public int CompareTo(ExtensionId other) => string.CompareOrdinal(_value, other._value);
    public override string ToString() => _value ?? string.Empty;
}

internal sealed class ExtensionIdJsonConverter : IdentifierJsonConverter<ExtensionId>;
