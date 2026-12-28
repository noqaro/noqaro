using System.Buffers;

using Noqaro.Extensibility;

namespace Noqaro.Workbench.Primitives;

public sealed record ProductIdentity
{
    private static readonly SearchValues<char> SlugChars =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-");
    private static readonly SearchValues<char> SchemeChars =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789+-.");
    private static readonly SearchValues<char> ExtensionChars =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-_.");

    /// <summary>
    /// Creates a validated product identity. Optional path and environment properties derive from
    /// <paramref name="Slug"/> and <paramref name="DisplayName"/> when omitted.
    /// </summary>
    public ProductIdentity(
        string Slug,
        string DisplayName,
        string UriScheme,
        string WorkspaceFileExtension,
        string CopyrightNotice,
        string LicenseIdentifier,
        string? ExecutableBaseName = null,
        string? AppDataDirectoryName = null,
        string? HomeEnvironmentVariable = null)
    {
        this.Slug = ValidateSlug(Slug);
        this.DisplayName = ValidateNonEmpty(DisplayName, nameof(DisplayName));
        this.UriScheme = ValidateUriScheme(UriScheme);
        this.WorkspaceFileExtension = ValidateFileExtension(WorkspaceFileExtension, nameof(WorkspaceFileExtension));
        this.CopyrightNotice = ValidateNonEmpty(CopyrightNotice, nameof(CopyrightNotice));
        this.LicenseIdentifier = ValidateNonEmpty(LicenseIdentifier, nameof(LicenseIdentifier));

        this.ExecutableBaseName = string.IsNullOrWhiteSpace(ExecutableBaseName)
            ? this.DisplayName
            : ExecutableBaseName.Trim();
        this.AppDataDirectoryName = string.IsNullOrWhiteSpace(AppDataDirectoryName)
            ? this.DisplayName
            : AppDataDirectoryName.Trim();
        this.HomeEnvironmentVariable = string.IsNullOrWhiteSpace(HomeEnvironmentVariable)
            ? $"{this.Slug.ToUpperInvariant().Replace('-', '_')}_HOME"
            : HomeEnvironmentVariable.Trim();
    }

    /// <summary>Lowercase ASCII letters, digits, and hyphens.</summary>
    public string Slug { get; }
    public string DisplayName { get; }

    /// <summary>Deep-link URI scheme (for example, <c>myapp</c> for <c>myapp://</c>).</summary>
    public string UriScheme { get; }

    /// <summary>Workspace file extension including the leading dot.</summary>
    public string WorkspaceFileExtension { get; }
    public string CopyrightNotice { get; }
    public string LicenseIdentifier { get; }
    public string ExecutableBaseName { get; }
    public string AppDataDirectoryName { get; }
    public string HomeEnvironmentVariable { get; }

    private static string ValidateNonEmpty(string value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{paramName} cannot be empty.", paramName);

        return value.Trim();
    }

    private static string ValidateSlug(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Slug cannot be empty.", nameof(Slug));

        var normalized = value.Trim().ToLowerInvariant();
        if (!char.IsAsciiLetterLower(normalized[0]) ||
            normalized[^1] == '-' ||
            normalized.AsSpan().ContainsAnyExcept(SlugChars))
        {
            throw new ArgumentException(
                $"Invalid product slug '{value}'. Expected lowercase ASCII letters, digits, and hyphens, starting with a letter.",
                nameof(Slug));
        }

        return normalized;
    }

    private static string ValidateUriScheme(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("UriScheme cannot be empty.", nameof(UriScheme));

        var normalized = value.Trim().ToLowerInvariant();
        if (!char.IsAsciiLetterLower(normalized[0]) ||
            normalized.AsSpan().ContainsAnyExcept(SchemeChars))
        {
            throw new ArgumentException(
                $"Invalid URI scheme '{value}'. Expected an RFC 3986 scheme starting with an ASCII letter.",
                nameof(UriScheme));
        }

        return normalized;
    }

    private static string ValidateFileExtension(string value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{paramName} cannot be empty.", paramName);

        var normalized = value.Trim().ToLowerInvariant();
        if (normalized.Length < 2 ||
            normalized[0] != '.' ||
            normalized.AsSpan(1).ContainsAnyExcept(ExtensionChars))
        {
            throw new ArgumentException(
                $"Invalid file extension '{value}'. Expected a leading '.' followed by valid filename characters.",
                paramName);
        }

        return normalized;
    }
}
