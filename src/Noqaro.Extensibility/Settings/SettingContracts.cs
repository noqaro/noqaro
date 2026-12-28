using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using R3;

namespace Noqaro.Extensibility;

public abstract class SettingDefinition
{
    private protected SettingDefinition(SettingId id)
    {
        if (!id.IsInitialized)
            throw new ArgumentException("The setting identifier must be initialized.", nameof(id));
        Id = id;
    }

    public SettingId Id { get; }

    internal static SettingId Qualify(ExtensionId owner, string localName)
    {
        if (!IdentifierGrammar.IsValidLocalName(localName))
            throw new ArgumentException($"Invalid setting local name '{localName}'.", nameof(localName));
        return new SettingId(IdentifierGrammar.Qualify(owner.Value, localName));
    }

    /// <exclude />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public abstract object UntypedDefaultValue { get; }

    /// <exclude />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public abstract object? ReadJson(JsonElement value, JsonSerializerOptions options);

    /// <exclude />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public abstract JsonElement WriteJson(object value, JsonSerializerOptions options);
}

public sealed class Setting<T> : SettingDefinition
    where T : notnull
{
    public Setting(ExtensionId owner, string localName, T defaultValue)
        : base(Qualify(owner, localName))
    {
        DefaultValue = defaultValue;
    }

    public Setting(SettingId id, T defaultValue)
        : base(id)
    {
        DefaultValue = defaultValue;
    }

    public T DefaultValue { get; }

    public JsonTypeInfo<T>? JsonTypeInfo { get; init; }

    /// <exclude />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public override object UntypedDefaultValue => DefaultValue;

    /// <exclude />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public override object? ReadJson(JsonElement value, JsonSerializerOptions options)
    {
        if (JsonTypeInfo is { } contract)
            return value.Deserialize(contract);

        if (typeof(T).IsEnum)
            return ReadEnumJson(value);

        return value.Deserialize<T>(options);
    }

    /// <exclude />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public override JsonElement WriteJson(object value, JsonSerializerOptions options)
    {
        if (JsonTypeInfo is { } contract)
            return JsonSerializer.SerializeToElement((T)value, contract);

        if (typeof(T).IsEnum)
            return WriteEnumJson((T)value);

        return JsonSerializer.SerializeToElement((T)value, options);
    }

    private static object ReadEnumJson(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();
            if (!string.IsNullOrWhiteSpace(text) && Enum.TryParse(typeof(T), text, ignoreCase: true, out var parsed))
                return parsed;

            throw new JsonException($"Invalid enum value '{text}' for '{typeof(T).Name}'.");
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var numeric))
            return Enum.ToObject(typeof(T), numeric);

        throw new JsonException($"Unexpected JSON token '{value.ValueKind}' for enum '{typeof(T).Name}'.");
    }

    private static JsonElement WriteEnumJson(T value)
    {
        var formatted = value.ToString();
        if (!string.IsNullOrEmpty(formatted) &&
            formatted[0] is not ('-' or (>= '0' and <= '9')))
        {
            return JsonSerializer.SerializeToElement(formatted);
        }

        return JsonSerializer.SerializeToElement(Convert.ToInt64(value, CultureInfo.InvariantCulture));
    }
}

public interface ISettings
{
    /// <summary>Returns <see cref="Setting{T}.DefaultValue"/> when unset.</summary>
    T Get<T>(Setting<T> setting) where T : notnull;

    Task SetAsync<T>(Setting<T> setting, T value, CancellationToken cancellationToken = default) where T : notnull;
    Task ResetAsync<T>(Setting<T> setting, CancellationToken cancellationToken = default) where T : notnull;

    ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull;
}
