using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Generator.Equals;
using Noqaro.Extensibility;
using NuGet.Versioning;

namespace Noqaro.Workbench.Extensibility;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(PackagedExtensionOrigin), "packaged")]
[JsonDerivedType(typeof(LinkedDirectoryOrigin), "linked")]
public closed record ExtensionOrigin;

public sealed record PackagedExtensionOrigin(
    string StoreRelativePath,
    string PackageSha256,
    DateTimeOffset InstalledAt) : ExtensionOrigin;

public sealed record LinkedDirectoryOrigin(
    string DirectoryPath,
    DateTimeOffset LinkedAt) : ExtensionOrigin;

public sealed record BundledExtensionOrigin(
    string AssemblyName) : ExtensionOrigin;

[Equatable]
public sealed partial record CatalogExtensionEntry(
    ExtensionId Id,
    ExtensionManifest Manifest,
    ExtensionOrigin Origin,
    bool IsEnabled,
    DateTimeOffset InstalledAt,
    ImmutableHashSet<ResourceScheme>? KnownFileSystemSchemes = null)
{
    [SetEquality]
    public ImmutableHashSet<ResourceScheme> KnownFileSystemSchemes { get; init; } =
        KnownFileSystemSchemes ?? ImmutableHashSet<ResourceScheme>.Empty;

    public bool IsBundled => Origin is BundledExtensionOrigin;
    public bool IsDevelopmentLink => Origin is LinkedDirectoryOrigin;
    public string Version => Manifest.Version;
    public string DisplayName => Manifest.DisplayName;
}

public sealed record ExtensionCatalogDocument(
    int SchemaVersion,
    ImmutableArray<CatalogExtensionEntry> Installed,
    ImmutableHashSet<ExtensionId> DisabledBundledExtensions,
    ImmutableHashSet<ExtensionId>? PendingPurgeDataExtensions = null)
{
    public const int CurrentSchemaVersion = 1;

    public static ExtensionCatalogDocument Empty { get; } = new(
        CurrentSchemaVersion,
        [],
        ImmutableHashSet<ExtensionId>.Empty,
        ImmutableHashSet<ExtensionId>.Empty);
}

[Equatable]
public sealed partial record ExtensionCatalogState(
    [property: UnorderedEquality] ImmutableDictionary<ExtensionId, CatalogExtensionEntry> Extensions,
    ImmutableHashSet<ExtensionId>? DisabledBundledExtensions = null,
    ImmutableHashSet<ExtensionId>? PendingPurgeDataExtensions = null)
{
    [SetEquality]
    public ImmutableHashSet<ExtensionId> DisabledBundledExtensions { get; init; } =
        DisabledBundledExtensions ?? ImmutableHashSet<ExtensionId>.Empty;

    [SetEquality]
    public ImmutableHashSet<ExtensionId> PendingPurgeDataExtensions { get; init; } =
        PendingPurgeDataExtensions ?? ImmutableHashSet<ExtensionId>.Empty;

    public static ExtensionCatalogState Empty { get; } = new(
        ImmutableDictionary<ExtensionId, CatalogExtensionEntry>.Empty,
        ImmutableHashSet<ExtensionId>.Empty,
        ImmutableHashSet<ExtensionId>.Empty);

    [IgnoreEquality]
    public ImmutableArray<CatalogExtensionEntry> OrderedExtensions =>
        [.. Extensions.Values
            .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Id.Value, StringComparer.Ordinal)];

    public ExtensionCatalogDocument ToDocument() =>
        new(
            ExtensionCatalogDocument.CurrentSchemaVersion,
            OrderedExtensions,
            DisabledBundledExtensions,
            PendingPurgeDataExtensions);

    public static ExtensionCatalogState FromDocument(ExtensionCatalogDocument? doc)
    {
        if (doc is null)
            return Empty;

        var extensions = doc.Installed.IsDefaultOrEmpty
            ? ImmutableDictionary<ExtensionId, CatalogExtensionEntry>.Empty
            : doc.Installed.ToImmutableDictionary(static item => item.Id);

        return new ExtensionCatalogState(
            extensions,
            doc.DisabledBundledExtensions,
            doc.PendingPurgeDataExtensions);
    }
}

public sealed record RuntimeActive(DateTimeOffset ActivatedAt);

public sealed record RuntimeInactive
{
    private RuntimeInactive() { }
    public static RuntimeInactive Instance { get; } = new();
}

public sealed record RuntimeIncompatible(string Reason);

public sealed record RuntimeBlocked(string Reason);

public sealed record RuntimeFaulted(string Reason);

public union ExtensionRuntimeState(
    RuntimeActive,
    RuntimeInactive,
    RuntimeIncompatible,
    RuntimeBlocked,
    RuntimeFaulted);

public sealed record PackageUnchanged
{
    private PackageUnchanged() { }
    public static PackageUnchanged Instance { get; } = new();
}

public sealed record PackageStagedInstall
{
    private PackageStagedInstall() { }
    public static PackageStagedInstall Instance { get; } = new();
}

public sealed record PackageStagedReplace(string PreviousVersion);

public sealed record PackageStagedUninstall(bool PurgeData);

public union ExtensionPackageChange(
    PackageUnchanged,
    PackageStagedInstall,
    PackageStagedReplace,
    PackageStagedUninstall);

public sealed record ExtensionRecord(
    ExtensionId Id,
    ExtensionManifest Manifest,
    ExtensionOrigin Origin,
    bool BootEnabled,
    bool IsEnabled,
    DateTimeOffset InstalledAt,
    ExtensionRuntimeState RuntimeState,
    ExtensionPackageChange PackageChange,
    ImmutableHashSet<ResourceScheme> FileSystemSchemes)
{
    public bool IsBundled => Origin is BundledExtensionOrigin;
    public bool IsDevelopmentLink => Origin is LinkedDirectoryOrigin;
    public bool IsRunning => RuntimeState.Value is RuntimeActive;
    public bool IsIncompatible => RuntimeState.Value is RuntimeIncompatible;
    public bool IsBlocked => RuntimeState.Value is RuntimeBlocked;
    public bool IsFaulted => RuntimeState.Value is RuntimeIncompatible or RuntimeBlocked or RuntimeFaulted;
    public bool IsUninstalling => PackageChange.Value is PackageStagedUninstall;
    public bool RequiresRestart =>
        PackageChange.Value is not PackageUnchanged || IsEnabled != BootEnabled;
    public bool HasRevertiblePackageChange => PackageChange.Value is not PackageUnchanged;
    public bool CanUninstall => Origin is PackagedExtensionOrigin && !IsUninstalling;
    public bool CanUnlink => Origin is LinkedDirectoryOrigin && !IsUninstalling;
    public string Version => Manifest.Version;
    public string DisplayName => Manifest.DisplayName;
}

public sealed record ExtensionBootEntry(
    CatalogExtensionEntry Entry,
    ExtensionRuntimeState RuntimeState);

[Equatable]
public sealed partial record ExtensionSystemState(
    ExtensionCatalogState Catalog,
    [property: UnorderedEquality] ImmutableDictionary<ExtensionId, ExtensionRecord> Records)
{
    public static ExtensionSystemState Empty { get; } = new(
        ExtensionCatalogState.Empty,
        ImmutableDictionary<ExtensionId, ExtensionRecord>.Empty);

    [IgnoreEquality]
    public ImmutableDictionary<ExtensionId, CatalogExtensionEntry> Extensions => Catalog.Extensions;

    [IgnoreEquality]
    public ImmutableArray<ExtensionRecord> OrderedRecords =>
        [.. Records.Values
            .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Id.Value, StringComparer.Ordinal)];
}

public sealed record ExtensionStaged(CatalogExtensionEntry Entry, bool OverwroteExisting);
public sealed record ExtensionAlreadyExists(ExtensionManifest Existing, ExtensionManifest Incoming);
public sealed record ExtensionInstallRejected(ExtensionId ExtensionId, string Reason);
public union ExtensionInstallResult(
    ExtensionStaged,
    ExtensionAlreadyExists,
    ExtensionInstallRejected);

public sealed record ExtensionBlockedByDependents(
    ExtensionId ExtensionId,
    ImmutableArray<ExtensionId> Dependents);

public sealed record ExtensionToggled(ExtensionId ExtensionId, bool IsEnabled);
public sealed record ExtensionToggleUnchanged(ExtensionId ExtensionId, bool IsEnabled);
public sealed record ExtensionToggleRejected(ExtensionId ExtensionId, string Reason);
public sealed record ExtensionNotFound(ExtensionId ExtensionId);
public union ExtensionToggleResult(
    ExtensionToggled,
    ExtensionToggleUnchanged,
    ExtensionToggleRejected,
    ExtensionBlockedByDependents,
    ExtensionNotFound);

public sealed record ExtensionUninstalled(ExtensionId ExtensionId, bool PurgeData, bool RemovedImmediately);
public sealed record ExtensionUninstallRejected(ExtensionId ExtensionId, string Reason);
public union ExtensionUninstallResult(
    ExtensionUninstalled,
    ExtensionUninstallRejected,
    ExtensionBlockedByDependents,
    ExtensionNotFound);

public sealed record ExtensionReverted(ExtensionId ExtensionId);
public sealed record ExtensionRevertNothingPending(ExtensionId ExtensionId);
public union ExtensionRevertResult(
    ExtensionReverted,
    ExtensionRevertNothingPending,
    ExtensionNotFound);

public static class ExtensionStateProjector
{
    public static ExtensionSystemState Project(
        ExtensionCatalogState catalog,
        ImmutableDictionary<ExtensionId, ExtensionBootEntry> bootEntries,
        ImmutableDictionary<ExtensionId, BundledExtensionRegistration> bundledById,
        bool sessionStarted)
    {
        var records = ImmutableDictionary.CreateBuilder<ExtensionId, ExtensionRecord>();

        foreach (var bundled in bundledById.Values)
        {
            var id = bundled.Id;
            var targetEnabled = !catalog.DisabledBundledExtensions.Contains(id);
            if (bootEntries.TryGetValue(id, out var boot))
            {
                records[id] = new ExtensionRecord(
                    id,
                    bundled.Manifest,
                    boot.Entry.Origin,
                    BootEnabled: boot.Entry.IsEnabled,
                    IsEnabled: targetEnabled,
                    boot.Entry.InstalledAt,
                    boot.RuntimeState,
                    PackageUnchanged.Instance,
                    bundled.FileSystemSchemes);
            }
            else
            {
                var entry = bundled.ToCatalogEntry(targetEnabled);
                records[id] = new ExtensionRecord(
                    id,
                    bundled.Manifest,
                    entry.Origin,
                    BootEnabled: targetEnabled,
                    IsEnabled: targetEnabled,
                    entry.InstalledAt,
                    RuntimeInactive.Instance,
                    PackageUnchanged.Instance,
                    bundled.FileSystemSchemes);
            }
        }

        foreach (var current in catalog.Extensions.Values)
        {
            if (bundledById.ContainsKey(current.Id))
                continue;

            if (bootEntries.TryGetValue(current.Id, out var boot))
            {
                var packageChange = IsSamePackageSlot(boot.Entry.Origin, current.Origin)
                    ? (ExtensionPackageChange)PackageUnchanged.Instance
                    : new PackageStagedReplace(boot.Entry.Version);

                var schemes = !current.KnownFileSystemSchemes.IsEmpty
                    ? current.KnownFileSystemSchemes
                    : boot.Entry.KnownFileSystemSchemes;

                records[current.Id] = new ExtensionRecord(
                    current.Id,
                    current.Manifest,
                    current.Origin,
                    BootEnabled: boot.Entry.IsEnabled,
                    IsEnabled: current.IsEnabled,
                    current.InstalledAt,
                    boot.RuntimeState,
                    packageChange,
                    schemes);
            }
            else if (sessionStarted)
            {
                records[current.Id] = new ExtensionRecord(
                    current.Id,
                    current.Manifest,
                    current.Origin,
                    BootEnabled: false,
                    IsEnabled: current.IsEnabled,
                    current.InstalledAt,
                    RuntimeInactive.Instance,
                    PackageStagedInstall.Instance,
                    current.KnownFileSystemSchemes);
            }
            else
            {
                records[current.Id] = new ExtensionRecord(
                    current.Id,
                    current.Manifest,
                    current.Origin,
                    BootEnabled: current.IsEnabled,
                    IsEnabled: current.IsEnabled,
                    current.InstalledAt,
                    RuntimeInactive.Instance,
                    PackageUnchanged.Instance,
                    current.KnownFileSystemSchemes);
            }
        }

        foreach (var (id, boot) in bootEntries)
        {
            if (bundledById.ContainsKey(id) || catalog.Extensions.ContainsKey(id))
                continue;

            var purgeData = catalog.PendingPurgeDataExtensions.Contains(id);
            records[id] = new ExtensionRecord(
                id,
                boot.Entry.Manifest,
                boot.Entry.Origin,
                BootEnabled: boot.Entry.IsEnabled,
                IsEnabled: false,
                boot.Entry.InstalledAt,
                boot.RuntimeState,
                new PackageStagedUninstall(purgeData),
                boot.Entry.KnownFileSystemSchemes);
        }

        return new ExtensionSystemState(catalog, records.ToImmutable());
    }

    public static bool IsSamePackageSlot(ExtensionOrigin left, ExtensionOrigin right) => (left, right) switch
    {
        (PackagedExtensionOrigin a, PackagedExtensionOrigin b) =>
            string.Equals(a.StoreRelativePath, b.StoreRelativePath, StringComparison.OrdinalIgnoreCase),
        (LinkedDirectoryOrigin a, LinkedDirectoryOrigin b) =>
            string.Equals(a.DirectoryPath, b.DirectoryPath, StringComparison.OrdinalIgnoreCase) &&
            a.LinkedAt == b.LinkedAt,
        (BundledExtensionOrigin a, BundledExtensionOrigin b) =>
            string.Equals(a.AssemblyName, b.AssemblyName, StringComparison.Ordinal),
        _ => false
    };
}

public static class ExtensionCatalogReducer
{
    public static ExtensionCatalogState PutEntry(
        ExtensionCatalogState state,
        CatalogExtensionEntry entry) =>
        state with
        {
            Extensions = state.Extensions.SetItem(entry.Id, entry),
            PendingPurgeDataExtensions = state.PendingPurgeDataExtensions.Remove(entry.Id)
        };

    public static (ExtensionCatalogState State, bool Changed) SetEnabled(
        ExtensionCatalogState state,
        ExtensionId id,
        bool enabled)
    {
        if (!state.Extensions.TryGetValue(id, out var current) || current.IsEnabled == enabled)
            return (state, false);

        return (state with
        {
            Extensions = state.Extensions.SetItem(id, current with { IsEnabled = enabled })
        }, true);
    }

    public static ExtensionCatalogState SetBundledEnabled(
        ExtensionCatalogState state,
        ExtensionId id,
        bool enabled)
    {
        var nextDisabled = enabled
            ? state.DisabledBundledExtensions.Remove(id)
            : state.DisabledBundledExtensions.Add(id);

        return ReferenceEquals(nextDisabled, state.DisabledBundledExtensions)
            ? state
            : state with { DisabledBundledExtensions = nextDisabled };
    }

    public static (ExtensionCatalogState State, CatalogExtensionEntry? Removed) RemoveEntry(
        ExtensionCatalogState state,
        ExtensionId id,
        bool scheduleDataPurge)
    {
        if (!state.Extensions.TryGetValue(id, out var current))
            return (state, null);

        var nextPurge = scheduleDataPurge
            ? state.PendingPurgeDataExtensions.Add(id)
            : state.PendingPurgeDataExtensions.Remove(id);

        return (state with
        {
            Extensions = state.Extensions.Remove(id),
            PendingPurgeDataExtensions = nextPurge
        }, current);
    }
}
