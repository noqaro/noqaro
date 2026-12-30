using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Generator.Equals;
using NuGet.Versioning;

using Noqaro.Extensibility;

namespace Noqaro.Workbench.Primitives;

internal sealed class ScopedLocalizationKeyJsonConverter : JsonConverter<ScopedLocalizationKey>
{
    public override ScopedLocalizationKey Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.GetString();
        return ScopedLocalizationKey.TryParse(raw, out var key)
            ? key
            : throw new JsonException($"Invalid scoped localization key '{raw}'. Expected '<owner>/<key>'.");
    }

    public override void Write(Utf8JsonWriter writer, ScopedLocalizationKey value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

[JsonConverter(typeof(ScopedLocalizationKeyJsonConverter))]
public readonly record struct ScopedLocalizationKey : IComparable<ScopedLocalizationKey>
{
    public ScopedLocalizationKey(ExtensionId owner, LocalizationKey key)
    {
        if (!owner.IsInitialized)
            throw new ArgumentException("ScopedLocalizationKey requires an initialized ExtensionId.", nameof(owner));
        if (!key.IsInitialized)
            throw new ArgumentException("ScopedLocalizationKey requires an initialized LocalizationKey.", nameof(key));

        Owner = owner;
        Key = key;
    }

    public ScopedLocalizationKey(ExtensionId owner, string localKey)
        : this(owner, new LocalizationKey(localKey))
    {
    }

    public ExtensionId Owner { get; }
    public LocalizationKey Key { get; }
    public bool IsInitialized => Owner.IsInitialized && Key.IsInitialized;

    public static ScopedLocalizationKey Parse(string value) =>
        TryParse(value, out var result)
            ? result
            : throw new FormatException($"Invalid scoped localization key '{value}'. Expected '<owner>/<key>'.");

    public static bool TryParse([NotNullWhen(true)] string? value, out ScopedLocalizationKey result)
    {
        if (!string.IsNullOrWhiteSpace(value) &&
            IdentifierGrammar.TrySplit(value, out var ownerText, out var localKey) &&
            ExtensionId.TryParse(ownerText, null, out var owner) &&
            LocalizationKey.TryCreate(localKey, out var key))
        {
            result = new ScopedLocalizationKey(owner, key);
            return true;
        }

        result = default;
        return false;
    }

    public int CompareTo(ScopedLocalizationKey other)
    {
        var c = Owner.CompareTo(other.Owner);
        return c != 0 ? c : Key.CompareTo(other.Key);
    }

    public override string ToString() => IsInitialized ? $"{Owner.Value}/{Key.Value}" : string.Empty;
}

public static class HostLocalizationExtensions
{
    extension(ILocalization localization)
    {
        public string this[ScopedLocalizationKey key] =>
            localization is Noqaro.Workbench.Localization.LocalizationService service
                ? service[key]
                : (key.Key.IsInitialized ? localization[key.Key] : string.Empty);

        public string Format(ScopedLocalizationKey key, params ReadOnlySpan<(string Name, FluentArg Value)> args) =>
            localization is Noqaro.Workbench.Localization.LocalizationService service
                ? service.Format(key, args)
                : (key.Key.IsInitialized ? localization.Format(key.Key, args) : string.Empty);

        public bool TryFormat(
            ScopedLocalizationKey key,
            ReadOnlySpan<(string Name, FluentArg Value)> args,
            [NotNullWhen(true)] out string? result)
        {
            if (localization is Noqaro.Workbench.Localization.LocalizationService service)
                return service.TryFormat(key, args, out result);

            if (key.Key.IsInitialized)
                return localization.TryFormat(key.Key, args, out result);

            result = null;
            return false;
        }

        public string Resolve(ExtensionId owner, LocalizedText text) => text.Value switch
        {
            LocalizationKey key when key.IsInitialized => localization[new ScopedLocalizationKey(owner, key)],
            string literal => literal,
            _ => string.Empty
        };
    }
}

public static class HostContract
{
    public const string ManifestFileName = SdkSymbolNames.ManifestFileName;
    public const string PackageFileExtension = SdkSymbolNames.PackageFileExtension;

    public const string ReservedOwnerPrefix = IdentifierGrammar.ReservedOwnerSegment;
    public const string WorkbenchOwnerId = "noqaro.workbench";
    public const string ApplicationOwnerId = "noqaro.application";
    public const string UnknownOwnerId = "noqaro.unknown";

    public static ExtensionId WorkbenchOwner { get; } = new(WorkbenchOwnerId);
    public static ExtensionId ApplicationOwner { get; } = new(ApplicationOwnerId);
    public static ExtensionId UnknownOwner { get; } = new(UnknownOwnerId);

    public static NuGetVersion SdkVersion { get; } = new(HostContractVersion.SdkMajor, HostContractVersion.SdkMinor, HostContractVersion.SdkPatch);
    public static string DefaultSdkRange => HostContractVersion.DefaultSdkRange;

    public static string PortableRuntimeIdentifier { get; } = ComputePortableRuntimeIdentifier();

    private static string ComputePortableRuntimeIdentifier()
    {
        var os = OperatingSystem.IsWindows() ? "win"
            : OperatingSystem.IsMacOS() ? "osx"
            : OperatingSystem.IsLinux() ? "linux"
            : "unknown";
        var arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            var other => other.ToString().ToLowerInvariant()
        };
        return $"{os}-{arch}";
    }

    public static bool IsRuntimeIdentifierCompatible(
        string? requiredRid,
        string? hostPortableRid = null,
        string? hostExactRid = null)
    {
        if (string.IsNullOrWhiteSpace(requiredRid))
            return true;

        var portable = hostPortableRid ?? PortableRuntimeIdentifier;
        if (string.Equals(requiredRid, portable, StringComparison.OrdinalIgnoreCase))
            return true;

        var exact = hostExactRid ?? RuntimeInformation.RuntimeIdentifier;
        return !string.IsNullOrWhiteSpace(exact) &&
               string.Equals(requiredRid, exact, StringComparison.OrdinalIgnoreCase);
    }
}

[Equatable]
public sealed partial record CommandDescriptor(
    CommandId Id,
    ScopedLocalizationKey Title,
    ScopedLocalizationKey? Description = null,
    IconSource Icon = default,
    int Order = 0,
    ImmutableArray<string> KeyBindings = default,
    Noqaro.Extensibility.Modules.CommandScope Scope = default)
{
    [OrderedEquality]
    public ImmutableArray<string> KeyBindings { get; init; } = KeyBindings.IsDefault ? [] : KeyBindings;

    public Noqaro.Extensibility.Modules.CommandScope Scope { get; init; } =
        Scope.Value is null ? Noqaro.Extensibility.Modules.CommandScope.Workbench : Scope;
}

public sealed record SettingDeclaration(SettingId Id);

public sealed record ToolWindowEntry(
    ToolWindowId Id,
    ScopedLocalizationKey Title,
    ToolWindowLocation Location,
    IconSource Icon = default,
    int Order = 0,
    bool IsVisibleByDefault = false,
    ScopedLocalizationKey? Description = null);

public sealed record SettingsPageEntry(
    SettingsPageId Id,
    ScopedLocalizationKey Title,
    ScopedLocalizationKey Description,
    SettingsPageLayout Layout = SettingsPageLayout.Scrollable,
    int Order = 0);

public sealed record DocumentEntry(
    DocumentModelId Id,
    ScopedLocalizationKey DisplayName);

public sealed record DocumentAssociationEntry(
    EditorId EditorId,
    string Pattern);

public sealed record EditorEntry(
    EditorId Id,
    DocumentModelId ModelId,
    ScopedLocalizationKey DisplayName,
    bool SupportsConcurrentEditors = false,
    IconSource Icon = default);

public sealed record FileSystemEntry(
    ResourceScheme Scheme,
    ScopedLocalizationKey DisplayName,
    IconSource Icon = default);

public sealed record ViewTabEntry(
    ViewTabId Id,
    ScopedLocalizationKey Title,
    IconSource Icon = default);

public sealed record ContextualToolWindowEntry(
    ContextualToolWindowId Id,
    ScopedLocalizationKey Title,
    IconSource Icon = default,
    int Order = 0);

public sealed record AccountProviderEntry(
    AccountProviderId Id,
    ScopedLocalizationKey DisplayName,
    bool SupportsMultipleAccounts = false,
    IconSource Icon = default);

public sealed record BrokeredServiceEntry(
    BrokeredServiceId Id,
    Version Version,
    string? Description = null);

[Equatable]
public sealed partial record ExtensionContributions(
    ImmutableArray<CommandDescriptor> Commands,
    ImmutableArray<ToolWindowEntry> ToolWindows,
    ImmutableArray<EditorEntry> Editors,
    ImmutableArray<DocumentEntry> Documents,
    ImmutableArray<DocumentAssociationEntry> Associations,
    ImmutableArray<FileSystemEntry> FileSystems,
    ImmutableArray<SettingDeclaration> Settings,
    ImmutableArray<SettingsPageEntry> SettingsPages,
    bool HasUriHandler = false,
    ImmutableArray<ViewTabEntry> ViewTabs = default,
    ImmutableArray<AccountProviderEntry> AccountProviders = default,
    ImmutableArray<ContextualToolWindowEntry> ContextualToolWindows = default,
    ImmutableArray<BrokeredServiceEntry> BrokeredServices = default)
{
    [OrderedEquality]
    public ImmutableArray<CommandDescriptor> Commands { get; init; } = Commands.IsDefault ? [] : Commands;
    [OrderedEquality]
    public ImmutableArray<ToolWindowEntry> ToolWindows { get; init; } = ToolWindows.IsDefault ? [] : ToolWindows;
    [OrderedEquality]
    public ImmutableArray<EditorEntry> Editors { get; init; } = Editors.IsDefault ? [] : Editors;
    [OrderedEquality]
    public ImmutableArray<DocumentEntry> Documents { get; init; } = Documents.IsDefault ? [] : Documents;
    [OrderedEquality]
    public ImmutableArray<DocumentAssociationEntry> Associations { get; init; } = Associations.IsDefault ? [] : Associations;
    [OrderedEquality]
    public ImmutableArray<FileSystemEntry> FileSystems { get; init; } = FileSystems.IsDefault ? [] : FileSystems;
    [OrderedEquality]
    public ImmutableArray<SettingDeclaration> Settings { get; init; } = Settings.IsDefault ? [] : Settings;
    [OrderedEquality]
    public ImmutableArray<SettingsPageEntry> SettingsPages { get; init; } = SettingsPages.IsDefault ? [] : SettingsPages;
    [OrderedEquality]
    public ImmutableArray<ViewTabEntry> ViewTabs { get; init; } =
        ViewTabs.IsDefault ? [] : ViewTabs;
    [OrderedEquality]
    public ImmutableArray<AccountProviderEntry> AccountProviders { get; init; } =
        AccountProviders.IsDefault ? [] : AccountProviders;
    [OrderedEquality]
    public ImmutableArray<ContextualToolWindowEntry> ContextualToolWindows { get; init; } =
        ContextualToolWindows.IsDefault ? [] : ContextualToolWindows;
    [OrderedEquality]
    public ImmutableArray<BrokeredServiceEntry> BrokeredServices { get; init; } =
        BrokeredServices.IsDefault ? [] : BrokeredServices;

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
            (!Runtime.ExtensionArchivePacker.TryValidateRelativeAssetPath(manifest.IconRelativePath, out var cleanIcon) ||
             !cleanIcon.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)))
        {
            return new InvalidExtensionManifest($"Invalid extension IconRelativePath '{manifest.IconRelativePath}'.");
        }

        if (manifest.ReadmeRelativePath is not null && !Runtime.ExtensionArchivePacker.TryValidateRelativeAssetPath(manifest.ReadmeRelativePath, out _))
            return new InvalidExtensionManifest($"Invalid extension ReadmeRelativePath '{manifest.ReadmeRelativePath}'.");

        if (manifest.ChangelogRelativePath is not null && !Runtime.ExtensionArchivePacker.TryValidateRelativeAssetPath(manifest.ChangelogRelativePath, out _))
            return new InvalidExtensionManifest($"Invalid extension ChangelogRelativePath '{manifest.ChangelogRelativePath}'.");

        if (manifest.TermsRelativePath is not null && !Runtime.ExtensionArchivePacker.TryValidateRelativeAssetPath(manifest.TermsRelativePath, out _))
            return new InvalidExtensionManifest($"Invalid extension TermsRelativePath '{manifest.TermsRelativePath}'.");

        if (manifest.RuntimeIdentifier is not null && !Runtime.ExtensionArchivePacker.IsValidRuntimeIdentifier(manifest.RuntimeIdentifier))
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
