using System.Collections.Immutable;
using System.Reflection;
using Noqaro.Extensibility;
using Noqaro.Kernel.Localization;
using R3;

namespace Noqaro.Kernel.Extensibility;

public sealed class ExtensionRegistry : IDisposable
{
    private readonly AppHome _home;
    private readonly ProductIdentity _product;
    private readonly ExtensionHostOptions _options;
    private readonly ImmutableDictionary<ExtensionId, BundledExtensionRegistration> _bundledById;
    private readonly StateStore<ExtensionSystemState> _stateStore = new(ExtensionSystemState.Empty);
    private readonly Lock _stateGate = new();

    private ImmutableDictionary<ExtensionId, ExtensionBootEntry> _bootEntries =
        ImmutableDictionary<ExtensionId, ExtensionBootEntry>.Empty;
    private ExtensionCatalogState _catalog = ExtensionCatalogState.Empty;
    private bool _started;
    private int _disposed;

    public ExtensionRegistry(
        AppHome home,
        ProductIdentity product,
        ExtensionHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(options);

        _home = home;
        _product = product;
        _options = options;
        _bundledById = BuildBundledMap(options.BundledExtensions, options.BuiltInAssembly);
        Packages = new ExtensionPackageStore(home);
        CatalogStore = new ExtensionCatalogStore(home);
        PublishSnapshot();
    }

    public static ExtensionRegistry CreateOffline(
        AppHome home,
        Assembly builtInAssembly,
        ExtensionContributions hostContributedIds,
        ProductIdentity product,
        IEnumerable<Assembly>? bundledExtensions = null) =>
        new(
            home,
            product,
            new ExtensionHostOptions(
                builtInAssembly,
                hostContributedIds,
                bundledExtensions is null ? [] : [.. bundledExtensions]));

    internal AppHome Home => _home;
    internal ProductIdentity Product => _product;
    internal ExtensionHostOptions Options => _options;
    internal ImmutableDictionary<ExtensionId, BundledExtensionRegistration> BundledById => _bundledById;

    internal ExtensionCatalogState Catalog
    {
        get
        {
            lock (_stateGate)
                return _catalog;
        }
    }

    internal ImmutableDictionary<ExtensionId, ExtensionBootEntry> BootEntries
    {
        get
        {
            lock (_stateGate)
                return _bootEntries;
        }
    }

    public ExtensionPackageStore Packages { get; }
    public ExtensionCatalogStore CatalogStore { get; }
    public ExtensionSystemState Current => _stateStore.Current;
    public ReadOnlyReactiveProperty<ExtensionSystemState> State => _stateStore.State;

    public int FaultedExtensionCount
    {
        get
        {
            var count = 0;
            foreach (var record in Current.Records.Values)
            {
                if (record.IsFaulted)
                    count++;
            }
            return count;
        }
    }

    public bool HasPendingRestart
    {
        get
        {
            foreach (var record in Current.Records.Values)
            {
                if (record.RequiresRestart)
                    return true;
            }
            return false;
        }
    }

    public ExtensionRecord? TryGetRecord(ExtensionId id) =>
        Current.Records.GetValueOrDefault(id);

    public ScopedLocalizationKey? TryGetDisplayNameKey(ExtensionId id)
    {
        if (id == HostContract.WorkbenchOwner)
            return HostContract.WorkbenchDisplayName;

        return Current.Records.TryGetValue(id, out var ext) && ext.DisplayName.IsInitialized
            ? ext.DisplayName
            : null;
    }

    public string ResolveDisplayName(ExtensionId id, ILocalization localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        return TryGetDisplayNameKey(id) is { } key
            ? localization[key]
            : (id.IsInitialized ? id.Value : string.Empty);
    }

    public (ExtensionId? ProviderId, bool IsInstalledDisabled) ResolveSchemeProvider(ResourceScheme scheme)
    {
        foreach (var ext in Current.OrderedRecords)
        {
            if (ext.FileSystemSchemes.Contains(scheme))
                return (ext.Id, !ext.IsRunning);
        }

        return (null, false);
    }

    public string? GetExtensionDataDirectory(ExtensionId id) =>
        _home.GetExtensionDataPhysicalDirectory(id);

    public string? TryReadReadme(ExtensionRecord entry) =>
        entry.IsBundled
            ? TryReadBundledMarkdown(entry.Id, entry.Manifest.ReadmeRelativePath)
            : Packages.TryReadReadme(entry.Manifest, entry.Origin);

    public string? TryReadChangelog(ExtensionRecord entry) =>
        entry.IsBundled
            ? TryReadBundledMarkdown(entry.Id, entry.Manifest.ChangelogRelativePath)
            : Packages.TryReadChangelog(entry.Manifest, entry.Origin);

    public string? TryReadTerms(ExtensionRecord entry) =>
        entry.IsBundled
            ? TryReadBundledMarkdown(entry.Id, entry.Manifest.TermsRelativePath)
            : Packages.TryReadTerms(entry.Manifest, entry.Origin);

    public IconSource TryReadIconSource(ExtensionRecord entry)
    {
        var rawSvg = entry.IsBundled
            ? (_bundledById.TryGetValue(entry.Id, out var bundled)
                ? ExtensionRuntime.TryReadBundledIconSvg(bundled.Assembly, entry.Manifest.IconRelativePath)
                : null)
            : Packages.TryReadIconSvg(entry.Manifest, entry.Origin);

        return rawSvg is not null ? new SvgIcon(rawSvg) : IntellijIcons.Nodes.Plugin;
    }

    internal void UpdateCatalog(ExtensionCatalogState catalog, bool publish = true)
    {
        lock (_stateGate)
            _catalog = catalog;

        if (publish)
            PublishSnapshot();
    }

    internal void CommitBootSession(
        ExtensionCatalogState catalog,
        ImmutableDictionary<ExtensionId, ExtensionBootEntry> bootEntries)
    {
        lock (_stateGate)
        {
            _catalog = catalog;
            _bootEntries = bootEntries;
            _started = true;
        }

        PublishSnapshot();
    }

    internal void PublishSnapshot()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        ExtensionCatalogState catalog;
        ImmutableDictionary<ExtensionId, ExtensionBootEntry> bootEntries;
        bool started;
        lock (_stateGate)
        {
            catalog = _catalog;
            bootEntries = _bootEntries;
            started = _started;
        }

        var projected = ExtensionStateProjector.Project(catalog, bootEntries, _bundledById, started);
        _stateStore.Update(_ => projected);
    }

    internal ExtensionManifest? TryFindExistingSlotManifest(ExtensionCatalogState catalog, ExtensionId id)
    {
        if (catalog.Extensions.TryGetValue(id, out var current))
            return current.Manifest;

        return BootEntries.TryGetValue(id, out var boot) ? boot.Entry.Manifest : null;
    }

    internal bool IsBootOrigin(ExtensionId id, ExtensionOrigin origin) =>
        BootEntries.TryGetValue(id, out var boot) &&
        ExtensionStateProjector.IsSamePackageSlot(boot.Entry.Origin, origin);

    internal IEnumerable<CatalogExtensionEntry> EnumerateOrderedBootCandidates(ExtensionCatalogState catalog)
    {
        foreach (var bundled in _bundledById.Values.OrderBy(static b => b.Id.Value, StringComparer.Ordinal))
            yield return bundled.ToCatalogEntry(!catalog.DisabledBundledExtensions.Contains(bundled.Id));

        foreach (var ext in catalog.OrderedExtensions)
        {
            if (!_bundledById.ContainsKey(ext.Id))
                yield return ext;
        }
    }

    private string? TryReadBundledMarkdown(ExtensionId id, string? relativePath) =>
        _bundledById.TryGetValue(id, out var bundled)
            ? ExtensionRuntime.TryReadBundledMarkdown(bundled.Assembly, relativePath)
            : null;

    private static ImmutableDictionary<ExtensionId, BundledExtensionRegistration> BuildBundledMap(
        ImmutableArray<Assembly> assemblies,
        Assembly hostAssembly)
    {
        if (assemblies.IsDefaultOrEmpty)
            return ImmutableDictionary<ExtensionId, BundledExtensionRegistration>.Empty;

        var builder = ImmutableDictionary.CreateBuilder<ExtensionId, BundledExtensionRegistration>();
        foreach (var assembly in assemblies.Distinct())
        {
            if (assembly == hostAssembly)
                continue;

            var module = ContributionRegistration.TryGetModule(assembly)
                ?? throw new InvalidOperationException(
                    $"Bundled extension assembly '{assembly.GetName().Name}' does not expose an extension module.");
            var manifest = module.Manifest;
            if (manifest.Id == HostContract.WorkbenchOwner)
                continue;

            if (builder.ContainsKey(manifest.Id))
            {
                throw new InvalidOperationException(
                    $"Duplicate bundled extension ID '{manifest.Id.Value}' declared by assembly '{assembly.GetName().Name}'.");
            }

            builder[manifest.Id] = new BundledExtensionRegistration(assembly, module);
        }

        return builder.ToImmutable();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _stateStore.Dispose();
        CatalogStore.Dispose();
    }
}
