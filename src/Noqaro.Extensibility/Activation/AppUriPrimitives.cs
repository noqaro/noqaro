using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Noqaro.Extensibility;

[JsonConverter(typeof(UriRouteTokenJsonConverter))]
public readonly record struct UriRouteToken : ISpanParsable<UriRouteToken>
{
    public const int MinLength = 16;
    public const int MaxLength = 256;

    private static readonly SearchValues<char> UrlSafeBase64Chars =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_");

    private readonly string? _value;

    public UriRouteToken(string value)
    {
        if (!IsValidFormat(value))
            throw new ArgumentException("Invalid ephemeral URI routing token format.", nameof(value));

        _value = value;
    }

    private UriRouteToken(string value, bool trusted) => _value = value;

    public bool IsInitialized => _value is { Length: > 0 };

    public string Reveal() => _value ?? throw new InvalidOperationException("UriRouteToken is uninitialized.");

    public static UriRouteToken Parse(string s, IFormatProvider? provider = null) => new(s);

    public static UriRouteToken Parse(ReadOnlySpan<char> s, IFormatProvider? provider = null) =>
        TryParse(s, provider, out var token)
            ? token
            : throw new FormatException("Invalid ephemeral URI routing token format.");

    public static bool TryParse([NotNullWhen(true)] string? candidate, out UriRouteToken token) =>
        TryParse(candidate, provider: null, out token);

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out UriRouteToken result)
    {
        if (IsValidFormat(s))
        {
            result = new UriRouteToken(s, trusted: true);
            return true;
        }

        result = default;
        return false;
    }

    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out UriRouteToken result)
    {
        if (IsValidFormat(s))
        {
            result = new UriRouteToken(s.ToString(), trusted: true);
            return true;
        }

        result = default;
        return false;
    }

    public static bool IsValidFormat([NotNullWhen(true)] string? candidate) =>
        candidate is not null && IsValidFormat(candidate.AsSpan());

    public static bool IsValidFormat(ReadOnlySpan<char> candidate) =>
        candidate.Length is >= MinLength and <= MaxLength &&
        candidate.IndexOfAnyExcept(UrlSafeBase64Chars) < 0;

    public override string ToString() => IsInitialized ? "[redacted-uri-token]" : string.Empty;
}

internal sealed class UriRouteTokenJsonConverter : JsonConverter<UriRouteToken>
{
    public override UriRouteToken Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.GetString();
        return UriRouteToken.TryParse(raw, out var token)
            ? token
            : throw new JsonException("Invalid UriRouteToken value.");
    }

    public override void Write(Utf8JsonWriter writer, UriRouteToken value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.IsInitialized ? value.Reveal() : string.Empty);
}

public sealed record UriCallbackOptions
{
    public string? RelativePath { get; init; }
    public TimeSpan? TimeToLive { get; init; }
    public bool SingleUse { get; init; } = true;
}

public sealed record UriCallbackRegistration(
    Uri CallbackUri,
    UriRouteToken Token,
    DateTimeOffset ExpiresAt,
    bool SingleUse,
    Action? RevokeCallback = null) : IDisposable
{
    private Action? _revoke = RevokeCallback;

    public void Dispose() => Interlocked.Exchange(ref _revoke, null)?.Invoke();
}

public sealed record UriCallbackContext(
    string RelativePath,
    string Query,
    string Fragment,
    UriRouteToken Token);
