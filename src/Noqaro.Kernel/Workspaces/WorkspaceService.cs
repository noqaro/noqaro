using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

using Microsoft.Extensions.Logging;

using Noqaro.Extensibility;
using Noqaro.Kernel.FileSystem;

using R3;
using Zio;

namespace Noqaro.Kernel.Workspaces;

public interface IWorkspaceCloseGuard
{
    Task<bool> CloseResourcesAsync(Func<ResourceUri, bool> predicate, CancellationToken cancellationToken);

    Task<bool> DeactivateWorkspaceTabsAsync(
        WorkspaceId leavingWorkspaceId,
        Func<ResourceUri, bool> predicate,
        CancellationToken cancellationToken) =>
        CloseResourcesAsync(predicate, cancellationToken);
}

public sealed class AllowAllWorkspaceCloseGuard : IWorkspaceCloseGuard
{
    private AllowAllWorkspaceCloseGuard() { }
    public static AllowAllWorkspaceCloseGuard Instance { get; } = new();

    public Task<bool> CloseResourcesAsync(Func<ResourceUri, bool> predicate, CancellationToken cancellationToken) =>
        Task.FromResult(true);
}

public sealed class WorkspaceService : IDisposable
{
    private static readonly ImmutableDictionary<string, string> EmptyStrings =
        ImmutableDictionary<string, string>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

    private readonly FileSystemRegistry _fileSystems;
    private readonly IDocuments _documents;
    private readonly IWorkspaceCloseGuard _closeGuard;
    private readonly ResourceWatcher _watcher;
    private readonly PathVariableService _pathVariables;
    private readonly WorkspaceAccessPolicy _accessPolicy;
    private readonly AppHome _home;
    private readonly WorkspaceCatalogStore? _catalogStore;
    private readonly WorkspaceSessionStore? _sessionStore;
    private readonly Func<ResourceScheme, (ExtensionId? ProviderId, bool IsInstalledDisabled)>? _schemeProviderResolver;
    private readonly ILogger<WorkspaceService> _logger;
    private readonly SynchronizedReactiveProperty<ImmutableArray<ManagedWorkspaceRecord>> _catalog = new([]);
    private readonly HashSet<ExtensionId> _storageOwners = [HostContract.WorkbenchOwner];
    private readonly AsyncLock _mutationLock = new();
    private readonly LifetimeDefinition _lifetime = new();
    private int _disposed;

    public WorkspaceService(
        AppHome home,
        FileSystemRegistry fileSystems,
        IDocuments documents,
        IWorkspaceCloseGuard? closeGuard,
        ResourceWatcher watcher,
        PathVariableService pathVariables,
        WorkspaceAccessPolicy accessPolicy,
        ILogger<WorkspaceService> logger,
        WorkspaceCatalogStore? catalogStore = null,
        WorkspaceSessionStore? sessionStore = null,
        Func<ResourceScheme, (ExtensionId? ProviderId, bool IsInstalledDisabled)>? schemeProviderResolver = null)
    {
        ArgumentNullException.ThrowIfNull(home);
        _home = home;
        _fileSystems = fileSystems;
        _documents = documents;
        _closeGuard = closeGuard ?? AllowAllWorkspaceCloseGuard.Instance;
        _watcher = watcher;
        _pathVariables = pathVariables;
        _accessPolicy = accessPolicy;
        _logger = logger;
        _catalogStore = catalogStore;
        _sessionStore = sessionStore;
        _schemeProviderResolver = schemeProviderResolver;

        _fileSystems.Changed.Subscribe(_ => ReconcileMountsForEnvironmentChange()).AttachTo(_lifetime.Lifetime);
        _pathVariables.GlobalEntries.Skip(1).Subscribe(_ => ReconcileMountsForEnvironmentChange()).AttachTo(_lifetime.Lifetime);
    }

    public IWorkspace CreateScoped(ExtensionId extensionId) =>
        new ScopedExtensionWorkspace(this, extensionId);

    public Task EnsureExtensionStorageAsync(ExtensionId extensionId, CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(async ct =>
        {
            if (!_storageOwners.Add(extensionId))
                return;

            if (Current.Id is { } workspaceId)
                await _home.EnsureWorkspaceExtensionStorageAsync(workspaceId, extensionId, ct).ConfigureAwait(false);
        }, cancellationToken);

    public HostWorkspaceState Current => _accessPolicy.HostState;
    public ReadOnlyReactiveProperty<HostWorkspaceState> HostState => _accessPolicy.State;
    public ReadOnlyReactiveProperty<ImmutableArray<ManagedWorkspaceRecord>> Catalog => _catalog;
    public ImmutableArray<HostWorkspaceMount> Mounts => Current.Mounts;

    public Task InitializeAsync(CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(async ct =>
        {
            if (_catalogStore is null)
                return;

            var snapshot = await _catalogStore.LoadAsync(ct).ConfigureAwait(false);
            _catalog.Value = SortCatalog(snapshot.Workspaces);

            if (snapshot.ActiveWorkspaceId is { } lastActiveId &&
                Current.IsEmpty &&
                FindWorkspace(lastActiveId) is { IsArchived: false } activeRecord)
            {
                await ActivateRecordCoreAsync(activeRecord, touchLastOpened: false, ct).ConfigureAwait(false);
            }
        }, cancellationToken);

    public bool TryFindMountForSource(ResourceUri source, [NotNullWhen(true)] out HostWorkspaceMount? mount) =>
        Current.TryFindMountForSource(source, out mount);

    public bool TryResolveWorkspacePath(ResourceUri source, out UPath workspacePath) =>
        Current.TryResolveWorkspacePath(source, out workspacePath);

    public bool TryResolveSourceUri(UPath workspacePath, out ResourceUri source) =>
        Current.TryResolveSourceUri(workspacePath, out source);

    public ManagedWorkspaceRecord? FindWorkspace(WorkspaceId id)
    {
        foreach (var item in _catalog.CurrentValue)
        {
            if (item.Id == id)
                return item;
        }
        return null;
    }

    public Task<ManagedWorkspaceRecord> CreateWorkspaceAsync(
        string name,
        bool activate = true,
        CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(async ct =>
        {
            var trimmed = string.IsNullOrWhiteSpace(name) ? "Workspace" : name.Trim();
            var record = new ManagedWorkspaceRecord(
                WorkspaceId.New(),
                trimmed,
                [],
                EmptyStrings,
                EmptyStrings,
                WorkspaceContract.DefaultExcludes,
                DateTimeOffset.UtcNow);

            if (activate)
            {
                if (!await ActivateRecordCoreAsync(record, touchLastOpened: false, ct).ConfigureAwait(false))
                    await UpsertCatalogRecordAsync(record, ct).ConfigureAwait(false);
            }
            else
            {
                await UpsertCatalogRecordAsync(record, ct).ConfigureAwait(false);
            }

            return FindWorkspace(record.Id) ?? record;
        }, cancellationToken);

    public Task<bool> SwitchWorkspaceAsync(WorkspaceId id, CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(async ct =>
        {
            if (Current.Id == id)
                return true;

            var record = FindWorkspace(id);
            if (record is null || record.IsArchived)
                return false;

            return await ActivateRecordCoreAsync(record, touchLastOpened: true, ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task<bool> RenameWorkspaceAsync(WorkspaceId id, string newName, CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(async ct =>
        {
            if (string.IsNullOrWhiteSpace(newName))
                return false;

            var existing = FindWorkspace(id);
            if (existing is null || existing.IsArchived)
                return false;

            var updated = existing with { Name = newName.Trim() };
            if (Current.Value is OpenHostWorkspace active && active.Id == id)
                ApplyHostState(active with { Name = updated.Name });

            await UpsertCatalogRecordAsync(updated, ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    public Task<bool> ArchiveWorkspaceAsync(WorkspaceId id, CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(async ct =>
        {
            var existing = FindWorkspace(id);
            if (existing is null)
                return false;

            if (existing.IsArchived)
                return true;

            if (Current.Id == id)
            {
                if (!await CloseAllOpenWorkspaceDocumentsAsync(ct, snapshotSession: true).ConfigureAwait(false))
                    return false;

                ApplyHostState(NoHostWorkspace.Instance);
            }

            var archived = existing with { ArchivedAtUtc = DateTimeOffset.UtcNow };
            await UpsertCatalogRecordAsync(archived, ct).ConfigureAwait(false);
            _logger.LogInformation("Archived managed workspace '{Name}' ({Id}).", existing.Name, id);
            return true;
        }, cancellationToken);

    public Task<bool> RestoreWorkspaceAsync(WorkspaceId id, CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(async ct =>
        {
            var existing = FindWorkspace(id);
            if (existing is null)
                return false;

            if (!existing.IsArchived)
                return true;

            var restored = existing with { ArchivedAtUtc = null };
            await UpsertCatalogRecordAsync(restored, ct).ConfigureAwait(false);
            _logger.LogInformation("Restored managed workspace '{Name}' ({Id}).", existing.Name, id);
            return true;
        }, cancellationToken);

    public Task<bool> DeleteWorkspaceAsync(WorkspaceId id, CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(async ct =>
        {
            var existing = FindWorkspace(id);
            if (existing is null || !existing.IsArchived)
                return false;

            _catalog.Value = SortCatalog(_catalog.CurrentValue.Remove(existing));
            await SaveCatalogAsync(ct).ConfigureAwait(false);

            if (_sessionStore is not null)
                await _sessionStore.DeleteSessionAsync(id, ct).ConfigureAwait(false);

            await _home.PurgeWorkspaceExtensionStorageAsync(id, ct).ConfigureAwait(false);

            _logger.LogInformation("Deleted archived workspace '{Name}' ({Id}).", existing.Name, id);
            return true;
        }, cancellationToken);

    public Task<ManagedWorkspaceRecord> ImportManifestAsync(
        WorkspaceManifest manifest,
        ImmutableDictionary<string, string>? localVariables = null,
        bool activate = true,
        CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(async ct =>
        {
            var record = new ManagedWorkspaceRecord(
                WorkspaceId.New(),
                string.IsNullOrWhiteSpace(manifest.Name) ? "Workspace" : manifest.Name.Trim(),
                manifest.Mounts,
                PathVariableService.NormalizeDictionary(localVariables),
                manifest.VariableHints,
                manifest.Excludes.IsDefaultOrEmpty ? WorkspaceContract.DefaultExcludes : manifest.Excludes,
                DateTimeOffset.UtcNow);

            if (activate)
            {
                if (!await ActivateRecordCoreAsync(record, touchLastOpened: false, ct).ConfigureAwait(false))
                    await UpsertCatalogRecordAsync(record, ct).ConfigureAwait(false);
            }
            else
            {
                await UpsertCatalogRecordAsync(record, ct).ConfigureAwait(false);
            }

            _logger.LogInformation("Imported workspace '{Name}' ({Id}, {Count} mounts).", record.Name, record.Id, record.Mounts.Length);
            return FindWorkspace(record.Id) ?? record;
        }, cancellationToken);

    public Task<PathVariableMutationResult> SetLocalVariableAsync(
        WorkspaceId workspaceId,
        string name,
        string value,
        CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync<PathVariableMutationResult>(async ct =>
        {
            if (!TemplateVariableName.IsValid(name))
                return new PathVariableInvalid($"Invalid variable name '{name}'.");

            var trimmed = value?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(trimmed))
                return new PathVariableInvalid("Variable value cannot be empty.");

            var record = FindWorkspace(workspaceId);
            if (record is null)
                return new PathVariableInvalid("Workspace does not exist.");
            if (record.IsArchived)
                return new PathVariableInvalid("Workspace is archived.");

            if (Current.Id == workspaceId && _pathVariables.IsVariableInUse(name))
                return new PathVariableInUse(name, _pathVariables.GetActiveMountPathsUsingVariable(name));

            var nextLocal = record.LocalVariables.Remove(name).SetItem(name, trimmed);
            var updated = record with { LocalVariables = nextLocal };

            if (Current.Value is OpenHostWorkspace active && active.Id == workspaceId)
            {
                var nextMounts = await ReconcileActiveMountsAsync(active.Mounts, nextLocal, ct).ConfigureAwait(false);
                ApplyHostState(active with { Mounts = nextMounts, LocalVariables = nextLocal });
            }

            await UpsertCatalogRecordAsync(updated, ct).ConfigureAwait(false);
            return new PathVariableUpdated();
        }, cancellationToken);

    public Task<PathVariableMutationResult> RemoveLocalVariableAsync(
        WorkspaceId workspaceId,
        string name,
        CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync<PathVariableMutationResult>(async ct =>
        {
            if (!TemplateVariableName.IsValid(name))
                return new PathVariableInvalid($"Invalid variable name '{name}'.");

            var record = FindWorkspace(workspaceId);
            if (record is null)
                return new PathVariableInvalid("Workspace does not exist.");
            if (record.IsArchived)
                return new PathVariableInvalid("Workspace is archived.");

            if (Current.Id == workspaceId && _pathVariables.IsVariableInUse(name))
                return new PathVariableInUse(name, _pathVariables.GetActiveMountPathsUsingVariable(name));

            var nextLocal = record.LocalVariables.Remove(name);
            var updated = record with { LocalVariables = nextLocal };

            if (Current.Value is OpenHostWorkspace active && active.Id == workspaceId)
            {
                var nextMounts = await ReconcileActiveMountsAsync(active.Mounts, nextLocal, ct).ConfigureAwait(false);
                ApplyHostState(active with { Mounts = nextMounts, LocalVariables = nextLocal });
            }

            await UpsertCatalogRecordAsync(updated, ct).ConfigureAwait(false);
            return new PathVariableUpdated();
        }, cancellationToken);

    public Task UpdateExcludesAsync(
        ImmutableArray<string> excludes,
        CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(async ct =>
        {
            if (Current.Value is not OpenHostWorkspace active || FindWorkspace(active.Id) is not { } record)
                return;

            var normalized = excludes.IsDefaultOrEmpty
                ? ImmutableArray<string>.Empty
                : [.. excludes.Where(static e => !string.IsNullOrWhiteSpace(e))
                    .Select(static e => e.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)];

            ApplyHostState(active with { Excludes = normalized });
            await UpsertCatalogRecordAsync(record with { Excludes = normalized }, ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task<WorkspaceMountResult> MountUriAsync(
        ResourceUri source,
        UPath? mountPath = null,
        MountMode mode = MountMode.ReadWrite,
        CancellationToken ct = default) =>
        MountAsync(ResourceLocation.FromUri(source), mountPath, mode, ct);

    public Task<WorkspaceMountResult> MountAsync(
        ResourceLocation source,
        UPath? mountPath = null,
        MountMode mode = MountMode.ReadWrite,
        CancellationToken ct = default) =>
        ExecuteSerializedAsync<WorkspaceMountResult>(async token =>
        {
            if (Current.Value is not OpenHostWorkspace active)
                return new MountRejected("No active workspace.");

            return await MountToWorkspaceCoreAsync(active.Id, source, mountPath, mode, token).ConfigureAwait(false);
        }, ct);

    public Task<WorkspaceMountResult> MountToWorkspaceAsync(
        WorkspaceId workspaceId,
        ResourceLocation source,
        UPath? mountPath = null,
        MountMode mode = MountMode.ReadWrite,
        CancellationToken ct = default) =>
        ExecuteSerializedAsync(token => MountToWorkspaceCoreAsync(workspaceId, source, mountPath, mode, token), ct);

    private async Task<WorkspaceMountResult> MountToWorkspaceCoreAsync(
        WorkspaceId workspaceId,
        ResourceLocation source,
        UPath? mountPath,
        MountMode mode,
        CancellationToken ct)
    {
        var record = FindWorkspace(workspaceId);
        if (record is null)
            return new MountRejected("Workspace does not exist.");
        if (record.IsArchived)
            return new MountRejected("Workspace is archived.");

        UPath targetPath;
        try
        {
            targetPath = mountPath is { IsNull: false } raw
                ? MountPath.Normalize(raw)
                : WorkspacePathRules.PickUniqueMountPath(
                    MountPath.DeriveMountName(source),
                    record.Mounts);
        }
        catch (ArgumentException ex)
        {
            return new MountRejected(ex.Message);
        }

        if (record.Mounts.Any(m => string.Equals(m.MountPath.FullName, targetPath.FullName, StringComparison.OrdinalIgnoreCase)))
            return new MountRejected($"Mount path '{targetPath}' is already occupied.");

        var expanded = _pathVariables.Expand(source, record.LocalVariables);
        if (expanded.Value is PathVariableResolved resolvedNew &&
            await TryFindExistingEquivalentMountAsync(record, resolvedNew.Uri, excludeIndex: -1, ct).ConfigureAwait(false) is { } duplicate)
        {
            return new MountAlreadyExists(duplicate);
        }

        ExtensionId? providerId = null;
        if (expanded.Value is PathVariableResolved r)
            (providerId, _) = _schemeProviderResolver?.Invoke(r.Uri.Scheme) ?? (null, false);

        var def = new MountDefinition(targetPath, source, mode, providerId);
        var resolvedMount = await ResolveMountAsync(def, record.LocalVariables, existingId: null, ct).ConfigureAwait(false);

        if (Current.Value is OpenHostWorkspace active && active.Id == workspaceId)
        {
            if (!resolvedMount.IsReady && resolvedMount.Resolution.Value is HostMountTargetUnavailable unavailable)
                return new MountRejected(unavailable.Reason);

            var nextActive = active with { Mounts = active.Mounts.Add(resolvedMount) };
            ApplyHostState(nextActive);
            await UpsertCatalogRecordAsync(record with { Mounts = [.. nextActive.Mounts.Select(static m => m.Definition)] }, ct).ConfigureAwait(false);
            _logger.LogInformation("Mounted '{Source}' at '{MountPath}' ({Mode}).", source, targetPath, mode);
            return new MountSucceeded(resolvedMount);
        }

        await UpsertCatalogRecordAsync(record with { Mounts = record.Mounts.Add(def) }, ct).ConfigureAwait(false);
        return new MountSucceeded(resolvedMount);
    }

    public Task<WorkspaceSourceUpdateResult> UpdateWorkspaceMountSourceAsync(
        WorkspaceId workspaceId,
        UPath mountPath,
        ResourceLocation newSource,
        CancellationToken ct = default) =>
        ExecuteSerializedAsync<WorkspaceSourceUpdateResult>(async token =>
        {
            var record = FindWorkspace(workspaceId);
            if (record is null)
                return new SourceUpdateRejected("Workspace does not exist.");
            if (record.IsArchived)
                return new SourceUpdateRejected("Workspace is archived.");

            if (Current.Value is OpenHostWorkspace active && active.Id == workspaceId)
            {
                var activeIdx = FindMountIndexByPath(active.Mounts, mountPath);
                if (activeIdx < 0)
                    return new SourceUpdateRejected($"Mount '{mountPath}' does not exist.");

                return await UpdateActiveMountSourceCoreAsync(active, record, activeIdx, newSource, token).ConfigureAwait(false);
            }

            var idx = FindDefinitionIndexByPath(record.Mounts, mountPath);
            if (idx < 0)
                return new SourceUpdateRejected($"Mount '{mountPath}' does not exist.");

            var expanded = _pathVariables.Expand(newSource, record.LocalVariables);
            if (expanded.Value is PathVariableResolved candidate &&
                await TryFindExistingEquivalentMountAsync(record, candidate.Uri, excludeIndex: idx, token).ConfigureAwait(false) is { } duplicate)
            {
                return new SourceAlreadyMounted(duplicate);
            }

            ExtensionId? providerId = null;
            if (expanded.Value is PathVariableResolved r)
                (providerId, _) = _schemeProviderResolver?.Invoke(r.Uri.Scheme) ?? (null, false);

            var updatedDef = record.Mounts[idx] with { Source = newSource, ProviderExtensionId = providerId };
            await UpsertCatalogRecordAsync(record with { Mounts = record.Mounts.SetItem(idx, updatedDef) }, token).ConfigureAwait(false);
            var preview = await ResolveMountAsync(updatedDef, record.LocalVariables, existingId: null, token).ConfigureAwait(false);
            return new SourceUpdated(preview);
        }, ct);

    private async Task<WorkspaceSourceUpdateResult> UpdateActiveMountSourceCoreAsync(
        OpenHostWorkspace active,
        ManagedWorkspaceRecord record,
        int index,
        ResourceLocation newSource,
        CancellationToken ct)
    {
        var existing = active.Mounts[index];
        var expanded = _pathVariables.Expand(newSource, record.LocalVariables);

        if (existing.ResolvedSource is { } currentUri)
        {
            if (expanded.Value is not PathVariableResolved nextResolved ||
                !_fileSystems.AreSameResource(currentUri, nextResolved.Uri))
            {
                return new SourceNotEquivalent();
            }

            var updatedReady = existing with { Definition = existing.Definition with { Source = newSource } };
            var nextActive = active with { Mounts = active.Mounts.SetItem(index, updatedReady) };
            ApplyHostState(nextActive);
            await UpsertCatalogRecordAsync(record with { Mounts = [.. nextActive.Mounts.Select(static m => m.Definition)] }, ct).ConfigureAwait(false);
            return new SourceUpdated(updatedReady);
        }

        if (expanded.Value is PathVariableResolved candidateUri &&
            await TryFindExistingEquivalentMountAsync(record, candidateUri.Uri, excludeIndex: index, ct).ConfigureAwait(false) is { } duplicate)
        {
            return new SourceAlreadyMounted(duplicate);
        }

        ExtensionId? providerId = null;
        if (expanded.Value is PathVariableResolved r)
            (providerId, _) = _schemeProviderResolver?.Invoke(r.Uri.Scheme) ?? (null, false);

        var repairedDef = existing.Definition with { Source = newSource, ProviderExtensionId = providerId };
        var repairedMount = await ResolveMountAsync(repairedDef, record.LocalVariables, existing.Id, ct).ConfigureAwait(false);
        if (!repairedMount.IsReady && repairedMount.Resolution.Value is HostMountTargetUnavailable unavailable)
            return new SourceUpdateRejected(unavailable.Reason);

        var repairedActive = active with { Mounts = active.Mounts.SetItem(index, repairedMount) };
        ApplyHostState(repairedActive);
        await UpsertCatalogRecordAsync(record with { Mounts = [.. repairedActive.Mounts.Select(static m => m.Definition)] }, ct).ConfigureAwait(false);
        return new SourceUpdated(repairedMount);
    }

    public Task<bool> UnmountFromWorkspaceAsync(
        WorkspaceId workspaceId,
        UPath mountPath,
        CancellationToken ct = default) =>
        ExecuteSerializedAsync(async token =>
        {
            var record = FindWorkspace(workspaceId);
            if (record is null || record.IsArchived)
                return false;

            if (Current.Value is OpenHostWorkspace active && active.Id == workspaceId)
            {
                var idx = FindMountIndexByPath(active.Mounts, mountPath);
                if (idx < 0)
                    return false;

                var target = active.Mounts[idx];
                if (!await CloseMountDocumentsAsync(target, token).ConfigureAwait(false))
                    return false;

                var nextActive = active with { Mounts = active.Mounts.RemoveAt(idx) };
                ApplyHostState(nextActive);
                await UpsertCatalogRecordAsync(record with { Mounts = [.. nextActive.Mounts.Select(static m => m.Definition)] }, token).ConfigureAwait(false);
                return true;
            }

            var nextDefs = record.Mounts.RemoveAll(m =>
                string.Equals(m.MountPath.FullName, mountPath.FullName, StringComparison.OrdinalIgnoreCase));
            if (nextDefs.Length == record.Mounts.Length)
                return false;

            await UpsertCatalogRecordAsync(record with { Mounts = nextDefs }, token).ConfigureAwait(false);
            return true;
        }, ct);

    public Task<bool> ToggleWorkspaceMountModeAsync(
        WorkspaceId workspaceId,
        UPath mountPath,
        CancellationToken ct = default) =>
        ExecuteSerializedAsync(async token =>
        {
            if (Current.Id == workspaceId || FindWorkspace(workspaceId) is not { IsArchived: false } record)
                return false;

            var idx = FindDefinitionIndexByPath(record.Mounts, mountPath);
            if (idx < 0)
                return false;

            var def = record.Mounts[idx];
            var toggled = def with { Mode = def.Mode == MountMode.ReadWrite ? MountMode.ReadOnly : MountMode.ReadWrite };
            await UpsertCatalogRecordAsync(record with { Mounts = record.Mounts.SetItem(idx, toggled) }, token).ConfigureAwait(false);
            return true;
        }, ct);

    public Task<bool> RenameWorkspaceMountPathAsync(
        WorkspaceId workspaceId,
        UPath currentMountPath,
        string newMountNameOrPath,
        CancellationToken ct = default) =>
        ExecuteSerializedAsync(async token =>
        {
            if (Current.Id == workspaceId ||
                !MountPath.TryNormalize(newMountNameOrPath, out var nextPath) ||
                FindWorkspace(workspaceId) is not { IsArchived: false } record)
            {
                return false;
            }

            if (string.Equals(currentMountPath.FullName, nextPath.FullName, StringComparison.Ordinal))
                return true;

            var conflict = record.Mounts.Any(m =>
                !string.Equals(m.MountPath.FullName, currentMountPath.FullName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(m.MountPath.FullName, nextPath.FullName, StringComparison.OrdinalIgnoreCase));
            if (conflict)
                return false;

            var idx = FindDefinitionIndexByPath(record.Mounts, currentMountPath);
            if (idx < 0)
                return false;

            var nextMounts = record.Mounts.SetItem(idx, record.Mounts[idx] with { MountPath = nextPath });
            await UpsertCatalogRecordAsync(record with { Mounts = nextMounts }, token).ConfigureAwait(false);
            return true;
        }, ct);

    public Task<bool> UnmountAsync(MountId mountId, CancellationToken ct = default) =>
        ExecuteSerializedAsync(async token =>
        {
            if (Current.Value is not OpenHostWorkspace active ||
                !Current.TryFindMountById(mountId, out var target))
            {
                return false;
            }

            if (!await CloseMountDocumentsAsync(target, token).ConfigureAwait(false))
                return false;

            var nextActive = active with { Mounts = active.Mounts.Remove(target) };
            ApplyHostState(nextActive);
            if (FindWorkspace(active.Id) is { } record)
                await UpsertCatalogRecordAsync(record with { Mounts = [.. nextActive.Mounts.Select(static m => m.Definition)] }, token).ConfigureAwait(false);

            _logger.LogInformation("Unmounted '{MountPath}' ({MountId}).", target.MountPath, mountId);
            return true;
        }, ct);

    public async Task<FileSystemConnectResult> ConnectMountAsync(MountId mountId, CancellationToken ct = default)
    {
        if (!Current.TryFindMountById(mountId, out var mount) || mount.TargetSource is not { } target)
            return new FileSystemDisconnected("Mount is unavailable.");

        var result = await _fileSystems.ConnectAsync(target.Scheme, FileSystemConnectMode.Interactive, ct).ConfigureAwait(false);
        await RetryMountAsync(mountId, ct).ConfigureAwait(false);
        return result;
    }

    public Task<bool> RetryMountAsync(MountId mountId, CancellationToken ct = default) =>
        ExecuteSerializedAsync(async token =>
        {
            if (Current.Value is not OpenHostWorkspace active)
                return false;

            var index = FindMountIndex(active.Mounts, mountId);
            if (index < 0)
                return false;

            var existing = active.Mounts[index];
            var updated = await ResolveMountAsync(existing.Definition, active.LocalVariables, existing.Id, token).ConfigureAwait(false);
            if (updated.ResolvedSource is { } targetUri)
            {
                for (var i = 0; i < active.Mounts.Length; i++)
                {
                    if (i != index &&
                        active.Mounts[i].ResolvedSource is { } siblingUri &&
                        _fileSystems.AreSameResource(siblingUri, targetUri))
                    {
                        updated = updated with
                        {
                            Resolution = new HostMountConflict($"Target '{targetUri}' is already mounted at '{active.Mounts[i].MountPath}'.")
                        };
                        break;
                    }
                }
            }

            var nextActive = active with { Mounts = active.Mounts.SetItem(index, updated) };
            ApplyHostState(nextActive);
            if (FindWorkspace(active.Id) is { } record)
                await UpsertCatalogRecordAsync(record with { Mounts = [.. nextActive.Mounts.Select(static m => m.Definition)] }, token).ConfigureAwait(false);

            return updated.IsReady;
        }, ct);

    public Task<bool> CloseAsync(CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(async token =>
        {
            var current = Current;
            if (current.IsEmpty)
                return true;

            if (!await CloseAllOpenWorkspaceDocumentsAsync(token).ConfigureAwait(false))
                return false;

            ApplyHostState(NoHostWorkspace.Instance);
            await SaveCatalogAsync(token).ConfigureAwait(false);
            _logger.LogInformation("Closed workspace '{Name}'.", current.Name);
            return true;
        }, cancellationToken);

    public async Task<WorkspaceSessionRecord?> LoadSessionAsync(CancellationToken cancellationToken = default)
    {
        if (_sessionStore is null)
            return null;

        var id = Current.Id ?? WorkspacePathRules.EmptySessionId;
        return await _sessionStore.LoadSessionAsync(id, cancellationToken).ConfigureAwait(false);
    }

    public Task<WorkspaceSessionRecord?> LoadSessionAsync(WorkspaceId workspaceId, CancellationToken cancellationToken = default) =>
        _sessionStore is null
            ? Task.FromResult<WorkspaceSessionRecord?>(null)
            : _sessionStore.LoadSessionAsync(workspaceId, cancellationToken);

    public async Task SaveSessionAsync(WorkspaceSessionRecord session, CancellationToken cancellationToken = default)
    {
        if (_sessionStore is null)
            return;

        await _sessionStore.SaveSessionAsync(session, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ImmutableArray<string>> LoadExpandedPathsAsync(CancellationToken cancellationToken = default) =>
        (await LoadSessionAsync(cancellationToken).ConfigureAwait(false))?.ExpandedPaths ?? [];

    public async Task SaveExpandedPathsAsync(IEnumerable<string> expandedPaths, CancellationToken cancellationToken = default)
    {
        if (_sessionStore is null)
            return;

        ImmutableArray<string> normalized = [.. expandedPaths.Distinct(StringComparer.Ordinal)];
        var id = Current.Id ?? WorkspacePathRules.EmptySessionId;
        await _sessionStore.UpdateExpandedPathsAsync(id, normalized, cancellationToken).ConfigureAwait(false);
    }

    public Task SaveOpenTabsAsync(
        WorkspaceId workspaceId,
        ImmutableArray<WorkspaceOpenTabRecord> openTabs,
        WorkspaceOpenTabRecord? activeTab,
        CancellationToken cancellationToken = default) =>
        _sessionStore is null
            ? Task.CompletedTask
            : _sessionStore.UpdateOpenTabsAsync(workspaceId, openTabs, activeTab, cancellationToken);

    private async Task<bool> ActivateRecordCoreAsync(
        ManagedWorkspaceRecord record,
        bool touchLastOpened,
        CancellationToken ct)
    {
        if (!await CloseAllOpenWorkspaceDocumentsAsync(ct).ConfigureAwait(false))
            return false;

        var mounts = await ResolveMountsAsync(record.Mounts, record.LocalVariables, ct).ConfigureAwait(false);
        var effectiveRecord = touchLastOpened ? record with { LastOpenedUtc = DateTimeOffset.UtcNow } : record;

        foreach (var owner in _storageOwners)
            await _home.EnsureWorkspaceExtensionStorageAsync(effectiveRecord.Id, owner, ct).ConfigureAwait(false);

        ApplyHostState(new OpenHostWorkspace(effectiveRecord.Id, effectiveRecord.Name, mounts, effectiveRecord.LocalVariables, effectiveRecord.Excludes));
        await UpsertCatalogRecordAsync(effectiveRecord, ct).ConfigureAwait(false);
        _logger.LogInformation("Activated workspace '{Name}' ({Id}, {Count} mounts).", effectiveRecord.Name, effectiveRecord.Id, mounts.Length);
        return true;
    }

    private async Task<HostWorkspaceMount?> TryFindExistingEquivalentMountAsync(
        ManagedWorkspaceRecord record,
        ResourceUri candidateUri,
        int excludeIndex,
        CancellationToken ct)
    {
        if (Current.Value is OpenHostWorkspace active && active.Id == record.Id)
        {
            for (var i = 0; i < active.Mounts.Length; i++)
            {
                if (i != excludeIndex &&
                    active.Mounts[i].ResolvedSource is { } existingUri &&
                    _fileSystems.AreSameResource(existingUri, candidateUri))
                {
                    return active.Mounts[i];
                }
            }
            return null;
        }

        for (var i = 0; i < record.Mounts.Length; i++)
        {
            if (i == excludeIndex)
                continue;

            var def = record.Mounts[i];
            if (_pathVariables.Expand(def.Source, record.LocalVariables).Value is PathVariableResolved sibling &&
                _fileSystems.AreSameResource(sibling.Uri, candidateUri))
            {
                return await ResolveMountAsync(def, record.LocalVariables, existingId: null, ct).ConfigureAwait(false);
            }
        }

        return null;
    }

    private async Task<ImmutableArray<HostWorkspaceMount>> ResolveMountsAsync(
        ImmutableArray<MountDefinition> definitions,
        ImmutableDictionary<string, string> localVariables,
        CancellationToken ct)
    {
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTargets = new List<(ResourceUri Uri, UPath MountPath)>(definitions.Length);
        var builder = ImmutableArray.CreateBuilder<HostWorkspaceMount>(definitions.Length);

        foreach (var def in definitions)
        {
            if (!seenPaths.Add(def.MountPath.FullName))
            {
                builder.Add(new HostWorkspaceMount(
                    MountId.New(),
                    def,
                    new HostMountConflict($"Duplicate mount path '{def.MountPath}'.")));
                continue;
            }

            var resolved = await ResolveMountAsync(def, localVariables, existingId: null, ct).ConfigureAwait(false);
            if (resolved.ResolvedSource is { } uri)
            {
                var conflictIdx = seenTargets.FindIndex(t => _fileSystems.AreSameResource(t.Uri, uri));
                if (conflictIdx >= 0)
                {
                    resolved = resolved with
                    {
                        Resolution = new HostMountConflict($"Target '{uri}' is already mounted at '{seenTargets[conflictIdx].MountPath}'.")
                    };
                }
                else
                {
                    seenTargets.Add((uri, resolved.MountPath));
                }
            }

            builder.Add(resolved);
        }

        return builder.ToImmutable();
    }

    private async Task<ImmutableArray<HostWorkspaceMount>> ReconcileActiveMountsAsync(
        ImmutableArray<HostWorkspaceMount> currentMounts,
        ImmutableDictionary<string, string> localVariables,
        CancellationToken ct)
    {
        var seenTargets = new List<(ResourceUri Uri, UPath MountPath)>(currentMounts.Length);
        foreach (var mount in currentMounts)
        {
            if (mount.ResolvedSource is { } existingUri)
                seenTargets.Add((existingUri, mount.MountPath));
        }

        var builder = ImmutableArray.CreateBuilder<HostWorkspaceMount>(currentMounts.Length);
        foreach (var mount in currentMounts)
        {
            if (mount.Resolution.Value is HostMountConnectionRequired or HostMountUnresolvedVariables or HostMountConflict or HostMountMissingFileSystem or HostMountAmbiguousFileSystem or HostMountTargetUnavailable)
            {
                var candidate = await ResolveMountAsync(mount.Definition, localVariables, mount.Id, ct).ConfigureAwait(false);
                if (candidate.ResolvedSource is { } uri)
                {
                    var conflictIdx = seenTargets.FindIndex(t => t.MountPath != candidate.MountPath && _fileSystems.AreSameResource(t.Uri, uri));
                    if (conflictIdx >= 0)
                    {
                        candidate = candidate with
                        {
                            Resolution = new HostMountConflict($"Target '{uri}' is already mounted at '{seenTargets[conflictIdx].MountPath}'.")
                        };
                    }
                    else if (!seenTargets.Any(t => t.MountPath == candidate.MountPath))
                    {
                        seenTargets.Add((uri, candidate.MountPath));
                    }
                }
                builder.Add(candidate);
            }
            else if (mount.ResolvedSource is { } resolvedUri &&
                     (_fileSystems.Find(resolvedUri.Scheme) is null || !_fileSystems.IsConnected(resolvedUri.Scheme)))
            {
                builder.Add(await ResolveMountAsync(mount.Definition, localVariables, mount.Id, ct).ConfigureAwait(false));
            }
            else
            {
                builder.Add(mount);
            }
        }

        return builder.ToImmutable();
    }

    private async Task<HostWorkspaceMount> ResolveMountAsync(
        MountDefinition definition,
        ImmutableDictionary<string, string> localVariables,
        MountId? existingId,
        CancellationToken ct)
    {
        var id = existingId ?? MountId.New();
        var expanded = _pathVariables.Expand(definition.Source, localVariables);
        switch (expanded)
        {
            case PathVariableMissing missingVars:
                return new HostWorkspaceMount(
                    id,
                    definition,
                    new HostMountUnresolvedVariables(missingVars.VariableNames));

            case PathVariableInvalidResult invalidResult:
                return new HostWorkspaceMount(
                    id,
                    definition,
                    new HostMountTargetUnavailable(invalidResult.Reason));
        }

        var resolvedUri = ((PathVariableResolved)expanded.Value).Uri;
        if (_fileSystems.IsAmbiguous(resolvedUri.Scheme))
        {
            var providers = _fileSystems.GetProviders(resolvedUri.Scheme)
                .Select(static p => p.Owner)
                .ToImmutableArray();
            return new HostWorkspaceMount(
                id,
                definition,
                new HostMountAmbiguousFileSystem(resolvedUri, providers));
        }

        if (_fileSystems.Find(resolvedUri.Scheme) is not { } rootFs)
        {
            var (providerId, isDisabled) = _schemeProviderResolver?.Invoke(resolvedUri.Scheme)
                                           ?? (definition.ProviderExtensionId, false);
            return new HostWorkspaceMount(
                id,
                definition with { ProviderExtensionId = providerId ?? definition.ProviderExtensionId },
                new HostMountMissingFileSystem(
                    resolvedUri.Scheme,
                    providerId ?? definition.ProviderExtensionId,
                    isDisabled));
        }

        if (_fileSystems.NeedsSilentConnect(resolvedUri.Scheme))
            await _fileSystems.ConnectAsync(resolvedUri.Scheme, FileSystemConnectMode.Silent, ct).ConfigureAwait(false);

        if (_fileSystems.TryGetConnectionState(resolvedUri.Scheme, out var connState) &&
            connState.Value is not FileSystemConnected)
        {
            return new HostWorkspaceMount(
                id,
                definition,
                new HostMountConnectionRequired(resolvedUri, connState));
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            if (await rootFs.DirectoryExistsAsync(resolvedUri.Path, ct).ConfigureAwait(false))
            {
                var isCaseSensitive = _fileSystems.IsCaseSensitive(resolvedUri.Scheme);
                var effectiveMode = _fileSystems.IsReadOnly(resolvedUri.Scheme) ? MountMode.ReadOnly : definition.Mode;
                return new HostWorkspaceMount(id, definition, new HostMountReady(resolvedUri, effectiveMode, isCaseSensitive));
            }

            if (await rootFs.FileExistsAsync(resolvedUri.Path, ct).ConfigureAwait(false))
            {
                return new HostWorkspaceMount(
                    id,
                    definition,
                    new HostMountTargetUnavailable($"'{resolvedUri}' is not a directory."));
            }

            return new HostWorkspaceMount(
                id,
                definition,
                new HostMountTargetUnavailable($"Directory '{resolvedUri}' was not found."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new HostWorkspaceMount(
                id,
                definition,
                new HostMountTargetUnavailable(ex.Message));
        }
    }

    private void ApplyHostState(HostWorkspaceState nextState)
    {
        _accessPolicy.Update(nextState);
        _watcher.SyncWorkspaceDirectories(
            nextState.Mounts
                .Where(static m => m.ResolvedSource is not null)
                .Select(static m => m.ResolvedSource!.Value));
    }

    private async Task UpsertCatalogRecordAsync(ManagedWorkspaceRecord record, CancellationToken ct)
    {
        var current = _catalog.CurrentValue;
        var index = -1;
        for (var i = 0; i < current.Length; i++)
        {
            if (current[i].Id == record.Id)
            {
                index = i;
                break;
            }
        }

        var updated = index >= 0 ? current.SetItem(index, record) : current.Add(record);
        _catalog.Value = SortCatalog(updated);
        await SaveCatalogAsync(ct).ConfigureAwait(false);
    }

    private Task SaveCatalogAsync(CancellationToken ct) =>
        _catalogStore is not null
            ? _catalogStore.SaveAsync(_catalog.CurrentValue, Current.Id, ct)
            : Task.CompletedTask;

    private static ImmutableArray<ManagedWorkspaceRecord> SortCatalog(ImmutableArray<ManagedWorkspaceRecord> items) =>
        [.. items.OrderByDescending(static w => w.LastOpenedUtc).ThenBy(static w => w.Name, StringComparer.OrdinalIgnoreCase)];

    private Task<bool> CloseAllOpenWorkspaceDocumentsAsync(CancellationToken cancellationToken, bool snapshotSession = true)
    {
        var current = Current;
        if (current.Mounts.IsDefaultOrEmpty)
            return Task.FromResult(true);

        var leavingId = snapshotSession ? current.Id : null;
        return CloseMatchingDocumentsAsync(
            _closeGuard,
            _documents,
            uri => current.ContainsSource(uri, _fileSystems.IsCaseSensitive),
            cancellationToken,
            leavingId);
    }

    private Task<bool> CloseMountDocumentsAsync(HostWorkspaceMount mount, CancellationToken cancellationToken) =>
        CloseMatchingDocumentsAsync(
            _closeGuard,
            _documents,
            uri => mount.ContainsSource(uri, mount.TargetSource is { } target && _fileSystems.IsCaseSensitive(target.Scheme)),
            cancellationToken);

    internal static async Task<bool> CloseMatchingDocumentsAsync(
        IWorkspaceCloseGuard closeGuard,
        IDocuments documents,
        Func<ResourceUri, bool> predicate,
        CancellationToken cancellationToken,
        WorkspaceId? deactivatingWorkspaceId = null)
    {
        var tabsClosed = deactivatingWorkspaceId is { } leavingId
            ? await closeGuard.DeactivateWorkspaceTabsAsync(leavingId, predicate, cancellationToken).ConfigureAwait(false)
            : await closeGuard.CloseResourcesAsync(predicate, cancellationToken).ConfigureAwait(false);
        if (!tabsClosed)
            return false;

        foreach (var openDocument in documents.OpenDocuments.CurrentValue)
        {
            if (predicate(openDocument.Resource))
                await documents.CloseAsync(openDocument.Id).ConfigureAwait(false);
        }

        return true;
    }

    private static int FindMountIndex(ImmutableArray<HostWorkspaceMount> mounts, MountId mountId)
    {
        for (var i = 0; i < mounts.Length; i++)
        {
            if (mounts[i].Id == mountId)
                return i;
        }
        return -1;
    }

    private static int FindMountIndexByPath(ImmutableArray<HostWorkspaceMount> mounts, UPath mountPath)
    {
        for (var i = 0; i < mounts.Length; i++)
        {
            if (string.Equals(mounts[i].MountPath.FullName, mountPath.FullName, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private static int FindDefinitionIndexByPath(ImmutableArray<MountDefinition> mounts, UPath mountPath)
    {
        for (var i = 0; i < mounts.Length; i++)
        {
            if (string.Equals(mounts[i].MountPath.FullName, mountPath.FullName, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private async Task<T> ExecuteSerializedAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        using (await _mutationLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
            return await action(cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteSerializedAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        using (await _mutationLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
            await action(cancellationToken).ConfigureAwait(false);
    }

    private void ReconcileMountsForEnvironmentChange()
    {
        if (Volatile.Read(ref _disposed) != 0 || Current.IsEmpty)
            return;

        _lifetime.Lifetime.RunBackground(
            ct => ExecuteSerializedAsync(async token =>
            {
                if (Current.Value is not OpenHostWorkspace active || active.Mounts.IsDefaultOrEmpty)
                    return;

                var reconciled = await ReconcileActiveMountsAsync(active.Mounts, active.LocalVariables, token).ConfigureAwait(false);
                if (!reconciled.SequenceEqual(active.Mounts))
                    ApplyHostState(active with { Mounts = reconciled });
            }, ct),
            ex => _logger.LogWarning(ex, "Could not reconcile workspace mounts after environment change."));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _lifetime.Dispose();
        _mutationLock.Dispose();
        _catalog.Dispose();
    }

    private sealed class ScopedExtensionWorkspace : IWorkspace, IDisposable
    {
        private readonly WorkspaceService _owner;
        private readonly ExtensionId _extensionId;
        private readonly Lock _gate = new();
        private readonly SynchronizedReactiveProperty<WorkspaceState> _state;
        private readonly IDisposable _subscription;
        private (WorkspaceId WorkspaceId, IExtensionStorage Storage)? _cachedStorage;

        public ScopedExtensionWorkspace(WorkspaceService owner, ExtensionId extensionId)
        {
            _owner = owner;
            _extensionId = extensionId;
            _state = new SynchronizedReactiveProperty<WorkspaceState>(Project(owner.Current));
            _subscription = owner.HostState.Skip(1).Subscribe(next => _state.Value = Project(next));
        }

        public ReadOnlyReactiveProperty<WorkspaceState> State => _state;

        public Observable<WorkspaceFileEvent> WatchFiles(WorkspaceFileWatchOptions options) =>
            WorkspaceFileWatchPipeline.Create(_owner, _owner._watcher, _owner._fileSystems, options);

        private WorkspaceState Project(HostWorkspaceState hostState) =>
            hostState.ToPublicState(ResolveStorage);

        private IExtensionStorage ResolveStorage(WorkspaceId workspaceId)
        {
            lock (_gate)
            {
                if (_cachedStorage is { } cached && cached.WorkspaceId == workspaceId)
                    return cached.Storage;

                var storage = _owner._home.GetWorkspaceExtensionStorage(workspaceId, _extensionId);
                _cachedStorage = (workspaceId, storage);
                return storage;
            }
        }

        public void Dispose()
        {
            _subscription.Dispose();
            _state.Dispose();
        }
    }
}
