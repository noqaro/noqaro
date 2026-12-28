using System.Collections.Immutable;
using System.Reflection;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Runtime;
using R3;
using Zio;

namespace Noqaro.Workbench.Extensibility;

public sealed class ExtensionManager : IAsyncDisposable, IDisposable
{
    private readonly AppHome _home;
    private readonly ProductIdentity _product;
    private readonly ExtensionHostOptions _options;
    private readonly ExtensionStateStore _stateStore;
    private readonly ExtensionHostBridge? _bridge;
    private readonly IReadOnlyList<IExtensionLifecycleParticipant> _participants;
    private readonly ImmutableDictionary<ExtensionId, BundledExtensionRegistration> _bundledById;
    private readonly SerialQueue _lifecycleQueue = new();
    private readonly ExtensionRuntimeHost _runtime;

    private ImmutableDictionary<ExtensionId, ExtensionBootEntry> _bootEntries =
        ImmutableDictionary<ExtensionId, ExtensionBootEntry>.Empty;
    private ExtensionCatalogState _catalog = ExtensionCatalogState.Empty;
    private bool _started;
    private int _disposed;

    internal ExtensionManager(
        AppHome home,
        ProductIdentity product,
        ExtensionHostOptions options,
        ExtensionStateStore stateStore,
        ExtensionHostBridge? bridge = null,
        IEnumerable<IExtensionLifecycleParticipant>? participants = null)
    {
        _home = home;
        _product = product;
        _options = options;
        _stateStore = stateStore;
        _bridge = bridge;
        _participants = participants?.ToArray() ?? [];
        _bundledById = BuildBundledMap(options.BundledExtensions, options.BuiltInAssembly);
        Packages = new ExtensionPackageStore(home);
        CatalogStore = new ExtensionCatalogStore(home);
        _runtime = new ExtensionRuntimeHost(home, product, options, Packages, bridge, _bundledById);
        PublishSnapshot();
    }

    public static ExtensionManager CreateOffline(
        AppHome home,
        Assembly builtInAssembly,
        ExtensionContributions hostContributedIds,
        ProductIdentity product,
        IEnumerable<Assembly>? bundledExtensions = null)
    {
        var options = new ExtensionHostOptions(
            builtInAssembly,
            hostContributedIds,
            bundledExtensions is null ? [] : [.. bundledExtensions]);
        return new ExtensionManager(home, product, options, new ExtensionStateStore());
    }

    public ExtensionPackageStore Packages { get; }
    public ExtensionCatalogStore CatalogStore { get; }
    public ExtensionSystemState Current => _stateStore.Current;
    public ReadOnlyReactiveProperty<ExtensionSystemState> State => _stateStore.Property;

    public int ActiveExtensionCount => _runtime.ActiveCount;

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

    public bool IsActive(ExtensionId id) => _runtime.IsActive(id);

    public ExtensionRecord? TryGetRecord(ExtensionId id) =>
        Current.Records.GetValueOrDefault(id);

    public string ResolveDisplayName(ExtensionId id) =>
        _stateStore.ResolveDisplayName(id);

    public (ExtensionId? ProviderId, bool IsInstalledDisabled) ResolveSchemeProvider(ResourceScheme scheme) =>
        _stateStore.ResolveSchemeProvider(scheme);

    public string? GetExtensionDataDirectory(ExtensionId id) =>
        _home.GetExtensionDataPhysicalDirectory(id);

    /// <summary>
    /// Settles pending package cleanups and data purges before loading any assemblies, then
    /// activates enabled extensions once and freezes the runtime session.
    /// </summary>
    public async Task<ImmutableArray<(ExtensionId Id, Exception Error)>> StartAsync(CancellationToken cancellationToken = default)
    {
        return await _lifecycleQueue.EnqueueAsync(async ct =>
        {
            if (_started)
                throw new InvalidOperationException("ExtensionManager has already started.");

            _runtime.CleanupStaleDevShadows();
            await SettleStartupCleanupAndGcLockedAsync(ct).ConfigureAwait(false);
            await RefreshLinkedManifestsLockedAsync(ct).ConfigureAwait(false);

            var failures = ImmutableArray.CreateBuilder<(ExtensionId Id, Exception Error)>();
            var bootBuilder = ImmutableDictionary.CreateBuilder<ExtensionId, ExtensionBootEntry>();
            var allEntries = EnumerateOrderedBootCandidates(_catalog).ToArray();

            if (_bridge is null)
            {
                foreach (var entry in allEntries)
                    bootBuilder[entry.Id] = new ExtensionBootEntry(entry, RuntimeInactive.Instance);

                _bootEntries = bootBuilder.ToImmutable();
                _runtime.FreezeSession();
                _started = true;
                PublishSnapshot();
                return failures.ToImmutable();
            }

            var plan = ExtensionActivationPlanner.PlanBoot(allEntries, HostContract.SdkVersion);
            foreach (var (id, immediate) in plan.ImmediateEntries)
            {
                bootBuilder[id] = immediate;
                var failureReason = immediate.RuntimeState.Value switch
                {
                    RuntimeIncompatible inc => inc.Reason,
                    RuntimeBlocked blk => blk.Reason,
                    RuntimeFaulted flt => flt.Reason,
                    _ => null
                };
                if (failureReason is not null)
                    failures.Add((id, new InvalidOperationException(failureReason)));
            }

            var updatedSchemes = new Dictionary<ExtensionId, ImmutableHashSet<ResourceScheme>>();

            using (_bridge.Localization.BeginBatchUpdate())
            {
                foreach (var immediate in plan.ImmediateEntries.Values)
                {
                    var bundledAsm = _bundledById.TryGetValue(immediate.Entry.Id, out var b) ? b.Assembly : null;
                    ExtensionResourceMounter.MountInactiveLocales(_bridge.Localization, Packages, immediate.Entry, bundledAsm);
                }

                foreach (var entry in plan.ActivationOrder)
                {
                    ct.ThrowIfCancellationRequested();

                    var failedUpstream = entry.Manifest.Dependencies
                        .Select(static d => d.Id)
                        .Where(depId => !_runtime.IsActive(depId))
                        .ToArray();
                    if (failedUpstream.Length > 0)
                    {
                        var bundledAsm = _bundledById.TryGetValue(entry.Id, out var b) ? b.Assembly : null;
                        ExtensionResourceMounter.MountInactiveLocales(_bridge.Localization, Packages, entry, bundledAsm);
                        var reason = $"Required extension '{string.Join(", ", failedUpstream.Select(static d => d.Value))}' failed to start.";
                        bootBuilder[entry.Id] = new ExtensionBootEntry(entry, new RuntimeBlocked(reason));
                        failures.Add((entry.Id, new InvalidOperationException(reason)));
                        continue;
                    }

                    BootActivationResult activationResult = await _runtime.ActivateAtBootAsync(entry, ct).ConfigureAwait(false);
                    switch (activationResult.Value)
                    {
                        case BootActivationSucceeded ok:
                            var schemes = ok.Contributions.FileSystems.Select(static fs => fs.Scheme).ToImmutableHashSet();
                            var enriched = entry with { KnownFileSystemSchemes = schemes };
                            bootBuilder[entry.Id] = new ExtensionBootEntry(enriched, new RuntimeActive(ok.ActivatedAt));
                            if (!entry.IsBundled && !entry.KnownFileSystemSchemes.SetEquals(schemes))
                                updatedSchemes[entry.Id] = schemes;
                            break;

                        case BootActivationFaulted faulted:
                            var bundledAsm = _bundledById.TryGetValue(entry.Id, out var b) ? b.Assembly : null;
                            ExtensionResourceMounter.MountInactiveLocales(_bridge.Localization, Packages, entry, bundledAsm);
                            bootBuilder[entry.Id] = new ExtensionBootEntry(
                                entry,
                                new RuntimeFaulted(faulted.Message));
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
                        _catalog = next;
                        return (next, true, Persist: changed);
                    },
                    ct).ConfigureAwait(false);
            }

            _bootEntries = bootBuilder.ToImmutable();
            _runtime.FreezeSession();
            _started = true;
            PublishSnapshot();
            return failures.ToImmutable();
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task RunStartupGcAsync(CancellationToken cancellationToken = default) =>
        _lifecycleQueue.EnqueueAsync(async ct =>
        {
            await SettleStartupCleanupAndGcLockedAsync(ct).ConfigureAwait(false);
            PublishSnapshot();
        }, cancellationToken);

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

        if (_bundledById.ContainsKey(peekedManifest.Id))
            return new ExtensionInstallRejected(peekedManifest.Id, $"Extension '{peekedManifest.Id.Value}' is bundled with {_product.DisplayName}.");

        return await _lifecycleQueue.EnqueueAsync<ExtensionInstallResult>(async ct =>
        {
            _catalog = await CatalogStore.LoadAsync(ct).ConfigureAwait(false);
            var existingManifest = TryFindExistingSlotManifest(_catalog, peekedManifest.Id);
            if (existingManifest is not null && !overwrite)
                return new ExtensionAlreadyExists(existingManifest, peekedManifest);

            using var staged = await stageAsync(ct).ConfigureAwait(false);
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

            var previousCatalogEntry = _catalog.Extensions.GetValueOrDefault(manifest.Id);
            var bootEntry = _bootEntries.GetValueOrDefault(manifest.Id)?.Entry;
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
            try
            {
                committed = await CatalogStore.MutateAsync(
                    current =>
                    {
                        var next = ExtensionCatalogReducer.PutEntry(current, candidate);
                        _catalog = next;
                        return (next, next.Extensions[manifest.Id], Persist: true);
                    },
                    ct).ConfigureAwait(false);
            }
            catch
            {
                Packages.TryDeletePackageSlot(candidate.Origin);
                throw;
            }

            if (previousCatalogEntry is not null && !IsBootOrigin(manifest.Id, previousCatalogEntry.Origin))
                Packages.TryDeletePackageSlot(previousCatalogEntry.Origin);

            if (_bridge is not null && !_runtime.IsActive(committed.Id))
                ExtensionResourceMounter.MountInactiveLocales(_bridge.Localization, Packages, committed);

            PublishSnapshot();
            return new ExtensionStaged(committed, OverwroteExisting: existingManifest is not null);
        }, cancellationToken).ConfigureAwait(false);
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

        if (_bundledById.ContainsKey(manifest.Id))
            return new ExtensionInstallRejected(manifest.Id, $"Extension '{manifest.Id.Value}' is bundled with {_product.DisplayName}.");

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

        return await _lifecycleQueue.EnqueueAsync<ExtensionInstallResult>(async ct =>
        {
            _catalog = await CatalogStore.LoadAsync(ct).ConfigureAwait(false);
            var existingManifest = TryFindExistingSlotManifest(_catalog, manifest.Id);
            if (existingManifest is not null && !overwrite)
                return new ExtensionAlreadyExists(existingManifest, manifest);

            var previousCatalogEntry = _catalog.Extensions.GetValueOrDefault(manifest.Id);
            var bootEntry = _bootEntries.GetValueOrDefault(manifest.Id)?.Entry;
            var desiredEnabled = previousCatalogEntry?.IsEnabled ?? bootEntry?.IsEnabled ?? true;
            var now = DateTimeOffset.UtcNow;

            var candidate = new CatalogExtensionEntry(
                manifest.Id,
                manifest,
                new LinkedDirectoryOrigin(fullDir, now),
                IsEnabled: desiredEnabled,
                InstalledAt: now,
                KnownFileSystemSchemes: previousCatalogEntry?.KnownFileSystemSchemes ?? bootEntry?.KnownFileSystemSchemes);

            var committed = await CatalogStore.MutateAsync(
                current =>
                {
                    var next = ExtensionCatalogReducer.PutEntry(current, candidate);
                    _catalog = next;
                    return (next, next.Extensions[manifest.Id], Persist: true);
                },
                ct).ConfigureAwait(false);

            if (previousCatalogEntry is not null && !IsBootOrigin(manifest.Id, previousCatalogEntry.Origin))
                Packages.TryDeletePackageSlot(previousCatalogEntry.Origin);

            if (_bridge is not null && !_runtime.IsActive(committed.Id))
                ExtensionResourceMounter.MountInactiveLocales(_bridge.Localization, Packages, committed);

            PublishSnapshot();
            return new ExtensionStaged(committed, OverwroteExisting: existingManifest is not null);
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<ExtensionToggleResult> SetEnabledAsync(
        ExtensionId id,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        SetEnabledAsync(id, enabled, cascade: false, cancellationToken);

    public Task<ExtensionToggleResult> SetEnabledAsync(
        ExtensionId id,
        bool enabled,
        bool cascade,
        CancellationToken cancellationToken = default) =>
        _lifecycleQueue.EnqueueAsync<ExtensionToggleResult>(async ct =>
        {
            _catalog = await CatalogStore.LoadAsync(ct).ConfigureAwait(false);

            if (_bundledById.ContainsKey(id))
            {
                var currentlyEnabled = !_catalog.DisabledBundledExtensions.Contains(id);
                if (currentlyEnabled == enabled)
                    return new ExtensionToggleUnchanged(id, enabled);

                if (!enabled)
                {
                    var dependents = FindEnabledDependents(id, _catalog);
                    if (!dependents.IsEmpty && !cascade)
                        return new ExtensionBlockedByDependents(id, dependents);

                    await CatalogStore.MutateAsync(
                        current =>
                        {
                            var next = ExtensionCatalogReducer.SetBundledEnabled(current, id, enabled: false);
                            next = DisableDependentsInCatalog(next, dependents);
                            _catalog = next;
                            return (next, true, Persist: true);
                        },
                        ct).ConfigureAwait(false);
                }
                else
                {
                    await CatalogStore.MutateAsync(
                        current =>
                        {
                            var next = ExtensionCatalogReducer.SetBundledEnabled(current, id, enabled: true);
                            _catalog = next;
                            return (next, true, Persist: true);
                        },
                        ct).ConfigureAwait(false);
                }

                PublishSnapshot();
                return new ExtensionToggled(id, enabled);
            }

            if (!_catalog.Extensions.TryGetValue(id, out var existing))
            {
                return _bootEntries.ContainsKey(id)
                    ? new ExtensionToggleRejected(id, $"Extension '{id.Value}' is scheduled for uninstallation.")
                    : new ExtensionNotFound(id);
            }

            if (existing.IsEnabled == enabled)
                return new ExtensionToggleUnchanged(id, enabled);

            if (enabled)
            {
                var compat = ExtensionCompatibilityEvaluator.Evaluate(existing.Manifest, HostContract.SdkVersion);
                if (compat.Value is not CompatibleExtension)
                    return new ExtensionToggleRejected(id, ExtensionCompatibilityEvaluator.DescribeFailure(compat));
            }

            var blockedDependents = !enabled ? FindEnabledDependents(id, _catalog) : [];
            if (!blockedDependents.IsEmpty && !cascade)
                return new ExtensionBlockedByDependents(id, blockedDependents);

            await CatalogStore.MutateAsync(
                current =>
                {
                    var (nextState, _) = ExtensionCatalogReducer.SetEnabled(current, id, enabled);
                    if (!blockedDependents.IsEmpty)
                        nextState = DisableDependentsInCatalog(nextState, blockedDependents);
                    _catalog = nextState;
                    return (nextState, true, Persist: true);
                },
                ct).ConfigureAwait(false);

            PublishSnapshot();
            return new ExtensionToggled(id, enabled);
        }, cancellationToken);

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

    private Task<ExtensionUninstallResult> UninstallCoreAsync(
        ExtensionId id,
        bool purgeData,
        bool requireLinked,
        bool cascade,
        CancellationToken cancellationToken) =>
        _lifecycleQueue.EnqueueAsync<ExtensionUninstallResult>(async ct =>
        {
            if (_bundledById.ContainsKey(id))
            {
                return new ExtensionUninstallRejected(
                    id,
                    $"Extension '{id.Value}' is bundled with {_product.DisplayName} and cannot be uninstalled.");
            }

            _catalog = await CatalogStore.LoadAsync(ct).ConfigureAwait(false);
            if (!_catalog.Extensions.TryGetValue(id, out var existing))
                return new ExtensionNotFound(id);

            if (requireLinked && existing.Origin is not LinkedDirectoryOrigin)
                return new ExtensionUninstallRejected(id, $"Extension '{id.Value}' is not a development link.");

            var dependents = FindEnabledDependents(id, _catalog);
            if (!dependents.IsEmpty && !cascade)
                return new ExtensionBlockedByDependents(id, dependents);

            var existedAtBoot = _bootEntries.ContainsKey(id);

            var removed = await CatalogStore.MutateAsync(
                current =>
                {
                    var (next, entry) = ExtensionCatalogReducer.RemoveEntry(
                        current,
                        id,
                        scheduleDataPurge: existedAtBoot && purgeData);
                    if (entry is null)
                        return (current, (CatalogExtensionEntry?)null, Persist: false);

                    if (!dependents.IsEmpty)
                        next = DisableDependentsInCatalog(next, dependents);
                    _catalog = next;
                    return (next, entry, Persist: true);
                },
                ct).ConfigureAwait(false);

            if (removed is null)
                return new ExtensionNotFound(id);

            if (!IsBootOrigin(id, removed.Origin))
                Packages.TryDeletePackageSlot(removed.Origin);

            if (!existedAtBoot)
            {
                foreach (var participant in _participants)
                    await participant.OnExtensionUninstalledAsync(id, purgeData, ct).ConfigureAwait(false);

                await Packages.PurgeExtensionCacheAsync(id, ct).ConfigureAwait(false);
                if (purgeData)
                    await Packages.PurgeExtensionDataAsync(id, ct).ConfigureAwait(false);
            }

            PublishSnapshot();
            return new ExtensionUninstalled(id, purgeData, RemovedImmediately: !existedAtBoot);
        }, cancellationToken);

    /// <summary>
    /// Reverts an unapplied package installation, replacement, or uninstallation back to the boot session state.
    /// </summary>
    public Task<ExtensionRevertResult> RevertPackageChangeAsync(
        ExtensionId id,
        CancellationToken cancellationToken = default) =>
        _lifecycleQueue.EnqueueAsync<ExtensionRevertResult>(async ct =>
        {
            if (_bundledById.ContainsKey(id))
                return new ExtensionRevertNothingPending(id);

            _catalog = await CatalogStore.LoadAsync(ct).ConfigureAwait(false);
            var hasBoot = _bootEntries.TryGetValue(id, out var boot);
            var hasCatalog = _catalog.Extensions.TryGetValue(id, out var current);

            if (!hasBoot && !hasCatalog)
                return new ExtensionNotFound(id);

            if (!hasBoot && hasCatalog)
            {
                await CatalogStore.MutateAsync(
                    state =>
                    {
                        var (next, _) = ExtensionCatalogReducer.RemoveEntry(state, id, scheduleDataPurge: false);
                        _catalog = next;
                        return (next, true, Persist: true);
                    },
                    ct).ConfigureAwait(false);

                Packages.TryDeletePackageSlot(current!.Origin);
                PublishSnapshot();
                return new ExtensionReverted(id);
            }

            if (hasBoot && !hasCatalog)
            {
                await CatalogStore.MutateAsync(
                    state =>
                    {
                        var next = ExtensionCatalogReducer.PutEntry(state, boot!.Entry);
                        _catalog = next;
                        return (next, true, Persist: true);
                    },
                    ct).ConfigureAwait(false);

                PublishSnapshot();
                return new ExtensionReverted(id);
            }

            if (ExtensionStateProjector.IsSamePackageSlot(boot!.Entry.Origin, current!.Origin))
                return new ExtensionRevertNothingPending(id);

            var restoredEntry = boot.Entry with { IsEnabled = current.IsEnabled };
            await CatalogStore.MutateAsync(
                state =>
                {
                    var next = ExtensionCatalogReducer.PutEntry(state, restoredEntry);
                    _catalog = next;
                    return (next, true, Persist: true);
                },
                ct).ConfigureAwait(false);

            Packages.TryDeletePackageSlot(current.Origin);
            PublishSnapshot();
            return new ExtensionReverted(id);
        }, cancellationToken);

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
                ? ExtensionResourceMounter.TryReadBundledIconSvg(bundled.Assembly, entry.Manifest.IconRelativePath)
                : null)
            : Packages.TryReadIconSvg(entry.Manifest, entry.Origin);

        return rawSvg is not null ? new SvgIcon(rawSvg) : IntellijIcons.Nodes.Plugin;
    }

    private ImmutableArray<ExtensionId> FindEnabledDependents(ExtensionId targetId, ExtensionCatalogState catalog) =>
        ExtensionActivationPlanner.FindEnabledTransitiveDependents(
            targetId,
            EnumerateOrderedBootCandidates(catalog)
                .Select(static c => (c.Id, c.IsEnabled, c.Manifest.Dependencies)));

    private ExtensionCatalogState DisableDependentsInCatalog(
        ExtensionCatalogState state,
        ImmutableArray<ExtensionId> dependents)
    {
        var next = state;
        foreach (var depId in dependents)
        {
            if (_bundledById.ContainsKey(depId))
                next = ExtensionCatalogReducer.SetBundledEnabled(next, depId, enabled: false);
            else
                (next, _) = ExtensionCatalogReducer.SetEnabled(next, depId, enabled: false);
        }

        return next;
    }

    private string? TryReadBundledMarkdown(ExtensionId id, string? relativePath) =>
        _bundledById.TryGetValue(id, out var bundled)
            ? ExtensionResourceMounter.TryReadBundledMarkdown(bundled.Assembly, relativePath)
            : null;

    private async Task SettleStartupCleanupAndGcLockedAsync(CancellationToken ct)
    {
        var loaded = await CatalogStore.LoadAsync(ct).ConfigureAwait(false);
        _catalog = loaded;

        if (!loaded.PendingPurgeDataExtensions.IsEmpty)
        {
            var remainingPurge = loaded.PendingPurgeDataExtensions.ToBuilder();
            foreach (var purgeId in loaded.PendingPurgeDataExtensions)
            {
                ct.ThrowIfCancellationRequested();
                if (loaded.Extensions.ContainsKey(purgeId))
                {
                    remainingPurge.Remove(purgeId);
                    continue;
                }

                try
                {
                    foreach (var participant in _participants)
                        await participant.OnExtensionUninstalledAsync(purgeId, purgeData: true, ct).ConfigureAwait(false);

                    await Packages.PurgeExtensionDataAsync(purgeId, ct).ConfigureAwait(false);
                    remainingPurge.Remove(purgeId);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Keep ID in PendingPurgeDataExtensions so next startup retries cleanly without blocking launch.
                }
            }

            var updatedPurge = remainingPurge.ToImmutable();
            if (!updatedPurge.SetEquals(loaded.PendingPurgeDataExtensions))
            {
                await CatalogStore.MutateAsync(
                    current =>
                    {
                        var next = current with { PendingPurgeDataExtensions = updatedPurge };
                        _catalog = next;
                        return (next, true, Persist: true);
                    },
                    ct).ConfigureAwait(false);
            }
        }

        var protectedBootPaths = _bootEntries.Values
            .Select(b => b.Entry.Origin)
            .OfType<PackagedExtensionOrigin>()
            .Select(o => ExtensionPackageStore.NormalizeRelativeKey(o.StoreRelativePath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        await Packages.SweepUnreferencedPackagesAsync(_catalog, protectedBootPaths, ct).ConfigureAwait(false);
    }

    private async Task RefreshLinkedManifestsLockedAsync(CancellationToken ct)
    {
        var refreshed = new Dictionary<ExtensionId, ExtensionManifest>();
        foreach (var entry in _catalog.Extensions.Values)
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
                // Leave stored manifest intact so boot activation surfaces the load or manifest fault cleanly.
            }
        }

        if (refreshed.Count == 0)
            return;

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
                _catalog = next;
                return (next, true, Persist: changed);
            },
            ct).ConfigureAwait(false);
    }

    private ExtensionManifest? TryFindExistingSlotManifest(ExtensionCatalogState catalog, ExtensionId id)
    {
        if (catalog.Extensions.TryGetValue(id, out var current))
            return current.Manifest;

        if (_bootEntries.TryGetValue(id, out var boot))
            return boot.Entry.Manifest;

        return null;
    }

    private bool IsBootOrigin(ExtensionId id, ExtensionOrigin origin) =>
        _bootEntries.TryGetValue(id, out var boot) &&
        ExtensionStateProjector.IsSamePackageSlot(boot.Entry.Origin, origin);

    private IEnumerable<CatalogExtensionEntry> EnumerateOrderedBootCandidates(ExtensionCatalogState catalog)
    {
        foreach (var bundled in _bundledById.Values
            .OrderBy(static b => b.Manifest.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static b => b.Id.Value, StringComparer.Ordinal))
        {
            yield return bundled.ToCatalogEntry(!catalog.DisabledBundledExtensions.Contains(bundled.Id));
        }

        foreach (var ext in catalog.OrderedExtensions)
        {
            if (!_bundledById.ContainsKey(ext.Id))
                yield return ext;
        }
    }

    private void PublishSnapshot()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        var projected = ExtensionStateProjector.Project(_catalog, _bootEntries, _bundledById, _started);
        _stateStore.Update(_ => projected);
    }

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

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await _runtime.DisposeAsync().ConfigureAwait(false);
        _lifecycleQueue.Dispose();
        CatalogStore.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _runtime.Dispose();
        _lifecycleQueue.Dispose();
        CatalogStore.Dispose();
    }
}
