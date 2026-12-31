using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Noqaro.Extensibility;

internal sealed class LocalizationKeyJsonConverter : JsonConverter<LocalizationKey>
{
    public override LocalizationKey Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.GetString();
        return LocalizationKey.TryCreate(raw, out var key)
            ? key
            : throw new JsonException($"Invalid localization key '{raw}'.");
    }

    public override void Write(Utf8JsonWriter writer, LocalizationKey value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

/// <summary>Validated Fluent message identifier (<c>lowercase-kebab-case</c>).</summary>
[JsonConverter(typeof(LocalizationKeyJsonConverter))]
public readonly record struct LocalizationKey : IComparable<LocalizationKey>
{
    private readonly string? _value;

    public LocalizationKey(string value)
    {
        ContributionValidation.RequireLocalizationKey(value, nameof(value));
        _value = value;
    }

    private LocalizationKey(string value, bool trusted) => _value = value;

    public bool IsInitialized => _value is { Length: > 0 };
    public string Value => _value ?? throw new InvalidOperationException("LocalizationKey is uninitialized.");

    public static bool TryCreate([NotNullWhen(true)] string? value, out LocalizationKey key)
    {
        if (LocalizationKeyGrammar.IsValidLookupKey(value))
        {
            key = new LocalizationKey(value!, trusted: true);
            return true;
        }

        key = default;
        return false;
    }

    public int CompareTo(LocalizationKey other) => string.CompareOrdinal(_value, other._value);

    public override string ToString() => _value ?? string.Empty;
}

/// <summary>
/// UI display text: either a <see cref="LocalizationKey"/> (re-translated when the active locale changes)
/// or a literal runtime <see cref="string"/>.
/// </summary>
public union LocalizedText(LocalizationKey, string) : IEquatable<LocalizedText>
{
    public bool IsEmpty => this switch
    {
        LocalizationKey key => !key.IsInitialized,
        string s => string.IsNullOrWhiteSpace(s),
        null => true
    };

    public bool Equals(LocalizedText other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is LocalizedText other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(LocalizedText left, LocalizedText right) => left.Equals(right);
    public static bool operator !=(LocalizedText left, LocalizedText right) => !left.Equals(right);
}

internal sealed class LocalePreferenceJsonConverter : JsonConverter<LocalePreference>
{
    public override LocalePreference Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.GetString();
        return string.IsNullOrWhiteSpace(raw) ? LocalePreference.System : new LocalePreference(raw);
    }

    public override void Write(Utf8JsonWriter writer, LocalePreference value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}

[JsonConverter(typeof(LocalePreferenceJsonConverter))]
public readonly record struct LocalePreference
{
    public const string SystemValue = "system";
    public static LocalePreference System { get; } = new(SystemValue);

    private readonly string? _value;

    public LocalePreference(string? value)
    {
        _value = string.IsNullOrWhiteSpace(value) ? SystemValue : value.Trim();
    }

    public string Value => string.IsNullOrEmpty(_value) ? SystemValue : _value;
    public bool IsSystem => string.Equals(Value, SystemValue, StringComparison.OrdinalIgnoreCase);

    public bool Equals(LocalePreference other) =>
        string.Equals(Value, other.Value, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() =>
        StringComparer.OrdinalIgnoreCase.GetHashCode(Value);

    public override string ToString() => Value;
}
