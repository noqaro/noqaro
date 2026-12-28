using System.Text.Json;
using System.Text.Json.Serialization;

namespace Noqaro.Extensibility;

/// <summary>Validated Fluent message identifier (<c>lowercase-kebab-case</c>).</summary>
public sealed record LocalizationKey
{
    public LocalizationKey(string value)
    {
        ContributionValidation.RequireLocalizationKey(value, nameof(value));
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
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
