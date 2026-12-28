using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace Noqaro.Extensibility;

#if NOQARO_SHARED_INTERNAL
internal static class ContributionValidation
#else
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ContributionValidation
#endif
{
    public const int MaxShortMetadataLength = 100;
    public const int MaxSupportLength = 200;

    internal static string ValidateLocalNameOnly(string value, string paramName)
    {
        if (!IdentifierGrammar.IsValidLocalName(value))
            throw new ArgumentException($"Invalid local identifier '{value}'. Expected '<local-name>' without an owner prefix.", paramName);
        return value;
    }

    internal static string RequireLocalizationKey(string value, string paramName)
    {
        if (!LocalizationKeyGrammar.ValidateLookupKey(value, out var reason))
            throw new ArgumentException(reason, paramName);
        return value;
    }

    internal static string? ValidateOptionalLocalizationKey(string? value, string paramName) =>
        value is null ? null : RequireLocalizationKey(value, paramName);

    public static bool TryNormalizeSingleLineText(
        string? value,
        int maxLength,
        [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            return false;

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
                return false;
        }

        normalized = trimmed;
        return true;
    }

    public static bool TryNormalizeHttpsUri(
        string? value,
        [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        if (trimmed.Any(char.IsControl) ||
            !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        normalized = trimmed;
        return true;
    }

    public static bool TryNormalizeRelativeAssetPath(
        string? value,
        [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        if (trimmed.Any(char.IsControl) || trimmed.Contains(':') || trimmed[0] is '/' or '\\' || Path.IsPathRooted(trimmed))
            return false;

        var clean = trimmed.Replace('\\', '/');
        foreach (var seg in clean.Split('/'))
        {
            if (seg.Length == 0 || seg is "." or "..")
                return false;
        }

        normalized = clean;
        return true;
    }

    internal static string? ValidateOptionalSingleLineText(string? value, int maxLength, string paramName)
    {
        if (value is null)
            return null;

        if (!TryNormalizeSingleLineText(value, maxLength, out var normalized))
            throw new ArgumentException($"'{paramName}' must be non-empty single-line text up to {maxLength} characters without control characters.", paramName);

        return normalized;
    }

    internal static string? ValidateOptionalHttpsUri(string? value, string paramName)
    {
        if (value is null)
            return null;

        if (!TryNormalizeHttpsUri(value, out var normalized))
            throw new ArgumentException($"'{paramName}' must be a valid absolute 'https://' URI.", paramName);

        return normalized;
    }

    internal static string? ValidateOptionalRelativeAssetPath(string? value, string paramName)
    {
        if (value is null)
            return null;

        if (!TryNormalizeRelativeAssetPath(value, out var normalized))
            throw new ArgumentException($"'{paramName}' must be a valid package-relative path without '.' or '..' segments.", paramName);

        return normalized;
    }

    internal static string? ValidateOptionalSvgAssetPath(string? value, string paramName)
    {
        var normalized = ValidateOptionalRelativeAssetPath(value, paramName);
        if (normalized is not null && !normalized.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"'{paramName}' must reference a '.svg' vector icon file.", paramName);

        return normalized;
    }
}
