using System.Text.Json;
using System.Text.Json.Serialization;

namespace Noqaro.Extensibility;

public readonly record struct NoIcon;

public sealed record SvgIcon
{
    public string Svg { get; }

    public string? DarkSvg { get; }

    public SvgIcon(string svg, string? darkSvg = null)
    {
        if (!SvgMarkupValidator.TryValidate(svg, out var error))
            throw new ArgumentException(error, nameof(svg));

        string? normalizedDark = null;
        if (darkSvg is not null)
        {
            if (!SvgMarkupValidator.TryValidate(darkSvg, out var darkError))
                throw new ArgumentException(darkError, nameof(darkSvg));
            normalizedDark = darkSvg.Trim();
        }

        Svg = svg.Trim();
        DarkSvg = normalizedDark;
    }
}

[JsonConverter(typeof(IconSourceJsonConverter))]
public union IconSource(NoIcon, IntellijIcon, SvgIcon) : IEquatable<IconSource>
{
    public bool Equals(IconSource other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is IconSource other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(IconSource left, IconSource right) => left.Equals(right);
    public static bool operator !=(IconSource left, IconSource right) => !left.Equals(right);
}

public static class IconSourceExtensions
{
    extension(IconSource)
    {
        public static IconSource None => default;
    }

    extension(IconSource source)
    {
        public bool IsNone => source.Value is null or NoIcon || (source.Value is IntellijIcon ij && ij == 0);

        public bool IsSpecified => !source.IsNone;

        public IconSource Or(IconSource fallback) => source.IsSpecified ? source : fallback;

        public string ToDisplayString() => source switch
        {
            IntellijIcon ij when ij != 0 => $"intellij:{ij}",
            SvgIcon svg => svg.DarkSvg is null
                ? $"svg ({svg.Svg.Length} chars)"
                : $"svg ({svg.Svg.Length} chars, dark: {svg.DarkSvg.Length} chars)",
            NoIcon or IntellijIcon or null => string.Empty
        };
    }
}

internal sealed class IconSourceJsonConverter : JsonConverter<IconSource>
{
    public override IconSource Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return IconSource.None;

            case JsonTokenType.String:
                var name = reader.GetString();
                if (string.IsNullOrWhiteSpace(name))
                    return IconSource.None;
                if (Enum.TryParse<IntellijIcon>(name, ignoreCase: false, out var icon) && Enum.IsDefined(icon))
                    return icon;
                throw new JsonException($"Unknown IntellijIcon '{name}'.");

            case JsonTokenType.StartObject:
                string? svg = null;
                string? darkSvg = null;
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndObject)
                        break;
                    if (reader.TokenType != JsonTokenType.PropertyName)
                        throw new JsonException("Expected property name in SvgIcon object.");

                    var prop = reader.GetString();
                    reader.Read();
                    if (string.Equals(prop, "Svg", StringComparison.OrdinalIgnoreCase))
                        svg = reader.GetString();
                    else if (string.Equals(prop, "DarkSvg", StringComparison.OrdinalIgnoreCase))
                        darkSvg = reader.GetString();
                    else
                        reader.Skip();
                }

                if (string.IsNullOrWhiteSpace(svg))
                    throw new JsonException("SvgIcon object must contain a non-empty 'svg' string.");
                if (!SvgMarkupValidator.TryValidate(svg, out var err))
                    throw new JsonException(err);
                if (darkSvg is not null && !SvgMarkupValidator.TryValidate(darkSvg, out var darkErr))
                    throw new JsonException(darkErr);

                return new SvgIcon(svg, darkSvg);

            default:
                throw new JsonException($"Unexpected JSON token '{reader.TokenType}' when reading IconSource.");
        }
    }

    public override void Write(Utf8JsonWriter writer, IconSource value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case IntellijIcon ij when ij != 0:
                writer.WriteStringValue(ij.ToString());
                break;

            case SvgIcon svg:
                writer.WriteStartObject();
                writer.WriteString("svg", svg.Svg);
                if (svg.DarkSvg is not null)
                    writer.WriteString("darkSvg", svg.DarkSvg);
                writer.WriteEndObject();
                break;

            case NoIcon or IntellijIcon or null:
                writer.WriteNullValue();
                break;
        }
    }
}
