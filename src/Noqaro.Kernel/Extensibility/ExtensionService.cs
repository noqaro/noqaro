using System.Collections.Immutable;
using System.Reflection;
using Noqaro.Extensibility;
using R3;
using Zio;

namespace Noqaro.Kernel.Extensibility;

public sealed class ExtensionService : IAsyncDisposable, IDisposable
{
    private readonly ExtensionRegistry _registry;
    private readonly bool _ownsRegistry;
    private readonly ExtensionHostServices? _services;
    private readonly AsyncLock _lifecycleLock = new();
    private readonly ExtensionRuntime _runtime;

    private bool _started;
    private int _disposed;

    public ExtensionService(
        ExtensionRegistry registry,
        ExtensionHostServices? services = null)
        : this(registry, services, ownsRegistry: false)
    {
    }

    public ExtensionService(
        AppHome home,
        ProductIdentity product,
        ExtensionHostOptions options,
        ExtensionHostServices? services = null)
        : this(new ExtensionRegistry(home, product, options), services, ownsRegistry: true)
    {
    }

    private ExtensionService(
        ExtensionRegistry registry,
        ExtensionHostServices? services,
        bool ownsRegistry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
        _services = services;
        _ownsRegistry = ownsRegistry;
        _runtime = new ExtensionRuntime(
            registry.Home,
            registry.Product,
            registry.Options,
            registry.Packages,
            services,
            registry.BundledById);
    }

    public static ExtensionService CreateOffline(
        AppHome home,
        Assembly builtInAssembly,
        ExtensionContributions hostContributedIds,
        ProductIdentity product,
        IEnumerable<Assembly>? bundledExtensions = null) =>
        new(
            ExtensionRegistry.CreateOffline(home, builtInAssembly, hostContributedIds, product, bundledExtensions),
            services: null,
            ownsRegistry: true);

    public ExtensionRegistry Registry => _registry;
    public ExtensionPackageStore Packages => _registry.Packages;
    public ExtensionCatalogStore CatalogStore => _registry.CatalogStore;
    public ExtensionSystemState Current => _registry.Current;
    public ReadOnlyReactiveProperty<ExtensionSystemState> State => _registry.State;
    public int ActiveExtensionCount => _runtime.ActiveCount;
    public int FaultedExtensionCount => _registry.FaultedExtensionCount;
    public bool HasPendingRestart => _registry.HasPendingRestart;

    public bool IsActive(ExtensionId id) => _runtime.IsActive(id);
    public ExtensionRecord? TryGetRecord(ExtensionId id) => _registry.TryGetRecord(id);
    public ScopedLocalizationKey? TryGetDisplayNameKey(ExtensionId id) => _registry.TryGetDisplayNameKey(id);
    public string ResolveDisplayName(ExtensionId id, ILocalization localization) => _registry.ResolveDisplayName(id, localization);
    public (ExtensionId? ProviderId, bool IsInstalledDisabled) ResolveSchemeProvider(ResourceScheme scheme) => _registry.ResolveSchemeProvider(scheme);
    public string? GetExtensionDataDirectory(ExtensionId id) => _registry.GetExtensionDataDirectory(id);
    public string? TryReadReadme(ExtensionRecord entry) => _registry.TryReadReadme(entry);
    public string? TryReadChangelog(ExtensionRecord entry) => _registry.TryReadChangelog(entry);
    public string? TryReadTerms(ExtensionRecord entry) => _registry.TryReadTerms(entry);
    public IconSource TryReadIconSource(ExtensionRecord entry) => _registry.TryReadIconSource(entry);

    public async Task<ImmutableArray<(ExtensionId Id, Exception Error)>> StartAsync(CancellationToken cancellationToken = default)
    {
        using (await _lifecycleLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            if (_started)
                throw new InvalidOperationException("ExtensionService has already started.");

            _runtime.CleanupStaleDevShadows();
            var catalog = await SettleStartupCleanupAndGcLockedAsync(cancellationToken).ConfigureAwait(false);
            catalog = await RefreshLinkedManifestsLockedAsync(catalog, cancellationToken).ConfigureAwait(false);

            var failures = ImmutableArray.CreateBuilder<(ExtensionId Id, Exception Error)>();
            var bootBuilder = ImmutableDictionary.CreateBuilder<ExtensionId, ExtensionBootEntry>();
            var allEntries = _registry.EnumerateOrderedBootCandidates(catalog).ToArray();

            if (_services is null)
            {
                foreach (var entry in allEntries)
                    bootBuilder[entry.Id] = new ExtensionBootEntry(entry, RuntimeInactive.Instance);

                _runtime.FreezeSession();
                _started = true;
                _registry.CommitBootSession(catalog, bootBuilder.ToImmutable());
                return failures.ToImmutable();
            }

            var plan = ExtensionActivationPlanner.PlanBoot(allEntries, HostContract.SdkVersion);
            foreach (var (id, immediate) in plan.ImmediateEntries)
            {
                bootBuilder[id] = immediate;
                var failureReason = immediate.RuntimeState switch
                {
                    RuntimeIncompatible inc => inc.Reason,
                    RuntimeBlocked blk => blk.Reason,
                    RuntimeFaulted flt => flt.Reason,
                    RuntimeActive or RuntimeInactive => null
                };
                if (failureReason is not null)
                    failures.Add((id, new InvalidOperationException(failureReason)));
            }

            var updatedSchemes = new Dictionary<ExtensionId, ImmutableHashSet<ResourceScheme>>();

            using (_services.Localization.BeginBatchUpdate())
            {
                foreach (var immediate in plan.ImmediateEntries.Values)
                {
                    var bundledAsm = _registry.BundledById.TryGetValue(immediate.Entry.Id, out var b) ? b.Assembly : null;
                    ExtensionRuntime.MountInactiveLocales(_services.Localization, Packages, immediate.Entry, bundledAsm);
                }

                foreach (var entry in plan.ActivationOrder)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var failedUpstream = entry.Manifest.Dependencies
                        .Select(static d => d.Id)
                        .Where(depId => !_runtime.IsActive(depId))
                        .ToArray();
                    if (failedUpstream.Length > 0)
                    {
                        var bundledAsm = _registry.BundledById.TryGetValue(entry.Id, out var b) ? b.Assembly : null;
                        ExtensionRuntime.MountInactiveLocales(_services.Localization, Packages, entry, bundledAsm);
                        var reason = $"Required extension '{string.Join(", ", failedUpstream.Select(static d => d.Value))}' failed to start.";
                        bootBuilder[entry.Id] = new ExtensionBootEntry(entry, new RuntimeBlocked(reason));
                        failures.Add((entry.Id, new InvalidOperationException(reason)));
                        continue;
                    }

                    var activationResult = await _runtime.ActivateAtBootAsync(entry, cancellationToken).ConfigureAwait(false);
                    switch (activationResult)
                    {
                        case BootActivationSucceeded ok:
                            var schemes = ok.Contributions.FileSystems.Select(static fs => fs.Scheme).ToImmutableHashSet();
                            var enriched = entry with { KnownFileSystemSchemes = schemes };
                            bootBuilder[entry.Id] = new ExtensionBootEntry(enriched, new RuntimeActive(ok.ActivatedAt));
                            if (!entry.IsBundled && !entry.KnownFileSystemSchemes.SetEquals(schemes))
                                updatedSchemes[entry.Id] = schemes;
                            break;

                        case BootActivationFaulted faulted:
                            var bundledAsm = _registry.BundledById.TryGetValue(entry.Id, out var b) ? b.Assembly : null;
                            ExtensionRuntime.MountInactiveLocales(_services.Localization, Packages, entry, bundledAsm);
                            bootBuilder[entry.Id] = new ExtensionBootEntry(entry, new RuntimeFaulted(faulted.Message));
                            failures.Add((entry.Id, faulted.Error));
                            break;
                    }
                }
            }

            if (updatedSchemes.Count > 0)
            {
                await CatalogStore.MutateAsync(
                    current =>
                    {
                        var map = current.Extensions;
                        var changed = false;
                        foreach (var (id, schemes) in updatedSchemes)
                        {
                            if (map.TryGetValue(id, out var existing) && !existing.KnownFileSystemSchemes.SetEquals(schemes))
                            {
                                map = map.SetItem(id, existing with { KnownFileSystemSchemes = schemes });
                                changed = true;
                            }
                        }

                        var next = changed ? current with { Extensions = map } : current;
                        catalog = next;
                        return (next, true, Persist: changed);
                    },
                    cancellationToken).ConfigureAwait(false);
            }

            _runtime.FreezeSession();
            _started = true;
            _registry.CommitBootSession(catalog, bootBuilder.ToImmutable());
            return failures.ToImmutable();
        }
    }

    public async Task RunStartupGcAsync(CancellationToken cancellationToken = default)
    {
        using (await _lifecycleLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var catalog = await SettleStartupCleanupAndGcLockedAsync(cancellationToken).ConfigureAwait(false);
            _registry.UpdateCatalog(catalog);
        }
    }

    public async Task<ExtensionManifest> InspectPackageManifestAsync(string packagePath, CancellationToken cancellationToken = default)
    {
        var (manifest, _) = await Packages.InspectPackageArchiveAsync(packagePath, cancellationToken).ConfigureAwait(false);
        return manifest;
    }

    public async Task<ExtensionManifest> InspectPackageManifestAsync(
        IFileSystemAsync fileSystem,
        UPath packagePath,
        CancellationToken cancellationToken = default)
    {
        var (manifest, _) = await Packages.InspectPackageArchiveAsync(fileSystem, packagePath, cancellationToken).ConfigureAwait(false);
        return manifest;
    }

    public ExtensionManifest ReadLinkedDirectoryManifest(string directoryPath) =>
        ExtensionPackageBuilder.ReadManifestFromDirectory(Path.GetFullPath(directoryPath));

    public Task<ExtensionInstallResult> InstallPackageAsync(
        IFileSystemAsync fileSystem,
        UPath packagePath,
        bool overwrite = false,
        CancellationToken cancellationToken = default) =>
        InstallPackageCoreAsync(
            ct => Packages.InspectPackageArchiveAsync(fileSystem, packagePath, ct),
            ct => Packages.StagePackageAsync(fileSystem, packagePath, ct),
            overwrite,
            cancellationToken);

    public Task<ExtensionInstallResult> InstallPackageAsync(
        string packageFilePath,
        bool overwrite = false,
        CancellationToken cancellationToken = default) =>
        InstallPackageCoreAsync(
            ct => Packages.InspectPackageArchiveAsync(packageFilePath, ct),
            ct => Packages.StagePackageAsync(packageFilePath, ct),
            overwrite,
            cancellationToken);

    private async Task<ExtensionInstallResult> InstallPackageCoreAsync(
        Func<CancellationToken, Task<(ExtensionManifest Manifest, string Sha256)>> inspectAsync,
        Func<CancellationToken, Task<StagedPackage>> stageAsync,
        bool overwrite,
        CancellationToken cancellationToken)
    {
        var (peekedManifest, _) = await inspectAsync(cancellationToken).ConfigureAwait(false);

        var compatibility = ExtensionCompatibilityEvaluator.Evaluate(peekedManifest, HostContract.SdkVersion);
        if (compatibility.Value is not CompatibleExtension)
            return new ExtensionInstallRejected(peekedManifest.Id, ExtensionCompatibilityEvaluator.DescribeFailure(compatibility));

        if (!ExtensionPackageStore.IsSafePathSegment(peekedManifest.Version))
            return new ExtensionInstallRejected(peekedManifest.Id, $"Invalid extension version path segment '{peekedManifest.Version}'.");

        if (_registry.BundledById.ContainsKey(peekedManifest.Id))
            return new ExtensionInstallRejected(peekedManifest.Id, $"Extension '{peekedManifest.Id.Value}' is bundled with {_registry.Product.DisplayName}.");

        using (await _lifecycleLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var catalog = await CatalogStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            var existingManifest = _registry.TryFindExistingSlotManifest(catalog, peekedManifest.Id);
            if (existingManifest is not null && !overwrite)
            {
                _registry.UpdateCatalog(catalog, publish: false);
                return new ExtensionAlreadyExists(existingManifest, peekedManifest);
            }

            using var staged = await stageAsync(cancellationToken).ConfigureAwait(false);
            var manifest = staged.Manifest;

            string storeRelative;
            try
            {
                storeRelative = Packages.CommitStagedPackage(staged);
            }
            catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
            {
                return new ExtensionInstallRejected(manifest.Id, ex.Message);
            }

            var previousCatalogEntry = catalog.Extensions.GetValueOrDefault(manifest.Id);
            var bootEntry = _registry.BootEntries.GetValueOrDefault(manifest.Id)?.Entry;
            var desiredEnabled = previousCatalogEntry?.IsEnabled ?? bootEntry?.IsEnabled ?? true;
            var now = DateTimeOffset.UtcNow;

            var candidate = new CatalogExtensionEntry(
                manifest.Id,
                manifest,
                new PackagedExtensionOrigin(storeRelative, staged.Sha256, now),
                IsEnabled: desiredEnabled,
                InstalledAt: now,
                KnownFileSystemSchemes: previousCatalogEntry?.KnownFileSystemSchemes ?? bootEntry?.KnownFileSystemSchemes);

            CatalogExtensionEntry committed;
            ExtensionCatalogState updatedCatalog = catalog;
            try
            {
                committed = await CatalogStore.MutateAsync(
                    current =>
                    {
                        var next = current.PutEntry(candidate);
                        updatedCatalog = next;
                        return (next, next.Extensions[manifest.Id], Persist: true);
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                Packages.TryDeletePackageSlot(candidate.Origin);
                throw;
            }

            if (previousCatalogEntry is not null && !_registry.IsBootOrigin(manifest.Id, previousCatalogEntry.Origin))
                Packages.TryDeletePackageSlot(previousCatalogEntry.Origin);

            if (_services is not null && !_runtime.IsActive(committed.Id))
                ExtensionRuntime.MountInactiveLocales(_services.Localization, Packages, committed);

            _registry.UpdateCatalog(updatedCatalog);
            return new ExtensionStaged(committed, OverwroteExisting: existingManifest is not null);
        }
    }

    public async Task<ExtensionInstallResult> LinkDirectoryAsync(
        string directoryPath,
        bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        var fullDir = Path.GetFullPath(directoryPath);
        if (!Directory.Exists(fullDir))
            throw new DirectoryNotFoundException($"Directory not found: '{fullDir}'.");

        ExtensionManifest manifest;
        try
        {
            manifest = ExtensionPackageBuilder.ReadManifestFromDirectory(fullDir);
        }
        catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException)
        {
            return new ExtensionInstallRejected(default, ex.Message);
        }

        if (_registry.BundledById.ContainsKey(manifest.Id))
            return new ExtensionInstallRejected(manifest.Id, $"Extension '{manifest.Id.Value}' is bundled with {_registry.Product.DisplayName}.");

        var compatibility = ExtensionCompatibilityEvaluator.Evaluate(manifest, HostContract.SdkVersion);
        if (compatibility.Value is not CompatibleExtension)
            return new ExtensionInstallRejected(manifest.Id, ExtensionCompatibilityEvaluator.DescribeFailure(compatibility));

        try
        {
            Packages.VerifyLinkedDirectory(fullDir, manifest);
        }
        catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException)
        {
            return new ExtensionInstallRejected(manifest.Id, ex.Message);
        }

        using (await _lifecycleLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var catalog = await CatalogStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            var existingManifest = _registry.TryFindExistingSlotManifest(catalog, manifest.Id);
            if (existingManifest is not null && !overwrite)
            {
                _registry.UpdateCatalog(catalog, publish: false);
                return new ExtensionAlreadyExists(existingManifest, manifest);
            }

            var previousCatalogEntry = catalog.Extensions.GetValueOrDefault(manifest.Id);
            var bootEntry = _registry.BootEntries.GetValueOrDefault(manifest.Id)?.Entry;
            var desiredEnabled = previousCatalogEntry?.IsEnabled ?? bootEntry?.IsEnabled ?? true;
            var now = DateTimeOffset.UtcNow;

            var candidate = new CatalogExtensionEntry(
                manifest.Id,
                manifest,
                new LinkedDirectoryOrigin(fullDir, now),
                IsEnabled: desiredEnabled,
                InstalledAt: now,
                KnownFileSystemSchemes: previousCatalogEntry?.KnownFileSystemSchemes ?? bootEntry?.KnownFileSystemSchemes);

            ExtensionCatalogState updatedCatalog = catalog;
            var committed = await CatalogStore.MutateAsync(
                current =>
                {
                    var next = current.PutEntry(candidate);
                    updatedCatalog = next;
                    return (next, next.Extensions[manifest.Id], Persist: true);
                },
                cancellationToken).ConfigureAwait(false);

            if (previousCatalogEntry is not null && !_registry.IsBootOrigin(manifest.Id, previousCatalogEntry.Origin))
                Packages.TryDeletePackageSlot(previousCatalogEntry.Origin);

            if (_services is not null && !_runtime.IsActive(committed.Id))
                ExtensionRuntime.MountInactiveLocales(_services.Localization, Packages, committed);

            _registry.UpdateCatalog(updatedCatalog);
            return new ExtensionStaged(committed, OverwroteExisting: existingManifest is not null);
        }
    }

    public Task<ExtensionToggleResult> SetEnabledAsync(
        ExtensionId id,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        SetEnabledAsync(id, enabled, cascade: false, cancellationToken);

    public async Task<ExtensionToggleResult> SetEnabledAsync(
        ExtensionId id,
        bool enabled,
        bool cascade,
        CancellationToken cancellationToken = default)
    {
        using (await _lifecycleLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var catalog = await CatalogStore.LoadAsync(cancellationToken).ConfigureAwait(false);

            if (_registry.BundledById.ContainsKey(id))
            {
                var currentlyEnabled = !catalog.DisabledBundledExtensions.Contains(id);
                if (currentlyEnabled == enabled)
                {
                    _registry.UpdateCatalog(catalog, publish: false);
                    return new ExtensionToggleUnchanged(id, enabled);
                }

                ExtensionCatalogState updatedBundledCatalog = catalog;
                if (!enabled)
                {
                    var dependents = FindEnabledDependents(id, catalog);
                    if (!dependents.IsEmpty && !cascade)
                    {
                        _registry.UpdateCatalog(catalog, publish: false);
                        return new ExtensionBlockedByDependents(id, dependents);
                    }

                    await CatalogStore.MutateAsync(
                        current =>
                        {
                            var next = current.SetBundledEnabled(id, enabled: false);
                            next = DisableDependentsInCatalog(next, dependents);
                            updatedBundledCatalog = next;
                            return (next, true, Persist: true);
                        },
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await CatalogStore.MutateAsync(
                        current =>
                        {
                            var next = current.SetBundledEnabled(id, enabled: true);
                            updatedBundledCatalog = next;
                            return (next, true, Persist: true);
                        },
                        cancellationToken).ConfigureAwait(false);
                }

                _registry.UpdateCatalog(updatedBundledCatalog);
                return new ExtensionToggled(id, enabled);
            }

            if (!catalog.Extensions.TryGetValue(id, out var existing))
            {
                _registry.UpdateCatalog(catalog, publish: false);
                return _registry.BootEntries.ContainsKey(id)
                    ? new ExtensionToggleRejected(id, $"Extension '{id.Value}' is scheduled for uninstallation.")
                    : new ExtensionNotFound(id);
            }

            if (existing.IsEnabled == enabled)
            {
                _registry.UpdateCatalog(catalog, publish: false);
                return new ExtensionToggleUnchanged(id, enabled);
            }

            if (enabled)
            {
                var compat = ExtensionCompatibilityEvaluator.Evaluate(existing.Manifest, HostContract.SdkVersion);
                if (compat.Value is not CompatibleExtension)
                {
                    _registry.UpdateCatalog(catalog, publish: false);
                    return new ExtensionToggleRejected(id, ExtensionCompatibilityEvaluator.DescribeFailure(compat));
                }
            }

            var blockedDependents = !enabled ? FindEnabledDependents(id, catalog) : [];
            if (!blockedDependents.IsEmpty && !cascade)
            {
                _registry.UpdateCatalog(catalog, publish: false);
                return new ExtensionBlockedByDependents(id, blockedDependents);
            }

            ExtensionCatalogState updatedCatalog = catalog;
            await CatalogStore.MutateAsync(
                current =>
                {
                    var (nextState, _) = current.SetEnabled(id, enabled);
                    if (!blockedDependents.IsEmpty)
                        nextState = DisableDependentsInCatalog(nextState, blockedDependents);
                    updatedCatalog = nextState;
                    return (nextState, true, Persist: true);
                },
                cancellationToken).ConfigureAwait(false);

            _registry.UpdateCatalog(updatedCatalog);
            return new ExtensionToggled(id, enabled);
        }
    }

    public Task<ExtensionUninstallResult> UnlinkAsync(
        ExtensionId id,
        CancellationToken cancellationToken = default) =>
        UninstallCoreAsync(id, purgeData: false, requireLinked: true, cascade: false, cancellationToken);

    public Task<ExtensionUninstallResult> UnlinkAsync(
        ExtensionId id,
        bool cascade,
        CancellationToken cancellationToken = default) =>
        UninstallCoreAsync(id, purgeData: false, requireLinked: true, cascade, cancellationToken);

    public Task<ExtensionUninstallResult> UninstallAsync(
        ExtensionId id,
        bool purgeData = false,
        CancellationToken cancellationToken = default) =>
        UninstallCoreAsync(id, purgeData, requireLinked: false, cascade: false, cancellationToken);

    public Task<ExtensionUninstallResult> UninstallAsync(
        ExtensionId id,
        bool purgeData,
        bool cascade,
        CancellationToken cancellationToken = default) =>
        UninstallCoreAsync(id, purgeData, requireLinked: false, cascade, cancellationToken);

    private async Task<ExtensionUninstallResult> UninstallCoreAsync(
        ExtensionId id,
        bool purgeData,
        bool requireLinked,
        bool cascade,
        CancellationToken cancellationToken)
    {
        using (await _lifecycleLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            if (_registry.BundledById.ContainsKey(id))
            {
                return new ExtensionUninstallRejected(
                    id,
                    $"Extension '{id.Value}' is bundled with {_registry.Product.DisplayName} and cannot be uninstalled.");
            }

            var catalog = await CatalogStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (!catalog.Extensions.TryGetValue(id, out var existing))
            {
                _registry.UpdateCatalog(catalog, publish: false);
                return new ExtensionNotFound(id);
            }

            if (requireLinked && existing.Origin is not LinkedDirectoryOrigin)
            {
                _registry.UpdateCatalog(catalog, publish: false);
                return new ExtensionUninstallRejected(id, $"Extension '{id.Value}' is not a development link.");
            }

            var dependents = FindEnabledDependents(id, catalog);
            if (!dependents.IsEmpty && !cascade)
            {
                _registry.UpdateCatalog(catalog, publish: false);
                return new ExtensionBlockedByDependents(id, dependents);
            }

            var existedAtBoot = _registry.BootEntries.ContainsKey(id);
            ExtensionCatalogState updatedCatalog = catalog;

            var removed = await CatalogStore.MutateAsync(
                current =>
                {
                    var (next, entry) = current.RemoveEntry(
                        id,
                        scheduleDataPurge: existedAtBoot && purgeData);
                    if (entry is null)
                        return (current, (CatalogExtensionEntry?)null, Persist: false);

                    if (!dependents.IsEmpty)
                        next = DisableDependentsInCatalog(next, dependents);
                    updatedCatalog = next;
                    return (next, entry, Persist: true);
                },
                cancellationToken).ConfigureAwait(false);

            if (removed is null)
            {
                _registry.UpdateCatalog(catalog, publish: false);
                return new ExtensionNotFound(id);
            }

            if (!_registry.IsBootOrigin(id, removed.Origin))
                Packages.TryDeletePackageSlot(removed.Origin);

            if (!existedAtBoot)
            {
                await ExecuteUninstallCleanupAsync(id, purgeData, cancellationToken).ConfigureAwait(false);
                await Packages.PurgeExtensionCacheAsync(id, cancellationToken).ConfigureAwait(false);
                if (purgeData)
                    await Packages.PurgeExtensionDataAsync(id, cancellationToken).ConfigureAwait(false);
            }

            _registry.UpdateCatalog(updatedCatalog);
            return new ExtensionUninstalled(id, purgeData, RemovedImmediately: !existedAtBoot);
        }
    }

    public async Task<ExtensionRevertResult> RevertPackageChangeAsync(
        ExtensionId id,
        CancellationToken cancellationToken = default)
    {
        using (await _lifecycleLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            if (_registry.BundledById.ContainsKey(id))
                return new ExtensionRevertNothingPending(id);

            var catalog = await CatalogStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            var hasBoot = _registry.BootEntries.TryGetValue(id, out var boot);
            var hasCatalog = catalog.Extensions.TryGetValue(id, out var current);

            if (!hasBoot && !hasCatalog)
            {
                _registry.UpdateCatalog(catalog, publish: false);
                return new ExtensionNotFound(id);
            }

            ExtensionCatalogState updatedCatalog = catalog;

            if (!hasBoot && hasCatalog)
            {
                await CatalogStore.MutateAsync(
                    state =>
                    {
                        var (next, _) = state.RemoveEntry(id, scheduleDataPurge: false);
                        updatedCatalog = next;
                        return (next, true, Persist: true);
                    },
                    cancellationToken).ConfigureAwait(false);

                Packages.TryDeletePackageSlot(current!.Origin);
                _registry.UpdateCatalog(updatedCatalog);
                return new ExtensionReverted(id);
            }

            if (hasBoot && !hasCatalog)
            {
                await CatalogStore.MutateAsync(
                    state =>
                    {
                        var next = state.PutEntry(boot!.Entry);
                        updatedCatalog = next;
                        return (next, true, Persist: true);
                    },
                    cancellationToken).ConfigureAwait(false);

                _registry.UpdateCatalog(updatedCatalog);
                return new ExtensionReverted(id);
            }

            if (ExtensionStateProjector.IsSamePackageSlot(boot!.Entry.Origin, current!.Origin))
            {
                _registry.UpdateCatalog(catalog, publish: false);
                return new ExtensionRevertNothingPending(id);
            }

            var restoredEntry = boot.Entry with { IsEnabled = current.IsEnabled };
            await CatalogStore.MutateAsync(
                state =>
                {
                    var next = state.PutEntry(restoredEntry);
                    updatedCatalog = next;
                    return (next, true, Persist: true);
                },
                cancellationToken).ConfigureAwait(false);

            Packages.TryDeletePackageSlot(current.Origin);
            _registry.UpdateCatalog(updatedCatalog);
            return new ExtensionReverted(id);
        }
    }

    private async Task ExecuteUninstallCleanupAsync(ExtensionId id, bool purgeData, CancellationToken ct)
    {
        if (_services is null)
            return;

        _services.UriCallbacks.RevokeAllForExtension(id);
        _services.KnowledgeIndex.UnregisterOwner(id);
        await _services.Accounts.RevokeAllForExtensionAsync(id, ct).ConfigureAwait(false);
        if (purgeData)
        {
            await _services.Settings.PurgeExtensionAsync(id, ct).ConfigureAwait(false);
            await _services.Secrets.PurgeExtensionAsync(id, ct).ConfigureAwait(false);
        }
    }

    private ImmutableArray<ExtensionId> FindEnabledDependents(ExtensionId targetId, ExtensionCatalogState catalog) =>
        ExtensionActivationPlanner.FindEnabledTransitiveDependents(
            targetId,
            _registry.EnumerateOrderedBootCandidates(catalog)
                .Select(static c => (c.Id, c.IsEnabled, c.Manifest.Dependencies)));

    private ExtensionCatalogState DisableDependentsInCatalog(
        ExtensionCatalogState state,
        ImmutableArray<ExtensionId> dependents)
    {
        var next = state;
        foreach (var depId in dependents)
        {
            if (_registry.BundledById.ContainsKey(depId))
                next = next.SetBundledEnabled(depId, enabled: false);
            else
                (next, _) = next.SetEnabled(depId, enabled: false);
        }

        return next;
    }

    private async Task<ExtensionCatalogState> SettleStartupCleanupAndGcLockedAsync(CancellationToken ct)
    {
        var catalog = await CatalogStore.LoadAsync(ct).ConfigureAwait(false);

        if (!catalog.PendingPurgeDataExtensions.IsEmpty)
        {
            var remainingPurge = catalog.PendingPurgeDataExtensions.ToBuilder();
            foreach (var purgeId in catalog.PendingPurgeDataExtensions)
            {
                ct.ThrowIfCancellationRequested();
                if (catalog.Extensions.ContainsKey(purgeId))
                {
                    remainingPurge.Remove(purgeId);
                    continue;
                }

                try
                {
                    await ExecuteUninstallCleanupAsync(purgeId, purgeData: true, ct).ConfigureAwait(false);
                    await Packages.PurgeExtensionDataAsync(purgeId, ct).ConfigureAwait(false);
                    remainingPurge.Remove(purgeId);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            var updatedPurge = remainingPurge.ToImmutable();
            if (!updatedPurge.SetEquals(catalog.PendingPurgeDataExtensions))
            {
                await CatalogStore.MutateAsync(
                    current =>
                    {
                        var next = current with { PendingPurgeDataExtensions = updatedPurge };
                        catalog = next;
                        return (next, true, Persist: true);
                    },
                    ct).ConfigureAwait(false);
            }
        }

        var protectedBootPaths = _registry.BootEntries.Values
            .Select(static b => b.Entry.Origin)
            .OfType<PackagedExtensionOrigin>()
            .Select(static o => ExtensionPackageStore.NormalizeRelativeKey(o.StoreRelativePath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        await Packages.SweepUnreferencedPackagesAsync(catalog, protectedBootPaths, ct).ConfigureAwait(false);
        return catalog;
    }

    private async Task<ExtensionCatalogState> RefreshLinkedManifestsLockedAsync(
        ExtensionCatalogState catalog,
        CancellationToken ct)
    {
        var refreshed = new Dictionary<ExtensionId, ExtensionManifest>();
        foreach (var entry in catalog.Extensions.Values)
        {
            if (entry.Origin is not LinkedDirectoryOrigin linked || !Directory.Exists(linked.DirectoryPath))
                continue;

            try
            {
                var fresh = ExtensionPackageBuilder.ReadManifestFromDirectory(linked.DirectoryPath);
                if (fresh.Id != entry.Id)
                    continue;

                Packages.VerifyLinkedDirectory(linked.DirectoryPath, fresh);
                if (fresh != entry.Manifest)
                    refreshed[entry.Id] = fresh;
            }
            catch
            {
            }
        }

        if (refreshed.Count == 0)
            return catalog;

        await CatalogStore.MutateAsync(
            current =>
            {
                var map = current.Extensions;
                var changed = false;
                foreach (var (id, manifest) in refreshed)
                {
                    if (map.TryGetValue(id, out var existing) && existing.Manifest != manifest)
                    {
                        map = map.SetItem(id, existing with { Manifest = manifest });
                        changed = true;
                    }
                }

                var next = changed ? current with { Extensions = map } : current;
                catalog = next;
                return (next, true, Persist: changed);
            },
            ct).ConfigureAwait(false);

        return catalog;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await _runtime.DisposeAsync().ConfigureAwait(false);
        _lifecycleLock.Dispose();
        if (_ownsRegistry)
            _registry.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _runtime.Dispose();
        _lifecycleLock.Dispose();
        if (_ownsRegistry)
            _registry.Dispose();
    }
}
