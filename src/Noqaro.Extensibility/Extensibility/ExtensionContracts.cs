using R3;
using Zio;

namespace Noqaro.Extensibility;

/// <summary>
/// Declares the entry point and compliance metadata of a Noqaro extension.
/// <paramref name="displayName"/> and <see cref="Description"/> must be Fluent localization keys
/// from the assembly's <c>.ftl</c> resources. <see cref="Publisher"/>, <see cref="License"/>,
/// and <see cref="Support"/> are required at build and load time.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ExtensionAttribute(string id, string displayName) : Attribute
{
    private readonly string? _description;
    private readonly string? _publisher;
    private readonly string? _license;
    private readonly string? _homepageUrl;
    private readonly string? _support;
    private readonly string? _iconPath;
    private readonly string? _readmePath;
    private readonly string? _changelogPath;
    private readonly string? _termsPath;

    public const int MaxShortMetadataLength = ContributionValidation.MaxShortMetadataLength;
    public const int MaxSupportLength = ContributionValidation.MaxSupportLength;

    public ExtensionId Id { get; } = new(id);

    public string DisplayName { get; } = ContributionValidation.RequireLocalizationKey(displayName, nameof(displayName));

    public string? Description
    {
        get => _description;
        init => _description = ContributionValidation.ValidateOptionalLocalizationKey(value, nameof(Description));
    }

    /// <summary>Required single-line publisher or organization name (up to 100 characters).</summary>
    public string? Publisher
    {
        get => _publisher;
        init => _publisher = ContributionValidation.ValidateOptionalSingleLineText(value, MaxShortMetadataLength, nameof(Publisher));
    }

    /// <summary>Required SPDX license expression (e.g. <c>"MIT"</c>) or <c>"Proprietary"</c> (up to 100 characters).</summary>
    public string? License
    {
        get => _license;
        init => _license = ContributionValidation.ValidateOptionalSingleLineText(value, MaxShortMetadataLength, nameof(License));
    }

    /// <summary>Optional project homepage or repository URI. Must be an absolute <c>https://</c> URI.</summary>
    public string? HomepageUrl
    {
        get => _homepageUrl;
        init => _homepageUrl = ContributionValidation.ValidateOptionalHttpsUri(value, nameof(HomepageUrl));
    }

    /// <summary>Required single-line contact or issue-reporting channel (up to 200 characters).</summary>
    public string? Support
    {
        get => _support;
        init => _support = ContributionValidation.ValidateOptionalSingleLineText(value, MaxSupportLength, nameof(Support));
    }

    /// <summary>Optional package-relative path to a vector SVG icon file (e.g. <c>"icon.svg"</c>).</summary>
    public string? IconPath
    {
        get => _iconPath;
        init => _iconPath = ContributionValidation.ValidateOptionalSvgAssetPath(value, nameof(IconPath));
    }

    /// <summary>Optional package-relative path to a Markdown overview file (e.g. <c>"README.md"</c>).</summary>
    public string? ReadmePath
    {
        get => _readmePath;
        init => _readmePath = ContributionValidation.ValidateOptionalRelativeAssetPath(value, nameof(ReadmePath));
    }

    /// <summary>Optional package-relative path to a Markdown changelog file (e.g. <c>"CHANGELOG.md"</c>).</summary>
    public string? ChangelogPath
    {
        get => _changelogPath;
        init => _changelogPath = ContributionValidation.ValidateOptionalRelativeAssetPath(value, nameof(ChangelogPath));
    }

    /// <summary>Optional package-relative path to a Markdown terms and privacy notice (e.g. <c>"TERMS.md"</c>).</summary>
    public string? TermsPath
    {
        get => _termsPath;
        init => _termsPath = ContributionValidation.ValidateOptionalRelativeAssetPath(value, nameof(TermsPath));
    }
}

/// <summary>
/// Declares a required dependency on another extension. <paramref name="reason"/> must be a Fluent
/// localization key from the declaring assembly's <c>.ftl</c> resources.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ExtensionDependencyAttribute(string id, string reason) : Attribute
{
    public ExtensionId Id { get; } = new(id);

    public string Reason { get; } = ContributionValidation.RequireLocalizationKey(reason, nameof(reason));
}

/// <summary>
/// Declares an informational recommendation for a companion extension. <paramref name="reason"/> must be a Fluent
/// localization key from the declaring assembly's <c>.ftl</c> resources.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ExtensionRecommendationAttribute(string id, string reason) : Attribute
{
    public ExtensionId Id { get; } = new(id);

    public string Reason { get; } = ContributionValidation.RequireLocalizationKey(reason, nameof(reason));
}

public abstract class NoqaroExtension
{
    public abstract void Configure(IExtensionApplicationBuilder builder);
}

public interface IExtensionInfo
{
    ExtensionId Id { get; }
    string Version { get; }
    bool IsDevelopmentLink { get; }

    /// <summary>
    /// Canonical host resource URI of the extension root directory,
    /// or <see langword="null"/> for host-bundled extensions without a standalone directory.
    /// </summary>
    ResourceUri? InstallUri { get; }

    IExtensionStorage Storage { get; }

    /// <summary>Resettable, extension-scoped anonymous device identifier.</summary>
    ReadOnlyReactiveProperty<string> DeviceId { get; }

    /// <summary>When <see langword="true"/>, indicates the user opts out of having personal data sold or shared.</summary>
    ReadOnlyReactiveProperty<bool> GlobalPrivacyControl { get; }
}

public interface IExtensionStorage
{
    /// <summary>Preserved across upgrades and restarts. Rooted at <see cref="UPath.Root"/>.</summary>
    IFileSystemAsync Data { get; }

    /// <summary>Canonical host resource URI for <see cref="Data"/>.</summary>
    ResourceUri DataUri { get; }

    /// <summary>May be evicted by the host or user. Rooted at <see cref="UPath.Root"/>.</summary>
    IFileSystemAsync Cache { get; }

    /// <summary>Canonical host resource URI for <see cref="Cache"/>.</summary>
    ResourceUri CacheUri { get; }
}

public interface IToolWindows
{
    /// <summary>Returns <see langword="false"/> if <paramref name="id"/> is unknown.</summary>
    bool Show(ToolWindowId id);

    /// <summary>Returns <see langword="false"/> if no tool window is registered for <typeparamref name="TViewModel"/>.</summary>
    bool Show<TViewModel>() where TViewModel : class, IToolWindow;

    /// <summary>Preserves the tool window's view state.</summary>
    void Hide(ToolWindowId id);

    /// <summary>Preserves the tool window's view state.</summary>
    void Hide<TViewModel>() where TViewModel : class, IToolWindow;

    ReadOnlyReactiveProperty<bool> ObserveOpen(ToolWindowId id);

    ReadOnlyReactiveProperty<bool> ObserveOpen<TViewModel>() where TViewModel : class, IToolWindow;
}
