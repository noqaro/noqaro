using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Zio;

namespace Noqaro.Extensibility;

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ResourceUriJsonConverter : JsonConverter<ResourceUri>
{
    public override ResourceUri Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ResourceUri.Parse(reader.GetString() ?? throw new JsonException("ResourceUri cannot be null."));

    public override void Write(Utf8JsonWriter writer, ResourceUri value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());

    public override ResourceUri ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ResourceUri.Parse(reader.GetString() ?? throw new JsonException("ResourceUri property name cannot be null."));

    public override void WriteAsPropertyName(Utf8JsonWriter writer, ResourceUri value, JsonSerializerOptions options) =>
        writer.WritePropertyName(value.ToString());
}

[JsonConverter(typeof(ResourceUriJsonConverter))]
public readonly record struct ResourceUri : IParsable<ResourceUri>
{
    public ResourceUri(ResourceScheme scheme, UPath path)
    {
        if (!scheme.IsInitialized)
            throw new ArgumentException("ResourceScheme must be initialized.", nameof(scheme));
        if (path.IsNull || !path.IsAbsolute)
            throw new ArgumentException($"ResourceUri path must be a non-null absolute UPath, got '{path}'.", nameof(path));

        Scheme = scheme;
        Path = path;
    }

    public ResourceScheme Scheme { get; }

    public UPath Path { get; }

    public bool IsInitialized => Scheme.IsInitialized && !Path.IsNull && Path.IsAbsolute;

    public static ResourceUri File(UPath path) => new(ResourceScheme.File, path);

    public static ResourceUri FromLocalPath(string localPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        string full = System.IO.Path.GetFullPath(localPath);

        if (OperatingSystem.IsWindows() && full.Length >= 3 && char.IsAsciiLetter(full[0]) && full[1] == ':')
        {
            char drive = char.ToLowerInvariant(full[0]);
            string rest = full[2..].Replace('\\', '/');
            return File(rest.Length == 0 || rest[0] == '/' ? $"/mnt/{drive}{rest}" : $"/mnt/{drive}/{rest}");
        }

        string normalized = full.Replace('\\', '/');
        return File(normalized.StartsWith('/') ? normalized : "/" + normalized);
    }

    public bool TryToLocalPath([NotNullWhen(true)] out string? localPath)
    {
        if (!IsInitialized || Scheme != ResourceScheme.File)
        {
            localPath = null;
            return false;
        }

        string raw = Path.FullName;
        if (OperatingSystem.IsWindows())
        {
            if (raw.StartsWith("/mnt/", StringComparison.OrdinalIgnoreCase) &&
                raw.Length >= 6 &&
                char.IsAsciiLetter(raw[5]) &&
                (raw.Length == 6 || raw[6] == '/'))
            {
                char drive = char.ToUpperInvariant(raw[5]);
                string rest = raw.Length == 6 ? "\\" : raw[6..].Replace('/', '\\');
                localPath = System.IO.Path.GetFullPath($"{drive}:{rest}");
                return true;
            }

            if (raw.Length >= 3 && raw[0] == '/' && char.IsAsciiLetter(raw[1]) && raw[2] == ':')
            {
                localPath = System.IO.Path.GetFullPath(raw[1..].Replace('/', '\\'));
                return true;
            }
        }

        localPath = System.IO.Path.GetFullPath(raw);
        return true;
    }

    public static ResourceUri Untitled(UPath path) =>
        new(ResourceScheme.Untitled, path.IsNull ? UPath.Root : (path.IsAbsolute ? path : UPath.Root / path));

    public static IEqualityComparer<ResourceUri> CreateComparer(Func<ResourceScheme, bool> isCaseSensitive)
    {
        ArgumentNullException.ThrowIfNull(isCaseSensitive);
        return new SchemeAwareComparer(isCaseSensitive);
    }

    public static ResourceUri Parse(string s, IFormatProvider? provider = null) =>
        TryParse(s, provider, out var result)
            ? result
            : throw new FormatException($"Expected a resource URI in 'scheme:/path' format, but got '{s}'.");

    public static bool TryParse([NotNullWhen(true)] string? s, out ResourceUri result) =>
        TryParse(s, null, out result);

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out ResourceUri result)
    {
        result = default;
        if (string.IsNullOrEmpty(s))
            return false;

        var separator = s.IndexOf(':');
        if (separator <= 0)
            return false;

        if (!ResourceScheme.TryParse(s[..separator], out var scheme))
            return false;

        if (!UPath.TryParse(s[(separator + 1)..], out var path) || path.IsNull || !path.IsAbsolute)
            return false;

        result = new ResourceUri(scheme, path);
        return true;
    }

    public override string ToString() => IsInitialized ? $"{Scheme}:{Path.FullName}" : string.Empty;

    private sealed class SchemeAwareComparer(Func<ResourceScheme, bool> isCaseSensitive) : IEqualityComparer<ResourceUri>
    {
        public bool Equals(ResourceUri left, ResourceUri right) =>
            left.Scheme.Equals(right.Scheme) &&
            Comparer(left.Scheme).Equals(left.Path.FullName, right.Path.FullName);

        public int GetHashCode(ResourceUri resource) =>
            HashCode.Combine(resource.Scheme, Comparer(resource.Scheme).GetHashCode(resource.Path.FullName));

        private StringComparer Comparer(ResourceScheme scheme) =>
            !scheme.IsInitialized || isCaseSensitive(scheme)
                ? StringComparer.Ordinal
                : StringComparer.OrdinalIgnoreCase;
    }
}
