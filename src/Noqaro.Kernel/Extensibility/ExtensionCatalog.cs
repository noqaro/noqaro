using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Generator.Equals;
using Microsoft.Extensions.DependencyInjection;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using NuGet.Versioning;
using R3;
using Zio;

namespace Noqaro.Kernel.Extensibility;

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
    public ScopedLocalizationKey DisplayName => Manifest.DisplayName;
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
        [.. Extensions.Values.OrderBy(static e => e.Id.Value, StringComparer.Ordinal)];

    public ExtensionCatalogState PutEntry(CatalogExtensionEntry entry) =>
        this with
        {
            Extensions = Extensions.SetItem(entry.Id, entry),
            PendingPurgeDataExtensions = PendingPurgeDataExtensions.Remove(entry.Id)
        };

    public (ExtensionCatalogState State, bool Changed) SetEnabled(ExtensionId id, bool enabled)
    {
        if (!Extensions.TryGetValue(id, out var current) || current.IsEnabled == enabled)
            return (this, false);

        return (this with
        {
            Extensions = Extensions.SetItem(id, current with { IsEnabled = enabled })
        }, true);
    }

    public ExtensionCatalogState SetBundledEnabled(ExtensionId id, bool enabled)
    {
        var nextDisabled = enabled
            ? DisabledBundledExtensions.Remove(id)
            : DisabledBundledExtensions.Add(id);

        return ReferenceEquals(nextDisabled, DisabledBundledExtensions)
            ? this
            : this with { DisabledBundledExtensions = nextDisabled };
    }

    public (ExtensionCatalogState State, CatalogExtensionEntry? Removed) RemoveEntry(
        ExtensionId id,
        bool scheduleDataPurge)
    {
        if (!Extensions.TryGetValue(id, out var current))
            return (this, null);

        var nextPurge = scheduleDataPurge
            ? PendingPurgeDataExtensions.Add(id)
            : PendingPurgeDataExtensions.Remove(id);

        return (this with
        {
            Extensions = Extensions.Remove(id),
            PendingPurgeDataExtensions = nextPurge
        }, current);
    }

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
    public ScopedLocalizationKey DisplayName => Manifest.DisplayName;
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
        [.. Records.Values.OrderBy(static e => e.Id.Value, StringComparer.Ordinal)];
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

public sealed record BundledExtensionRegistration(
    Assembly Assembly,
    LoadedExtensionModule Module)
{
    public ExtensionManifest Manifest => Module.Manifest;
    public ExtensionContributions Contributions => Module.Contributions;
    public ImmutableHashSet<ResourceScheme> FileSystemSchemes { get; } =
        [.. Module.Contributions.FileSystems.Select(static fs => fs.Scheme)];
    public ExtensionId Id => Manifest.Id;

    public CatalogExtensionEntry ToCatalogEntry(bool isEnabled) => new(
        Manifest.Id,
        Manifest,
        new BundledExtensionOrigin(Assembly.GetName().Name ?? Manifest.Id.Value),
        isEnabled,
        DateTimeOffset.MinValue,
        FileSystemSchemes);
}

public sealed record ExtensionHostOptions(
    Assembly BuiltInAssembly,
    ExtensionContributions HostContributedIds,
    ImmutableArray<Assembly> BundledExtensions = default,
    TimeSpan ActivationTimeout = default)
{
    public static readonly TimeSpan DefaultActivationTimeout = TimeSpan.FromSeconds(10);

    public ImmutableArray<Assembly> BundledExtensions { get; init; } =
        BundledExtensions.IsDefault ? [] : BundledExtensions;

    public TimeSpan EffectiveActivationTimeout =>
        ActivationTimeout > TimeSpan.Zero ? ActivationTimeout : DefaultActivationTimeout;
}

public sealed class RuntimeExtensionInfo(
    ExtensionId id,
    string version,
    bool isDevelopmentLink,
    ResourceUri? installUri,
    IExtensionStorage storage,
    ReadOnlyReactiveProperty<string> deviceId,
    ReadOnlyReactiveProperty<bool> globalPrivacyControl) : IExtensionInfo, IDisposable
{
    public ExtensionId Id { get; } = id;
    public string Version { get; } = version;
    public bool IsDevelopmentLink { get; } = isDevelopmentLink;
    public ResourceUri? InstallUri { get; } = installUri;
    public IExtensionStorage Storage { get; } = storage;
    public ReadOnlyReactiveProperty<string> DeviceId { get; } = deviceId;
    public ReadOnlyReactiveProperty<bool> GlobalPrivacyControl { get; } = globalPrivacyControl;

    public void Dispose() => DeviceId.Dispose();
}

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

public sealed record ExtensionBootPlan(
    ImmutableArray<CatalogExtensionEntry> ActivationOrder,
    ImmutableDictionary<ExtensionId, ExtensionBootEntry> ImmediateEntries);

public static class ExtensionActivationPlanner
{
    private sealed class ActivationTieBreaker : IComparer<CatalogExtensionEntry>
    {
        public static ActivationTieBreaker Instance { get; } = new();

        public int Compare(CatalogExtensionEntry? x, CatalogExtensionEntry? y)
        {
            if (ReferenceEquals(x, y))
                return 0;
            if (x is null)
                return -1;
            if (y is null)
                return 1;

            var bundledCmp = y.IsBundled.CompareTo(x.IsBundled);
            return bundledCmp != 0
                ? bundledCmp
                : string.CompareOrdinal(x.Id.Value, y.Id.Value);
        }
    }

    public static ExtensionBootPlan PlanBoot(
        IEnumerable<CatalogExtensionEntry> candidates,
        NuGetVersion hostSdkVersion,
        string? hostPortableRid = null,
        string? hostExactRid = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(hostSdkVersion);

        var allById = new Dictionary<ExtensionId, CatalogExtensionEntry>();
        foreach (var entry in candidates)
            allById[entry.Id] = entry;

        var immediate = ImmutableDictionary.CreateBuilder<ExtensionId, ExtensionBootEntry>();
        var surviving = new Dictionary<ExtensionId, CatalogExtensionEntry>();

        foreach (var entry in allById.Values)
        {
            if (!entry.IsEnabled)
            {
                immediate[entry.Id] = new ExtensionBootEntry(entry, RuntimeInactive.Instance);
                continue;
            }

            var compat = ExtensionCompatibilityEvaluator.Evaluate(
                entry.Manifest,
                hostSdkVersion,
                hostPortableRid,
                hostExactRid);

            switch (compat)
            {
                case CompatibleExtension:
                    surviving[entry.Id] = entry;
                    break;

                case IncompatibleSdkVersion or IncompatiblePlatform:
                    immediate[entry.Id] = new ExtensionBootEntry(
                        entry,
                        new RuntimeIncompatible(ExtensionCompatibilityEvaluator.DescribeFailure(compat)));
                    break;

                case InvalidExtensionManifest invalid:
                    immediate[entry.Id] = new ExtensionBootEntry(
                        entry,
                        new RuntimeFaulted(invalid.Reason));
                    break;
            }
        }

        bool prunedAny;
        do
        {
            prunedAny = false;
            var toPrune = new List<(CatalogExtensionEntry Entry, string Reason)>();

            foreach (var entry in surviving.Values)
            {
                List<string>? unmetReasons = null;
                foreach (var dep in entry.Manifest.Dependencies)
                {
                    if (surviving.ContainsKey(dep.Id))
                        continue;

                    unmetReasons ??= [];
                    if (!allById.TryGetValue(dep.Id, out var target))
                        unmetReasons.Add($"Required extension '{dep.Id}' is not installed.");
                    else if (!target.IsEnabled)
                        unmetReasons.Add($"Required extension '{dep.Id}' is disabled.");
                    else
                        unmetReasons.Add($"Required extension '{dep.Id}' is unavailable.");
                }

                if (unmetReasons is { Count: > 0 })
                    toPrune.Add((entry, string.Join(" ", unmetReasons)));
            }

            foreach (var (entry, reason) in toPrune)
            {
                surviving.Remove(entry.Id);
                immediate[entry.Id] = new ExtensionBootEntry(entry, new RuntimeBlocked(reason));
                prunedAny = true;
            }
        }
        while (prunedAny);

        var inDegree = new Dictionary<ExtensionId, int>(surviving.Count);
        var dependents = new Dictionary<ExtensionId, List<ExtensionId>>(surviving.Count);

        foreach (var id in surviving.Keys)
        {
            inDegree[id] = 0;
            dependents[id] = [];
        }

        foreach (var entry in surviving.Values)
        {
            var uniqueDeps = new HashSet<ExtensionId>();
            foreach (var dep in entry.Manifest.Dependencies)
            {
                if (uniqueDeps.Add(dep.Id))
                {
                    inDegree[entry.Id]++;
                    dependents[dep.Id].Add(entry.Id);
                }
            }
        }

        var ready = new SortedSet<CatalogExtensionEntry>(ActivationTieBreaker.Instance);
        foreach (var (id, deg) in inDegree)
        {
            if (deg == 0)
                ready.Add(surviving[id]);
        }

        var activationOrder = ImmutableArray.CreateBuilder<CatalogExtensionEntry>(surviving.Count);
        while (ready.Count > 0)
        {
            var next = ready.Min!;
            ready.Remove(next);
            activationOrder.Add(next);

            foreach (var dependentId in dependents[next.Id])
            {
                var remaining = --inDegree[dependentId];
                if (remaining == 0)
                    ready.Add(surviving[dependentId]);
            }
        }

        if (activationOrder.Count < surviving.Count)
        {
            var scheduled = activationOrder.Select(static e => e.Id).ToHashSet();
            foreach (var entry in surviving.Values.OrderBy(static e => e.Id.Value, StringComparer.Ordinal))
            {
                if (scheduled.Contains(entry.Id))
                    continue;

                var cycleDeps = entry.Manifest.Dependencies
                    .Select(static d => d.Id)
                    .Where(id => !scheduled.Contains(id))
                    .Select(static id => id.Value);
                immediate[entry.Id] = new ExtensionBootEntry(
                    entry,
                    new RuntimeBlocked($"Circular dependency detected involving '{entry.Id}' ({string.Join(", ", cycleDeps)})."));
            }
        }

        return new ExtensionBootPlan(activationOrder.ToImmutable(), immediate.ToImmutable());
    }

    public static ImmutableArray<ExtensionId> FindEnabledTransitiveDependents(
        ExtensionId targetId,
        IEnumerable<(ExtensionId Id, bool IsEnabled, ImmutableArray<ExtensionDependency> Dependencies)> extensions)
    {
        ArgumentNullException.ThrowIfNull(extensions);

        var reverseEdges = new Dictionary<ExtensionId, List<ExtensionId>>();
        foreach (var (id, isEnabled, deps) in extensions)
        {
            if (!isEnabled || id == targetId || deps.IsDefaultOrEmpty)
                continue;

            foreach (var dep in deps)
            {
                if (!reverseEdges.TryGetValue(dep.Id, out var list))
                {
                    list = [];
                    reverseEdges[dep.Id] = list;
                }

                list.Add(id);
            }
        }

        if (!reverseEdges.ContainsKey(targetId))
            return [];

        var visited = new HashSet<ExtensionId>();
        var queue = new Queue<ExtensionId>();
        queue.Enqueue(targetId);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!reverseEdges.TryGetValue(current, out var directDependents))
                continue;

            foreach (var depId in directDependents)
            {
                if (depId != targetId && visited.Add(depId))
                    queue.Enqueue(depId);
            }
        }

        return [.. visited.OrderBy(static id => id.Value, StringComparer.Ordinal)];
    }

    public static ImmutableArray<ExtensionId> FindUnmetDependencies(
        ExtensionManifest manifest,
        Func<ExtensionId, bool> isInstalledAndEnabled)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(isInstalledAndEnabled);

        if (manifest.Dependencies.IsDefaultOrEmpty)
            return [];

        var missing = ImmutableArray.CreateBuilder<ExtensionId>();
        foreach (var dep in manifest.Dependencies)
        {
            if (!isInstalledAndEnabled(dep.Id))
                missing.Add(dep.Id);
        }

        return missing.ToImmutable();
    }
}

public sealed class LoadedExtensionModule(
    ExtensionManifest manifest,
    ExtensionContributions contributions,
    IReadOnlyList<SettingDefinition> settings,
    IReadOnlyList<CommandRegistration> commands,
    IReadOnlyList<ToolWindowRegistration> toolWindows,
    IReadOnlyList<ViewTabRegistration> viewTabs,
    IReadOnlyList<ContextualToolWindowRegistration> contextualToolWindows,
    IReadOnlyList<SettingsPageRegistration> settingsPages,
    IReadOnlyList<DocumentRegistration> documents,
    IReadOnlyList<EditorRegistration> editors,
    IReadOnlyList<FileSystemRegistration> fileSystems,
    IReadOnlyList<UriHandlerRegistration> uriHandlers,
    IReadOnlyList<AccountProviderRegistration> accountProviders,
    IReadOnlyList<ProfferedRpcRegistration> profferedRpcServices,
    Action<IServiceCollection> configureServices)
{
    public ExtensionManifest Manifest => manifest;
    public ExtensionContributions Contributions => contributions;
    public IReadOnlyList<SettingDefinition> Settings => settings;
    public IReadOnlyList<CommandRegistration> Commands => commands;
    public IReadOnlyList<ToolWindowRegistration> ToolWindows => toolWindows;
    public IReadOnlyList<ViewTabRegistration> ViewTabs => viewTabs;
    public IReadOnlyList<ContextualToolWindowRegistration> ContextualToolWindows => contextualToolWindows;
    public IReadOnlyList<SettingsPageRegistration> SettingsPages => settingsPages;
    public IReadOnlyList<DocumentRegistration> Documents => documents;
    public IReadOnlyList<EditorRegistration> Editors => editors;
    public IReadOnlyList<FileSystemRegistration> FileSystems => fileSystems;
    public IReadOnlyList<UriHandlerRegistration> UriHandlers => uriHandlers;
    public IReadOnlyList<AccountProviderRegistration> AccountProviders => accountProviders;
    public IReadOnlyList<ProfferedRpcRegistration> ProfferedRpcServices => profferedRpcServices;

    public void Configure(IServiceCollection services) => configureServices(services);
}

internal static class ExtensionModuleLoader
{
    public static LoadedExtensionModule? TryBuild(Assembly assembly)
    {
        Type? extensionType = null;
        ExtensionAttribute? extAttr = null;

        foreach (var type in assembly.GetTypes())
        {
            if (type.IsAbstract || type.IsInterface || !typeof(NoqaroExtension).IsAssignableFrom(type))
                continue;

            var attr = type.GetCustomAttribute<ExtensionAttribute>();
            if (attr is null)
                continue;

            extensionType = type;
            extAttr = attr;
            break;
        }

        if (extensionType is null || extAttr is null)
            return null;

        return BuildModule(assembly, extensionType, extAttr);
    }

    private static LoadedExtensionModule BuildModule(Assembly assembly, Type extensionType, ExtensionAttribute attr)
    {
        if (!ContributionValidation.TryNormalizeSingleLineText(attr.Publisher, ContributionValidation.MaxShortMetadataLength, out var cleanPublisher))
            throw new InvalidDataException($"Extension '{attr.Id}' must declare a non-empty Publisher.");
        if (!ContributionValidation.TryNormalizeSingleLineText(attr.License, ContributionValidation.MaxShortMetadataLength, out var cleanLicense))
            throw new InvalidDataException($"Extension '{attr.Id}' must declare a non-empty License.");
        if (!ContributionValidation.TryNormalizeSingleLineText(attr.Support, ContributionValidation.MaxSupportLength, out var cleanSupport))
            throw new InvalidDataException($"Extension '{attr.Id}' must declare a non-empty Support contact.");

        var extension = (NoqaroExtension)Activator.CreateInstance(extensionType)!;
        var builder = new ExtensionBuilder(attr.Id);
        extension.Configure(builder);

        var version = ExtractRuntimeAssemblyVersion(assembly);
        var qualifiedDisplayName = new ScopedLocalizationKey(attr.Id, attr.DisplayName);
        ScopedLocalizationKey? qualifiedDescription = attr.Description is not null
            ? new ScopedLocalizationKey(attr.Id, attr.Description)
            : null;

        var seenRelated = new HashSet<ExtensionId>();
        var dependencies = ImmutableArray.CreateBuilder<ExtensionDependency>();
        foreach (var depAttr in extensionType.GetCustomAttributes<ExtensionDependencyAttribute>(inherit: false))
        {
            if (depAttr.Id == attr.Id)
                throw new InvalidDataException($"Extension '{attr.Id}' cannot depend on itself.");
            if (!seenRelated.Add(depAttr.Id))
                throw new InvalidDataException($"Extension '{attr.Id}' declares duplicate dependency or recommendation '{depAttr.Id}'.");
            dependencies.Add(new ExtensionDependency(depAttr.Id, new ScopedLocalizationKey(attr.Id, depAttr.Reason)));
        }

        var recommendations = ImmutableArray.CreateBuilder<ExtensionRecommendation>();
        foreach (var recAttr in extensionType.GetCustomAttributes<ExtensionRecommendationAttribute>(inherit: false))
        {
            if (recAttr.Id == attr.Id)
                throw new InvalidDataException($"Extension '{attr.Id}' cannot recommend itself.");
            if (!seenRelated.Add(recAttr.Id))
                throw new InvalidDataException($"Extension '{attr.Id}' declares duplicate dependency or recommendation '{recAttr.Id}'.");
            recommendations.Add(new ExtensionRecommendation(recAttr.Id, new ScopedLocalizationKey(attr.Id, recAttr.Reason)));
        }

        var manifest = new ExtensionManifest(
            SchemaVersion: ExtensionManifest.CurrentSchemaVersion,
            Id: attr.Id,
            Version: version,
            DisplayName: qualifiedDisplayName,
            Publisher: cleanPublisher,
            License: cleanLicense,
            Support: cleanSupport,
            SdkRange: HostContract.DefaultSdkRange,
            EntryAssembly: $"{assembly.GetName().Name}.dll",
            EntryPointType: extensionType.FullName!,
            Description: qualifiedDescription,
            HomepageUrl: attr.HomepageUrl,
            ReadmeRelativePath: attr.ReadmePath,
            TermsRelativePath: attr.TermsPath,
            IconRelativePath: attr.IconPath,
            ChangelogRelativePath: attr.ChangelogPath,
            Dependencies: dependencies.ToImmutable(),
            Recommendations: recommendations.ToImmutable());

        var contributions = BuildContributions(builder);

        return new LoadedExtensionModule(
            manifest,
            contributions,
            [.. builder.RegisteredSettings],
            [.. builder.RegisteredCommands],
            [.. builder.RegisteredToolWindows],
            [.. builder.RegisteredViewTabs],
            [.. builder.RegisteredContextualToolWindows],
            [.. builder.RegisteredSettingsPages],
            [.. builder.RegisteredDocuments],
            [.. builder.RegisteredEditors],
            [.. builder.RegisteredFileSystems],
            [.. builder.RegisteredUriHandlers],
            [.. builder.RegisteredAccountProviders],
            [.. builder.RegisteredProfferedRpcServices],
            builder.CopyServicesTo);
    }

    private static string ExtractRuntimeAssemblyVersion(Assembly assembly)
    {
        var infoVer = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            var trimmed = infoVer.Trim();
            var plus = trimmed.IndexOf('+');
            if (plus > 0)
                trimmed = trimmed[..plus];
            if (trimmed.Length > 0)
                return trimmed;
        }

        var asmVer = assembly.GetName().Version;
        return asmVer is not null
            ? $"{asmVer.Major}.{asmVer.Minor}.{Math.Max(0, asmVer.Build)}"
            : "0.1.0";
    }

    private static ExtensionContributions BuildContributions(ExtensionBuilder builder)
    {
        var owner = builder.ExtensionId;

        var commands = builder.RegisteredCommands.Select(c => new CommandDescriptor(
            c.Id,
            new ScopedLocalizationKey(owner, c.Title),
            c.Description is { } desc ? new ScopedLocalizationKey(owner, desc) : null,
            c.Icon,
            c.Order,
            c.KeyBindings,
            c.Scope)).ToImmutableArray();

        var toolWindows = builder.RegisteredToolWindows.Select(tw => new ToolWindowDescriptor(
            tw.Id,
            new ScopedLocalizationKey(owner, tw.Title),
            tw.Location,
            tw.Icon,
            tw.Order,
            tw.IsVisibleByDefault,
            tw.Description is { } desc ? new ScopedLocalizationKey(owner, desc) : null)).ToImmutableArray();

        var viewTabs = builder.RegisteredViewTabs.Select(vt => new ViewTabDescriptor(
            vt.Id,
            new ScopedLocalizationKey(owner, vt.Title),
            vt.Icon)).ToImmutableArray();

        var contextualToolWindows = builder.RegisteredContextualToolWindows.Select(ct => new ContextualToolWindowDescriptor(
            ct.Id,
            new ScopedLocalizationKey(owner, ct.Title),
            ct.Icon,
            ct.Order)).ToImmutableArray();

        var documents = builder.RegisteredDocuments.Select(d => new DocumentModelDescriptor(
            d.Id,
            new ScopedLocalizationKey(owner, d.DisplayName))).ToImmutableArray();

        var editors = builder.RegisteredEditors.Select(e => new EditorDescriptor(
            e.Id,
            e.ModelId,
            new ScopedLocalizationKey(owner, e.DisplayName),
            e.SupportsConcurrentEditors,
            e.Icon)).ToImmutableArray();

        var associations = builder.RegisteredEditors
            .SelectMany(static e => e.FileAssociations.Select(p => new DocumentAssociationDescriptor(e.Id, p)))
            .ToImmutableArray();

        var fileSystems = builder.RegisteredFileSystems.Select(fs => new FileSystemDescriptor(
            fs.Scheme,
            new ScopedLocalizationKey(owner, fs.DisplayName),
            fs.Icon)).ToImmutableArray();

        var settings = builder.RegisteredSettings.Select(static s => new SettingDescriptor(s.Id)).ToImmutableArray();

        var settingsPages = builder.RegisteredSettingsPages.Select(p => new SettingsPageDescriptor(
            p.Id,
            new ScopedLocalizationKey(owner, p.Title),
            new ScopedLocalizationKey(owner, p.Description),
            p.Layout,
            p.Order)).ToImmutableArray();

        var accountProviders = builder.RegisteredAccountProviders.Select(a => new AccountProviderDescriptor(
            a.Id,
            new ScopedLocalizationKey(owner, a.DisplayName),
            a.SupportsMultipleAccounts,
            a.Icon)).ToImmutableArray();

        var brokeredServices = builder.RegisteredProfferedRpcServices.Select(static s => new BrokeredServiceSummary(
            s.Moniker.Id, s.Moniker.Version ?? new Version(1, 0), s.Description)).ToImmutableArray();

        return new ExtensionContributions(
            commands,
            toolWindows,
            editors,
            documents,
            associations,
            fileSystems,
            settings,
            settingsPages,
            HasUriHandler: builder.RegisteredUriHandlers.Count > 0,
            ViewTabs: viewTabs,
            AccountProviders: accountProviders,
            ContextualToolWindows: contextualToolWindows,
            BrokeredServices: brokeredServices);
    }
}

public sealed class ExtensionCatalogStore(AppHome home) : IDisposable
{
    private static readonly UPath CatalogPath = UPath.Root / AppHomeLayout.ExtensionCatalogFileName;
    private const string LockFileName = AppHomeLayout.RegistryLockFileName;

    private readonly AppHome _home = home;
    private readonly AsyncLock _ioLock = new();
    private int _disposed;

    public async Task<ExtensionCatalogState> LoadAsync(CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
            return await LoadFromDiskAsync(_home, cancellationToken).ConfigureAwait(false);
    }

    public Task<TResult> MutateAsync<TResult>(
        Func<ExtensionCatalogState, (ExtensionCatalogState Persisted, TResult Result, bool Persist)> transform,
        CancellationToken cancellationToken = default) =>
        MutateAsync(current => Task.FromResult(transform(current)), cancellationToken);

    public async Task<TResult> MutateAsync<TResult>(
        Func<ExtensionCatalogState, Task<(ExtensionCatalogState Persisted, TResult Result, bool Persist)>> transform,
        CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            using var fileLock = AcquireFileLock();
            var current = await LoadFromDiskAsync(_home, cancellationToken).ConfigureAwait(false);
            var (persisted, result, persist) = await transform(current).ConfigureAwait(false);
            if (persist)
                await SaveToDiskAsync(persisted, cancellationToken).ConfigureAwait(false);

            return result;
        }
    }

    private static async Task<ExtensionCatalogState> LoadFromDiskAsync(AppHome home, CancellationToken ct)
    {
        var text = await AppHome.ReadTextIfExistsAsync(home.Extensions, CatalogPath, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text))
            return ExtensionCatalogState.Empty;

        var doc = JsonSerializer.Deserialize<ExtensionCatalogDocument>(text, ExtensionManifestJson.Options);
        return ExtensionCatalogState.FromDocument(doc);
    }

    private async Task SaveToDiskAsync(ExtensionCatalogState state, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(state.ToDocument(), ExtensionManifestJson.Options) + Environment.NewLine;
        await AppHome.WriteTextAtomicallyAsync(_home.Extensions, CatalogPath, json, ct).ConfigureAwait(false);
    }

    private FileStream? AcquireFileLock()
    {
        var physical = _home.ToPhysicalPath(AppHomeLayout.ExtensionsZone, new UPath(LockFileName));
        if (physical is null)
            return null;

        Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
        return new FileStream(physical, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _ioLock.Dispose();
    }
}
