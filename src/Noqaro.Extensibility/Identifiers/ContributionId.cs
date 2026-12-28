using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json.Serialization;

namespace Noqaro.Extensibility;

[EditorBrowsable(EditorBrowsableState.Never)]
[JsonConverter(typeof(ContributionIdJsonConverter))]
public readonly record struct ContributionId : IIdentifier<ContributionId>
{
    private readonly string? _value;
    private readonly ushort _slash;

    public ContributionId(string value) : this(value, "qualified") { }

    public ContributionId(ExtensionId owner, string localName) : this(owner, localName, "qualified") { }

    public ContributionId(string value, string kindNoun)
    {
        IdentifierError error = IdentifierGrammar.TryFindSlash(value, out int slash);
        if (error != IdentifierError.None)
        {
            throw new ArgumentException(
                $"Invalid {kindNoun} identifier '{value}': {IdentifierGrammar.Describe(error)}.",
                nameof(value));
        }

        _value = value;
        _slash = (ushort)slash;
    }

    public ContributionId(ExtensionId owner, string localName, string kindNoun)
    {
        if (!owner.IsInitialized)
            throw new ArgumentException("The owner must be an initialized ExtensionId.", nameof(owner));

        IdentifierError error = IdentifierGrammar.ValidateLocalName(localName);
        if (error != IdentifierError.None)
        {
            throw new ArgumentException(
                $"Invalid {kindNoun} local name '{localName}': {IdentifierGrammar.Describe(error)}.",
                nameof(localName));
        }

        _value = string.Concat(owner.Value, "/", localName);
        _slash = (ushort)owner.Value.Length;
    }

    private ContributionId(string value, int slash)
    {
        _value = value;
        _slash = (ushort)slash;
    }

    public bool IsInitialized => _value is { Length: > 0 };
    public string Value => _value ?? throw new InvalidOperationException("ContributionId is uninitialized.");
    public ExtensionId Owner => ExtensionId.FromValidated(Value[.._slash]);
    public string LocalName => Value[(_slash + 1)..];

    public static ContributionId Parse(string s, IFormatProvider? provider = null) => new(s);

    public static ContributionId Parse(ReadOnlySpan<char> s, IFormatProvider? provider = null) =>
        TryParse(s, out var result, out var error)
            ? result
            : throw new ArgumentException($"Invalid qualified identifier '{s}': {IdentifierGrammar.Describe(error)}.", nameof(s));

    public static ContributionId Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider = null) =>
        TryParse(utf8Text, provider, out var result)
            ? result
            : throw new FormatException($"Invalid UTF-8 qualified identifier '{Encoding.UTF8.GetString(utf8Text)}'.");

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out ContributionId result) =>
        TryParse(s, out result, out _);

    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out ContributionId result) =>
        TryParse(s, out result, out _);

    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out ContributionId result)
    {
        if (IdentifierGrammar.TryFindSlashUtf8(utf8Text, out int slash) == IdentifierError.None)
        {
            result = new ContributionId(Encoding.ASCII.GetString(utf8Text), slash);
            return true;
        }

        result = default;
        return false;
    }

    public static bool TryParse([NotNullWhen(true)] string? s, out ContributionId result, out IdentifierError error)
    {
        error = IdentifierGrammar.TryFindSlash(s, out int slash);
        if (error == IdentifierError.None)
        {
            result = new ContributionId(s!, slash);
            return true;
        }

        result = default;
        return false;
    }

    public static bool TryParse(ReadOnlySpan<char> s, out ContributionId result, out IdentifierError error)
    {
        error = IdentifierGrammar.TryFindSlash(s, out int slash);
        if (error == IdentifierError.None)
        {
            result = new ContributionId(s.ToString(), slash);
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
    public int CompareTo(ContributionId other) => string.CompareOrdinal(_value, other._value);
    public override string ToString() => _value ?? string.Empty;
}

internal sealed class ContributionIdJsonConverter : IdentifierJsonConverter<ContributionId>;
