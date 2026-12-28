using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Workspace;
using R3;

namespace Noqaro.Workbench.Editors;

internal sealed class DocumentSessionCoordinator : IDisposable
{
    private readonly WorkspaceTabSessionPersistence _tabPersistence;
    private readonly DocumentRecoveryTracker _recoveryTracker;
    private readonly DocumentRegistry _documentRegistry;
    private readonly WorkbenchTabHost _tabHost;
    private readonly WorkbenchEditorsService _editors;
    private readonly OpenResourceWorkflow _openWorkflow;
    private readonly EditorResolver _editorResolver;
    private readonly ContributionRegistry _contributions;
    private readonly WorkspaceAccessPolicy _workspacePolicy;
    private readonly FileSystemRegistry _fileSystems;
    private readonly VfsResourceStorage _storage;
    private readonly IUiDispatcher _ui;
    private readonly INotifications _notifications;
    private readonly ILocalization _localization;
    private readonly ILogger<DocumentSessionCoordinator> _logger;
    private readonly SemaphoreSlim _restoreGate = new(1, 1);
    private readonly IDisposable _workspaceSub;
    private readonly IDisposable _connectionSub;

    private WorkspaceId _observedWorkspaceId;
    private bool _startupRestored;
    private int _disposed;

    public DocumentSessionCoordinator(
        WorkspaceTabSessionPersistence tabPersistence,
        DocumentRecoveryTracker recoveryTracker,
        DocumentRegistry documentRegistry,
        WorkbenchTabHost tabHost,
        WorkbenchEditorsService editors,
        OpenResourceWorkflow openWorkflow,
        EditorResolver editorResolver,
        ContributionRegistry contributions,
        WorkspaceAccessPolicy workspacePolicy,
        FileSystemRegistry fileSystems,
        VfsResourceStorage storage,
        IUiDispatcher ui,
        INotifications notifications,
        ILocalization localization,
        ILogger<DocumentSessionCoordinator> logger)
    {
        _tabPersistence = tabPersistence;
        _recoveryTracker = recoveryTracker;
        _documentRegistry = documentRegistry;
        _tabHost = tabHost;
        _editors = editors;
        _openWorkflow = openWorkflow;
        _editorResolver = editorResolver;
        _contributions = contributions;
        _workspacePolicy = workspacePolicy;
        _fileSystems = fileSystems;
        _storage = storage;
        _ui = ui;
        _notifications = notifications;
        _localization = localization;
        _logger = logger;
        _observedWorkspaceId = workspacePolicy.HostState.Id ?? WorkspacePathRules.EmptySessionId;

        _workspaceSub = _workspacePolicy.State.Skip(1).Subscribe(OnHostWorkspaceChanged);
        _connectionSub = _fileSystems.ConnectionStateChanged.Subscribe(e => OnSchemeConnectionChanged(e.Scheme, e.State));
    }

    public async Task RestoreStartupSessionAsync(CancellationToken cancellationToken = default)
    {
        if (_startupRestored || Volatile.Read(ref _disposed) != 0)
            return;

        _startupRestored = true;
        _observedWorkspaceId = _workspacePolicy.HostState.Id ?? WorkspacePathRules.EmptySessionId;

        var recoveryStore = _recoveryTracker.Store;
        ImmutableArray<LoadedRecoveryDraft> crashDrafts = recoveryStore is not null
            ? await recoveryStore.LoadPendingDraftsAsync(cancellationToken)
            : [];

        using (_tabPersistence.EnterRestoreScope())
        {
            var session = _tabPersistence.Storage is not null
                ? await _tabPersistence.Storage.LoadSessionAsync(_observedWorkspaceId, cancellationToken)
                : null;

            foreach (var draft in crashDrafts)
            {
                if (_fileSystems.NeedsSilentConnect(draft.Entry.Resource.Scheme))
                    await _fileSystems.ConnectAsync(draft.Entry.Resource.Scheme, FileSystemConnectMode.Silent, cancellationToken);
            }

            await RestoreSavedTabsForSessionAsync(
                _observedWorkspaceId,
                session,
                res => crashDrafts.Any(d => _storage.IsSameResource(d.Entry.Resource, res)),
                abortIfWorkspaceChanged: false,
                cancellationToken);

            var recoveredCount = 0;
            if (!crashDrafts.IsDefaultOrEmpty)
            {
                foreach (var draft in crashDrafts)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (await TryRestoreSingleCrashDraftAsync(draft, cancellationToken))
                        recoveredCount++;
                }

                await _recoveryTracker.FlushDirtyDraftsAsync(cancellationToken);
                if (recoveryStore is not null)
                    await recoveryStore.PruneStaleDraftFilesAsync(cancellationToken);
            }

            if (session?.ActiveTab is { } activeTab)
                SelectMatchingOpenTab(activeTab);

            if (recoveredCount > 0)
            {
                _notifications.Post(
                    _localization[L10n.EditorCrashRecoveryTitle],
                    _localization.Format(L10n.EditorCrashRecoveryMessage, ("count", recoveredCount)),
                    NotificationSeverity.Warning);
            }
        }

        if (!crashDrafts.IsDefaultOrEmpty)
            await _tabPersistence.PersistActiveWorkspaceNowAsync(cancellationToken);
    }

    private async Task RunSerializedRestoreOnUiAsync(Func<CancellationToken, Task> operation)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        await _restoreGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) == 0)
                await _ui.InvokeAsync(() => operation(CancellationToken.None)).ConfigureAwait(false);
        }
        finally
        {
            _restoreGate.Release();
        }
    }

    private void OnHostWorkspaceChanged(HostWorkspaceState nextState)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_startupRestored)
            return;

        var nextId = nextState.Id ?? WorkspacePathRules.EmptySessionId;
        if (nextId == _observedWorkspaceId)
            return;

        _observedWorkspaceId = nextId;
        _tabPersistence.ClearFrozenWorkspace(nextId);

        RunSerializedRestoreOnUiAsync(ct => RestoreWorkspaceTabsCoreAsync(nextId, ct))
            .ObserveBackground(ex => _logger.LogWarning(ex, "Failed to restore open tabs for workspace '{WorkspaceId}'.", nextId));
    }

    private void OnSchemeConnectionChanged(ResourceScheme scheme, FileSystemConnectionState state)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_startupRestored || state.Value is not FileSystemConnected)
            return;

        var targetWorkspaceId = _observedWorkspaceId;
        RunSerializedRestoreOnUiAsync(ct => RestorePendingSchemeTabsCoreAsync(targetWorkspaceId, scheme, ct))
            .ObserveBackground(ex => _logger.LogWarning(ex, "Failed to restore pending tabs for scheme '{Scheme}'.", scheme));
    }

    private async Task RestoreWorkspaceTabsCoreAsync(WorkspaceId workspaceId, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0 || _tabPersistence.Storage is null)
            return;

        if ((_workspacePolicy.HostState.Id ?? WorkspacePathRules.EmptySessionId) != workspaceId)
            return;

        using (_tabPersistence.EnterRestoreScope())
        {
            var session = await _tabPersistence.Storage.LoadSessionAsync(workspaceId, ct);
            await RestoreSavedTabsForSessionAsync(
                workspaceId,
                session,
                skipPredicate: null,
                abortIfWorkspaceChanged: true,
                ct);

            if (session?.ActiveTab is { } activeTab)
                SelectMatchingOpenTab(activeTab);
        }

        if ((_workspacePolicy.HostState.Id ?? WorkspacePathRules.EmptySessionId) == workspaceId)
            await _tabPersistence.PersistActiveWorkspaceNowAsync(ct);
    }

    private async Task RestorePendingSchemeTabsCoreAsync(
        WorkspaceId workspaceId,
        ResourceScheme scheme,
        CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            (_workspacePolicy.HostState.Id ?? WorkspacePathRules.EmptySessionId) != workspaceId ||
            !_fileSystems.IsConnected(scheme))
        {
            return;
        }

        var (pendingTabs, pendingActive) = _tabPersistence.TakePendingTabsForScheme(workspaceId, scheme);
        if (pendingTabs.IsDefaultOrEmpty)
            return;

        using (_tabPersistence.EnterRestoreScope())
        {
            foreach (var tabRecord in pendingTabs)
            {
                ct.ThrowIfCancellationRequested();
                if (Volatile.Read(ref _disposed) != 0 ||
                    (_workspacePolicy.HostState.Id ?? WorkspacePathRules.EmptySessionId) != workspaceId)
                {
                    return;
                }

                if (!await ResourceStillExistsOnStorageAsync(tabRecord.Resource, ct))
                    continue;

                await OpenSavedTabRecordAsync(tabRecord, ct);
            }

            if (pendingActive is { } activeTab && _tabHost.SelectedDocumentTab is null)
                SelectMatchingOpenTab(activeTab);
        }

        if ((_workspacePolicy.HostState.Id ?? WorkspacePathRules.EmptySessionId) == workspaceId)
            await _tabPersistence.PersistActiveWorkspaceNowAsync(ct);
    }

    private async Task RestoreSavedTabsForSessionAsync(
        WorkspaceId workspaceId,
        WorkspaceSessionRecord? session,
        Func<ResourceUri, bool>? skipPredicate,
        bool abortIfWorkspaceChanged,
        CancellationToken ct)
    {
        if (session is null || session.OpenTabs.IsDefaultOrEmpty)
        {
            _tabPersistence.SetPendingTabs(workspaceId, [], null);
            return;
        }

        var pending = ImmutableArray.CreateBuilder<WorkspaceOpenTabRecord>();
        WorkspaceOpenTabRecord? pendingActive = null;

        foreach (var tabRecord in session.OpenTabs)
        {
            ct.ThrowIfCancellationRequested();
            if (abortIfWorkspaceChanged &&
                (Volatile.Read(ref _disposed) != 0 ||
                 (_workspacePolicy.HostState.Id ?? WorkspacePathRules.EmptySessionId) != workspaceId))
            {
                return;
            }

            if (skipPredicate?.Invoke(tabRecord.Resource) == true)
                continue;

            var scheme = tabRecord.Resource.Scheme;
            if (_fileSystems.NeedsSilentConnect(scheme))
                await _fileSystems.ConnectAsync(scheme, FileSystemConnectMode.Silent, ct);

            if (_fileSystems.IsConnected(scheme))
            {
                if (await ResourceStillExistsOnStorageAsync(tabRecord.Resource, ct))
                    await OpenSavedTabRecordAsync(tabRecord, ct);
            }
            else if (_fileSystems.TryGet(scheme) is not null)
            {
                pending.Add(tabRecord);
                if (session.ActiveTab == tabRecord)
                    pendingActive = tabRecord;
            }
        }

        _tabPersistence.SetPendingTabs(workspaceId, pending.ToImmutable(), pendingActive);
    }

    private async Task<bool> TryRestoreSingleCrashDraftAsync(LoadedRecoveryDraft draft, CancellationToken ct)
    {
        await using var stream = new MemoryStream(draft.DraftBytes, writable: false);
        var restoredId = await _documentRegistry.TryRestoreRecoveredDocumentAsync(
            draft.Entry.ModelId,
            draft.Entry.Resource,
            stream,
            draft.Entry.BaseFingerprint,
            ct);
        if (restoredId is null)
            return false;

        var editorIds = draft.Entry.EditorIds
            .Where(id => _contributions.Current.TryGetEditor(id, out var e) && e.Descriptor.ModelId == draft.Entry.ModelId)
            .ToImmutableArray();

        if (editorIds.IsEmpty)
        {
            var fallback = _editorResolver.GetEditors().FirstOrDefault(e => e.ModelId == draft.Entry.ModelId);
            if (fallback is not null)
                editorIds = [fallback.EditorId];
        }

        var openedAny = false;
        foreach (var editorId in editorIds)
        {
            if (await _openWorkflow.TryOpenRestoredTabSilentlyAsync(_editors, draft.Entry.Resource, editorId, ct))
                openedAny = true;
        }

        if (!openedAny)
        {
            await _documentRegistry.CloseAsync(restoredId.Value);
            return false;
        }

        return true;
    }

    private async Task OpenSavedTabRecordAsync(WorkspaceOpenTabRecord tabRecord, CancellationToken ct)
    {
        try
        {
            await _openWorkflow.TryOpenRestoredTabSilentlyAsync(_editors, tabRecord.Resource, tabRecord.EditorId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Skipped restoring session tab '{Resource}'.", tabRecord.Resource);
        }
    }

    private void SelectMatchingOpenTab(WorkspaceOpenTabRecord target)
    {
        var match = _tabHost.DocumentTabs.FirstOrDefault(tab =>
            tab.EditorId == target.EditorId &&
            _storage.IsSameResource(tab.Resource, target.Resource));
        if (match is not null)
            _tabHost.SelectTab(match);
    }

    private async ValueTask<bool> ResourceStillExistsOnStorageAsync(ResourceUri resource, CancellationToken ct)
    {
        if (resource.Scheme == ResourceScheme.Untitled ||
            !_fileSystems.IsConnected(resource.Scheme) ||
            _fileSystems.TryGet(resource.Scheme) is not { } fs)
        {
            return false;
        }

        try
        {
            return await fs.FileExistsAsync(resource.Path, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _connectionSub.Dispose();
        _workspaceSub.Dispose();
        _restoreGate.Dispose();
    }
}
