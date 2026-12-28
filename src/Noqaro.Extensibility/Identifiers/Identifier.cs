using System.Buffers;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Noqaro.Extensibility;

[EditorBrowsable(EditorBrowsableState.Never)]
public interface IIdentifier<TSelf> :
    ISpanParsable<TSelf>,
    IUtf8SpanParsable<TSelf>,
    ISpanFormattable,
    IUtf8SpanFormattable,
    IComparable<TSelf>,
    IEquatable<TSelf>
    where TSelf : struct, IIdentifier<TSelf>
{
    bool IsInitialized { get; }
}

[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class IdentifierJsonConverter<T> : JsonConverter<T>
    where T : struct, IIdentifier<T>
{
    private const int StackBufferBytes = 256;

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"Expected JSON string for {typeof(T).Name}.");

        return ReadUtf8(ref reader);
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        Span<byte> utf8 = stackalloc byte[StackBufferBytes];
        if (value.TryFormat(utf8, out int written, default, provider: null))
        {
            writer.WriteStringValue(utf8[..written]);
            return;
        }

        writer.WriteStringValue(value.ToString());
    }

    public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ReadUtf8(ref reader);

    public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        Span<byte> utf8 = stackalloc byte[StackBufferBytes];
        if (value.TryFormat(utf8, out int written, default, provider: null))
        {
            writer.WritePropertyName(utf8[..written]);
            return;
        }

        writer.WritePropertyName(value.ToString()!);
    }

    private static T ReadUtf8(ref Utf8JsonReader reader)
    {
        if (!reader.HasValueSequence && !reader.ValueIsEscaped)
        {
            ReadOnlySpan<byte> raw = reader.ValueSpan;
            return T.TryParse(raw, provider: null, out T direct)
                ? direct
                : throw new JsonException($"Invalid {typeof(T).Name} '{Encoding.UTF8.GetString(raw)}'.");
        }

        int maxBytes = reader.HasValueSequence ? checked((int)reader.ValueSequence.Length) : reader.ValueSpan.Length;
        byte[]? rented = null;
        Span<byte> buffer = maxBytes <= StackBufferBytes
            ? stackalloc byte[StackBufferBytes]
            : (rented = ArrayPool<byte>.Shared.Rent(maxBytes));

        try
        {
            int written = reader.CopyString(buffer);
            ReadOnlySpan<byte> unescaped = buffer[..written];
            return T.TryParse(unescaped, provider: null, out T parsed)
                ? parsed
                : throw new JsonException($"Invalid {typeof(T).Name} '{Encoding.UTF8.GetString(unescaped)}'.");
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
