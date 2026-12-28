using System.Collections.Immutable;
using Generator.Equals;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Workspace;
using R3;

namespace Noqaro.Workbench.Editors;

[Equatable]
internal sealed partial record PersistedTabSnapshot(
    [property: OrderedEquality] ImmutableArray<WorkspaceOpenTabRecord> OpenTabs,
    WorkspaceOpenTabRecord? ActiveTab);

internal enum TabSessionLifecyclePhase
{
    Restoring,
    Active,
    ShuttingDown
}

internal sealed class WorkspaceTabSessionPersistence : IDisposable
{
    private readonly WorkbenchTabHost _tabHost;
    private readonly WorkspaceAccessPolicy _workspacePolicy;
    private readonly FileSystemRegistry _fileSystems;
    private readonly WorkspaceStateStorage? _stateStorage;
    private readonly IUiDispatcher _ui;
    private readonly Lock _gate = new();
    private readonly Dictionary<WorkspaceId, PersistedTabSnapshot> _lastPersisted = [];
    private readonly Dictionary<WorkspaceId, List<WorkspaceOpenTabRecord>> _pendingTabsByWorkspace = [];
    private readonly Dictionary<WorkspaceId, WorkspaceOpenTabRecord> _pendingActiveByWorkspace = [];
    private readonly AsyncDebouncer _persistDebouncer;
    private readonly IDisposable _layoutSubscription;

    private TabSessionLifecyclePhase _phase = TabSessionLifecyclePhase.Restoring;
    private WorkspaceId? _frozenLeavingWorkspaceId;
    private int _restoreDepth;
    private bool _disposed;

    public WorkspaceTabSessionPersistence(
        WorkbenchTabHost tabHost,
        WorkspaceAccessPolicy workspacePolicy,
        FileSystemRegistry fileSystems,
        IUiDispatcher ui,
        ILogger<WorkspaceTabSessionPersistence> logger,
        WorkspaceStateStorage? stateStorage = null,
        TimeProvider? timeProvider = null)
    {
        _tabHost = tabHost;
        _workspacePolicy = workspacePolicy;
        _fileSystems = fileSystems;
        _stateStorage = stateStorage;
        _ui = ui;

        _persistDebouncer = new AsyncDebouncer(
            TimeSpan.FromMilliseconds(250),
            PersistActiveWorkspaceAsync,
            ex => logger.LogWarning(ex, "Failed to persist open workspace tabs."),
            timeProvider);

        _layoutSubscription = _tabHost.TabLayoutChanged.Subscribe(_ => OnTabLayoutChanged());
    }

    public WorkspaceStateStorage? Storage => _stateStorage;

    public IDisposable EnterRestoreScope()
    {
        lock (_gate)
        {
            _restoreDepth++;
            if (_phase != TabSessionLifecyclePhase.ShuttingDown)
                _phase = TabSessionLifecyclePhase.Restoring;
        }

        return Disposable.Create(() =>
        {
            lock (_gate)
            {
                _restoreDepth = Math.Max(0, _restoreDepth - 1);
                if (_restoreDepth == 0 && _phase != TabSessionLifecyclePhase.ShuttingDown)
                    _phase = TabSessionLifecyclePhase.Active;
            }
        });
    }

    public void ClearFrozenWorkspace(WorkspaceId nextWorkspaceId)
    {
        lock (_gate)
        {
            if (_frozenLeavingWorkspaceId is { } frozen && frozen != nextWorkspaceId)
                _frozenLeavingWorkspaceId = null;
        }
    }

    public void SetPendingTabs(
        WorkspaceId workspaceId,
        ImmutableArray<WorkspaceOpenTabRecord> pendingTabs,
        WorkspaceOpenTabRecord? pendingActiveTab)
    {
        lock (_gate)
        {
            if (pendingTabs.IsDefaultOrEmpty)
            {
                _pendingTabsByWorkspace.Remove(workspaceId);
                _pendingActiveByWorkspace.Remove(workspaceId);
                return;
            }

            _pendingTabsByWorkspace[workspaceId] = [.. pendingTabs];
            if (pendingActiveTab is { } active)
                _pendingActiveByWorkspace[workspaceId] = active;
            else
                _pendingActiveByWorkspace.Remove(workspaceId);
        }
    }

    public (ImmutableArray<WorkspaceOpenTabRecord> Tabs, WorkspaceOpenTabRecord? ActiveTab) TakePendingTabsForScheme(
        WorkspaceId workspaceId,
        ResourceScheme scheme)
    {
        lock (_gate)
        {
            if (!_pendingTabsByWorkspace.TryGetValue(workspaceId, out var list) || list.Count == 0)
                return ([], null);

            var taken = ImmutableArray.CreateBuilder<WorkspaceOpenTabRecord>();
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (list[i].Resource.Scheme == scheme)
                    taken.Add(list[i]);
            }

            if (taken.Count == 0)
                return ([], null);

            taken.Reverse();
            list.RemoveAll(r => r.Resource.Scheme == scheme);
            if (list.Count == 0)
                _pendingTabsByWorkspace.Remove(workspaceId);

            WorkspaceOpenTabRecord? active = null;
            if (_pendingActiveByWorkspace.TryGetValue(workspaceId, out var candidate) &&
                candidate.Resource.Scheme == scheme)
            {
                active = candidate;
                _pendingActiveByWorkspace.Remove(workspaceId);
            }

            return (taken.ToImmutable(), active);
        }
    }

    public Task PersistActiveWorkspaceNowAsync(CancellationToken cancellationToken = default) =>
        PersistActiveWorkspaceCoreAsync(forceEvenIfFrozen: true, cancellationToken);

    public async Task CommitLeavingWorkspaceAsync(
        WorkspaceId leavingWorkspaceId,
        Func<ResourceUri, bool> predicate,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_disposed || _phase == TabSessionLifecyclePhase.ShuttingDown)
                return;

            _frozenLeavingWorkspaceId = leavingWorkspaceId;
        }

        if (_stateStorage is null)
            return;

        var snapshot = await CaptureSnapshotOnUiAsync(leavingWorkspaceId, predicate).ConfigureAwait(false);
        await WriteSnapshotIfChangedAsync(leavingWorkspaceId, snapshot, forceWrite: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task CommitShutdownAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _phase = TabSessionLifecyclePhase.ShuttingDown;
        }

        if (_stateStorage is null)
            return;

        var activeWorkspace = _workspacePolicy.HostState;
        var workspaceId = activeWorkspace.Id ?? WorkspacePathRules.EmptySessionId;
        Func<ResourceUri, bool>? filter = activeWorkspace.IsEmpty
            ? null
            : uri => activeWorkspace.ContainsSource(uri, _fileSystems.IsCaseSensitive);

        var snapshot = await CaptureSnapshotOnUiAsync(workspaceId, filter).ConfigureAwait(false);
        await WriteSnapshotIfChangedAsync(workspaceId, snapshot, forceWrite: true, cancellationToken).ConfigureAwait(false);
    }

    private void OnTabLayoutChanged()
    {
        var currentWorkspaceId = _workspacePolicy.HostState.Id ?? WorkspacePathRules.EmptySessionId;
        lock (_gate)
        {
            if (_disposed ||
                _phase != TabSessionLifecyclePhase.Active ||
                _restoreDepth > 0 ||
                _frozenLeavingWorkspaceId == currentWorkspaceId)
            {
                return;
            }
        }

        _persistDebouncer.Trigger();
    }

    private Task PersistActiveWorkspaceAsync(CancellationToken cancellationToken) =>
        PersistActiveWorkspaceCoreAsync(forceEvenIfFrozen: false, cancellationToken);

    private async Task PersistActiveWorkspaceCoreAsync(bool forceEvenIfFrozen, CancellationToken cancellationToken)
    {
        if (_stateStorage is null)
            return;

        var activeWorkspace = _workspacePolicy.HostState;
        var workspaceId = activeWorkspace.Id ?? WorkspacePathRules.EmptySessionId;

        lock (_gate)
        {
            if (_disposed || _phase == TabSessionLifecyclePhase.ShuttingDown || _restoreDepth > 0)
                return;

            if (!forceEvenIfFrozen && _frozenLeavingWorkspaceId == workspaceId)
                return;

            if (forceEvenIfFrozen && _frozenLeavingWorkspaceId == workspaceId)
                _frozenLeavingWorkspaceId = null;
        }

        Func<ResourceUri, bool>? filter = activeWorkspace.IsEmpty
            ? null
            : uri => activeWorkspace.ContainsSource(uri, _fileSystems.IsCaseSensitive);

        var snapshot = await CaptureSnapshotOnUiAsync(workspaceId, filter).ConfigureAwait(false);
        await WriteSnapshotIfChangedAsync(workspaceId, snapshot, forceWrite: false, cancellationToken).ConfigureAwait(false);
    }

    private Task<PersistedTabSnapshot> CaptureSnapshotOnUiAsync(WorkspaceId workspaceId, Func<ResourceUri, bool>? resourceFilter) =>
        _ui.InvokeAsync(() =>
        {
            var openTabs = ImmutableArray.CreateBuilder<WorkspaceOpenTabRecord>();
            WorkspaceOpenTabRecord? activeRecord = null;
            var selectedTab = _tabHost.SelectedDocumentTab;

            foreach (var tab in _tabHost.DocumentTabs)
            {
                if (tab.Resource.Scheme == ResourceScheme.Untitled)
                    continue;

                if (resourceFilter is not null && !resourceFilter(tab.Resource))
                    continue;

                var record = new WorkspaceOpenTabRecord(tab.Resource, tab.EditorId);
                openTabs.Add(record);
                if (ReferenceEquals(tab, selectedTab))
                    activeRecord = record;
            }

            lock (_gate)
            {
                if (_pendingTabsByWorkspace.TryGetValue(workspaceId, out var pendingList))
                {
                    foreach (var pending in pendingList)
                    {
                        if (resourceFilter is not null && !resourceFilter(pending.Resource))
                            continue;

                        var alreadyOpen = false;
                        foreach (var existing in openTabs)
                        {
                            if (existing.EditorId == pending.EditorId &&
                                _fileSystems.AreSameResource(existing.Resource, pending.Resource))
                            {
                                alreadyOpen = true;
                                break;
                            }
                        }

                        if (!alreadyOpen)
                            openTabs.Add(pending);
                    }
                }

                if (activeRecord is null &&
                    _pendingActiveByWorkspace.TryGetValue(workspaceId, out var pendingActive) &&
                    (resourceFilter is null || resourceFilter(pendingActive.Resource)))
                {
                    activeRecord = pendingActive;
                }
            }

            return new PersistedTabSnapshot(openTabs.ToImmutable(), activeRecord);
        });

    private async Task WriteSnapshotIfChangedAsync(
        WorkspaceId workspaceId,
        PersistedTabSnapshot snapshot,
        bool forceWrite,
        CancellationToken cancellationToken)
    {
        if (_stateStorage is null)
            return;

        lock (_gate)
        {
            if (!forceWrite &&
                _lastPersisted.TryGetValue(workspaceId, out var previous) &&
                previous == snapshot)
            {
                return;
            }

            _lastPersisted[workspaceId] = snapshot;
        }

        await _stateStorage.UpdateOpenTabsAsync(
            workspaceId,
            snapshot.OpenTabs,
            snapshot.ActiveTab,
            cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _phase = TabSessionLifecyclePhase.ShuttingDown;
        }

        _layoutSubscription.Dispose();
        _persistDebouncer.Dispose();
    }
}
