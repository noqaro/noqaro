using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Generator.Equals;
using NuGet.Versioning;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;

namespace Noqaro.Kernel.Extensibility;

[Equatable]
public sealed partial record CommandDescriptor(
    CommandId Id,
    ScopedLocalizationKey Title,
    ScopedLocalizationKey? Description = null,
    IconSource Icon = default,
    int Order = 0,
    ImmutableArray<string> KeyBindings = default,
    CommandScope Scope = default)
{
    [OrderedEquality]
    public ImmutableArray<string> KeyBindings { get; init; } = KeyBindings.IsDefault ? [] : KeyBindings;

    public CommandScope Scope { get; init; } =
        Scope.Value is null ? CommandScope.Workbench : Scope;
}

public sealed record SettingDescriptor(SettingId Id);

public sealed record ToolWindowDescriptor(
    ToolWindowId Id,
    ScopedLocalizationKey Title,
    ToolWindowLocation Location,
    IconSource Icon = default,
    int Order = 0,
    bool IsVisibleByDefault = false,
    ScopedLocalizationKey? Description = null);

public sealed record SettingsPageDescriptor(
    SettingsPageId Id,
    ScopedLocalizationKey Title,
    ScopedLocalizationKey Description,
    SettingsPageLayout Layout = SettingsPageLayout.Scrollable,
    int Order = 0);

public sealed record DocumentModelDescriptor(
    DocumentModelId Id,
    ScopedLocalizationKey DisplayName);

public sealed record DocumentAssociationDescriptor(
    EditorId EditorId,
    string Pattern);

public sealed record EditorDescriptor(
    EditorId Id,
    DocumentModelId ModelId,
    ScopedLocalizationKey DisplayName,
    bool SupportsConcurrentEditors = false,
    IconSource Icon = default);

public sealed record FileSystemDescriptor(
    ResourceScheme Scheme,
    ScopedLocalizationKey DisplayName,
    IconSource Icon = default);

public sealed record ViewTabDescriptor(
    ViewTabId Id,
    ScopedLocalizationKey Title,
    IconSource Icon = default);

public sealed record ContextualToolWindowDescriptor(
    ContextualToolWindowId Id,
    ScopedLocalizationKey Title,
    IconSource Icon = default,
    int Order = 0);

public sealed record AccountProviderDescriptor(
    AccountProviderId Id,
    ScopedLocalizationKey DisplayName,
    bool SupportsMultipleAccounts = false,
    IconSource Icon = default);

public sealed record BrokeredServiceSummary(
    BrokeredServiceId Id,
    Version Version,
    string? Description = null);

[Equatable]
public sealed partial record ExtensionContributions(
    ImmutableArray<CommandDescriptor> Commands,
    ImmutableArray<ToolWindowDescriptor> ToolWindows,
    ImmutableArray<EditorDescriptor> Editors,
    ImmutableArray<DocumentModelDescriptor> Documents,
    ImmutableArray<DocumentAssociationDescriptor> Associations,
    ImmutableArray<FileSystemDescriptor> FileSystems,
    ImmutableArray<SettingDescriptor> Settings,
    ImmutableArray<SettingsPageDescriptor> SettingsPages,
    bool HasUriHandler = false,
    ImmutableArray<ViewTabDescriptor> ViewTabs = default,
    ImmutableArray<AccountProviderDescriptor> AccountProviders = default,
    ImmutableArray<ContextualToolWindowDescriptor> ContextualToolWindows = default,
    ImmutableArray<BrokeredServiceSummary> BrokeredServices = default)
{
    [OrderedEquality]
    public ImmutableArray<CommandDescriptor> Commands { get; init; } = Commands.IsDefault ? [] : Commands;
    [OrderedEquality]
    public ImmutableArray<ToolWindowDescriptor> ToolWindows { get; init; } = ToolWindows.IsDefault ? [] : ToolWindows;
    [OrderedEquality]
    public ImmutableArray<EditorDescriptor> Editors { get; init; } = Editors.IsDefault ? [] : Editors;
    [OrderedEquality]
    public ImmutableArray<DocumentModelDescriptor> Documents { get; init; } = Documents.IsDefault ? [] : Documents;
    [OrderedEquality]
    public ImmutableArray<DocumentAssociationDescriptor> Associations { get; init; } = Associations.IsDefault ? [] : Associations;
    [OrderedEquality]
    public ImmutableArray<FileSystemDescriptor> FileSystems { get; init; } = FileSystems.IsDefault ? [] : FileSystems;
    [OrderedEquality]
    public ImmutableArray<SettingDescriptor> Settings { get; init; } = Settings.IsDefault ? [] : Settings;
    [OrderedEquality]
    public ImmutableArray<SettingsPageDescriptor> SettingsPages { get; init; } = SettingsPages.IsDefault ? [] : SettingsPages;
    [OrderedEquality]
    public ImmutableArray<ViewTabDescriptor> ViewTabs { get; init; } = ViewTabs.IsDefault ? [] : ViewTabs;
    [OrderedEquality]
    public ImmutableArray<AccountProviderDescriptor> AccountProviders { get; init; } = AccountProviders.IsDefault ? [] : AccountProviders;
    [OrderedEquality]
    public ImmutableArray<ContextualToolWindowDescriptor> ContextualToolWindows { get; init; } = ContextualToolWindows.IsDefault ? [] : ContextualToolWindows;
    [OrderedEquality]
    public ImmutableArray<BrokeredServiceSummary> BrokeredServices { get; init; } = BrokeredServices.IsDefault ? [] : BrokeredServices;

    public static ExtensionContributions Empty { get; } = new([], [], [], [], [], [], [], []);

    public IEnumerable<(string Kind, string Id)> EnumerateAll()
    {
        foreach (var entry in Commands) yield return ("Command", entry.Id.Value);
        foreach (var entry in ToolWindows) yield return ("ToolWindow", entry.Id.Value);
        foreach (var entry in ViewTabs) yield return ("ViewTab", entry.Id.Value);
        foreach (var entry in ContextualToolWindows) yield return ("ContextualToolWindow", entry.Id.Value);
        foreach (var entry in Editors) yield return ("Editor", entry.Id.Value);
        foreach (var entry in Documents) yield return ("Document", entry.Id.Value);
        foreach (var entry in FileSystems) yield return ("FileSystem", entry.Scheme.Value);
        foreach (var setting in Settings) yield return ("Setting", setting.Id.Value);
        foreach (var entry in SettingsPages) yield return ("SettingsPage", entry.Id.Value);
        foreach (var entry in AccountProviders) yield return ("AccountProvider", entry.Id.Value);
        foreach (var entry in BrokeredServices) yield return ("BrokeredService", entry.Id.Value);
    }
}

public static class ExtensionManifestJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.General)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static ExtensionManifest Parse(string json) =>
        JsonSerializer.Deserialize<ExtensionManifest>(json, Options)
            ?? throw new InvalidDataException("Extension manifest JSON is empty.");
}

[Equatable]
public sealed partial record ExtensionDependency(
    ExtensionId Id,
    ScopedLocalizationKey Reason);

[Equatable]
public sealed partial record ExtensionRecommendation(
    ExtensionId Id,
    ScopedLocalizationKey Reason);

[Equatable]
public sealed partial record ExtensionManifest(
    int SchemaVersion,
    ExtensionId Id,
    string Version,
    ScopedLocalizationKey DisplayName,
    string Publisher,
    string License,
    string Support,
    string SdkRange,
    string EntryAssembly,
    string? EntryPointType = null,
    ScopedLocalizationKey? Description = null,
    string? HomepageUrl = null,
    string? ReadmeRelativePath = null,
    string? TermsRelativePath = null,
    ImmutableArray<string> Locales = default,
    string? RuntimeIdentifier = null,
    string? IconRelativePath = null,
    string? ChangelogRelativePath = null,
    ImmutableArray<ExtensionDependency> Dependencies = default,
    ImmutableArray<ExtensionRecommendation> Recommendations = default)
{
    public const int CurrentSchemaVersion = HostContractVersion.ManifestSchemaVersion;

    [OrderedEquality]
    public ImmutableArray<string> Locales { get; init; } = Locales.IsDefault ? [] : Locales;

    [OrderedEquality]
    public ImmutableArray<ExtensionDependency> Dependencies { get; init; } = Dependencies.IsDefault ? [] : Dependencies;

    [OrderedEquality]
    public ImmutableArray<ExtensionRecommendation> Recommendations { get; init; } = Recommendations.IsDefault ? [] : Recommendations;
}

public sealed record CompatibleExtension
{
    private CompatibleExtension() { }
    public static CompatibleExtension Instance { get; } = new();
}

public sealed record IncompatibleSdkVersion(string RequiredRange, string HostVersion);
public sealed record IncompatiblePlatform(string RequiredRuntimeIdentifier, string HostRuntimeIdentifier);
public sealed record InvalidExtensionManifest(string Reason);

public union ExtensionCompatibility(
    CompatibleExtension,
    IncompatibleSdkVersion,
    IncompatiblePlatform,
    InvalidExtensionManifest);

public static class ExtensionCompatibilityEvaluator
{
    public static ExtensionCompatibility Evaluate(
        ExtensionManifest manifest,
        NuGetVersion hostSdkVersion,
        string? hostPortableRid = null,
        string? hostExactRid = null)
    {
        if (manifest.SchemaVersion != ExtensionManifest.CurrentSchemaVersion)
            return new InvalidExtensionManifest($"Unsupported manifest schema version {manifest.SchemaVersion}.");

        if (!manifest.Id.IsInitialized)
            return new InvalidExtensionManifest("Extension manifest must declare a valid extension ID.");

        if (!manifest.DisplayName.IsInitialized)
            return new InvalidExtensionManifest("Extension manifest must declare a valid DisplayName localization key.");

        if (string.IsNullOrWhiteSpace(manifest.Version) || !NuGetVersion.TryParse(manifest.Version, out _))
            return new InvalidExtensionManifest($"Invalid extension version '{manifest.Version}'.");

        if (!IsValidSingleLine(manifest.Publisher, ExtensionAttribute.MaxShortMetadataLength))
            return new InvalidExtensionManifest("Extension manifest must declare a valid single-line Publisher.");

        if (!IsValidSingleLine(manifest.License, ExtensionAttribute.MaxShortMetadataLength))
            return new InvalidExtensionManifest("Extension manifest must declare a valid single-line License.");

        if (!IsValidSingleLine(manifest.Support, ExtensionAttribute.MaxSupportLength))
            return new InvalidExtensionManifest("Extension manifest must declare a valid single-line Support contact.");

        if (manifest.HomepageUrl is not null &&
            (manifest.HomepageUrl.Any(char.IsControl) ||
             !Uri.TryCreate(manifest.HomepageUrl, UriKind.Absolute, out var homepageUri) ||
             !string.Equals(homepageUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
             string.IsNullOrWhiteSpace(homepageUri.Host)))
        {
            return new InvalidExtensionManifest($"Invalid extension HomepageUrl '{manifest.HomepageUrl}'.");
        }

        if (manifest.IconRelativePath is not null &&
            (!ExtensionArchivePacker.TryValidateRelativeAssetPath(manifest.IconRelativePath, out var cleanIcon) ||
             !cleanIcon.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)))
        {
            return new InvalidExtensionManifest($"Invalid extension IconRelativePath '{manifest.IconRelativePath}'.");
        }

        if (manifest.ReadmeRelativePath is not null && !ExtensionArchivePacker.TryValidateRelativeAssetPath(manifest.ReadmeRelativePath, out _))
            return new InvalidExtensionManifest($"Invalid extension ReadmeRelativePath '{manifest.ReadmeRelativePath}'.");

        if (manifest.ChangelogRelativePath is not null && !ExtensionArchivePacker.TryValidateRelativeAssetPath(manifest.ChangelogRelativePath, out _))
            return new InvalidExtensionManifest($"Invalid extension ChangelogRelativePath '{manifest.ChangelogRelativePath}'.");

        if (manifest.TermsRelativePath is not null && !ExtensionArchivePacker.TryValidateRelativeAssetPath(manifest.TermsRelativePath, out _))
            return new InvalidExtensionManifest($"Invalid extension TermsRelativePath '{manifest.TermsRelativePath}'.");

        if (manifest.RuntimeIdentifier is not null && !ExtensionArchivePacker.IsValidRuntimeIdentifier(manifest.RuntimeIdentifier))
            return new InvalidExtensionManifest($"Invalid extension RuntimeIdentifier '{manifest.RuntimeIdentifier}'.");

        var seenRelated = new HashSet<ExtensionId>();
        foreach (var dep in manifest.Dependencies)
        {
            if (!dep.Id.IsInitialized)
                return new InvalidExtensionManifest("Extension dependency must declare a valid extension ID.");
            if (dep.Id == manifest.Id)
                return new InvalidExtensionManifest($"Extension '{manifest.Id}' cannot depend on itself.");
            if (!seenRelated.Add(dep.Id))
                return new InvalidExtensionManifest($"Extension '{manifest.Id}' declares duplicate dependency or recommendation '{dep.Id}'.");
            if (!dep.Reason.IsInitialized)
                return new InvalidExtensionManifest($"Extension dependency '{dep.Id}' must declare a valid Reason localization key.");
        }

        foreach (var rec in manifest.Recommendations)
        {
            if (!rec.Id.IsInitialized)
                return new InvalidExtensionManifest("Extension recommendation must declare a valid extension ID.");
            if (rec.Id == manifest.Id)
                return new InvalidExtensionManifest($"Extension '{manifest.Id}' cannot recommend itself.");
            if (!seenRelated.Add(rec.Id))
                return new InvalidExtensionManifest($"Extension '{manifest.Id}' declares duplicate dependency or recommendation '{rec.Id}'.");
            if (!rec.Reason.IsInitialized)
                return new InvalidExtensionManifest($"Extension recommendation '{rec.Id}' must declare a valid Reason localization key.");
        }

        if (string.IsNullOrWhiteSpace(manifest.EntryAssembly))
            return new InvalidExtensionManifest("Extension manifest must declare an entry assembly.");

        if (!VersionRange.TryParse(manifest.SdkRange, out var range))
            return new InvalidExtensionManifest($"Invalid SDK version range '{manifest.SdkRange}'.");

        if (!range.Satisfies(hostSdkVersion))
            return new IncompatibleSdkVersion(manifest.SdkRange, hostSdkVersion.ToNormalizedString());

        if (!HostContract.IsRuntimeIdentifierCompatible(manifest.RuntimeIdentifier, hostPortableRid, hostExactRid))
        {
            var effectiveHostRid = hostPortableRid ?? HostContract.PortableRuntimeIdentifier;
            return new IncompatiblePlatform(manifest.RuntimeIdentifier!, effectiveHostRid);
        }

        return CompatibleExtension.Instance;
    }

    public static string DescribeFailure(ExtensionCompatibility compatibility) => compatibility switch
    {
        CompatibleExtension => string.Empty,
        IncompatibleSdkVersion sdk =>
            $"SDK version '{sdk.HostVersion}' does not satisfy required range '{sdk.RequiredRange}'.",
        IncompatiblePlatform platform =>
            $"Extension targets platform '{platform.RequiredRuntimeIdentifier}', which is incompatible with current platform '{platform.HostRuntimeIdentifier}'.",
        InvalidExtensionManifest invalid => invalid.Reason
    };

    private static bool IsValidSingleLine(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Trim().Length <= maxLength &&
        !value.Any(char.IsControl);
}
