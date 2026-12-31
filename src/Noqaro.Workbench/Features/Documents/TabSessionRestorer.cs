using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using R3;

namespace Noqaro.Workbench.Features.Documents;

internal sealed class TabSessionRestorer : IDisposable
{
    private readonly TabSessionStore _tabSessionStore;
    private readonly DocumentRecoveryTracker _recoveryTracker;
    private readonly DocumentService _documents;
    private readonly TabHost _tabHost;
    private readonly EditorService _editors;
    private readonly ResourceOpener _resourceOpener;
    private readonly EditorResolver _editorResolver;
    private readonly ContributionRegistry _contributions;
    private readonly WorkspaceAccessPolicy _workspacePolicy;
    private readonly FileSystemRegistry _fileSystems;
    private readonly ResourceStorage _storage;
    private readonly IUiDispatcher _ui;
    private readonly INotifications _notifications;
    private readonly ILocalization _localization;
    private readonly ILogger<TabSessionRestorer> _logger;
    private readonly AsyncLock _restoreGate = new();
    private readonly LifetimeDefinition _lifetime = new();
    private LifetimeDefinition? _activeWorkspaceRestoreLifetime;

    private WorkspaceId _observedWorkspaceId;
    private bool _startupRestored;
    private int _disposed;

    public TabSessionRestorer(
        TabSessionStore tabSessionStore,
        DocumentRecoveryTracker recoveryTracker,
        DocumentService documents,
        TabHost tabHost,
        EditorService editors,
        ResourceOpener resourceOpener,
        EditorResolver editorResolver,
        ContributionRegistry contributions,
        WorkspaceAccessPolicy workspacePolicy,
        FileSystemRegistry fileSystems,
        ResourceStorage storage,
        IUiDispatcher ui,
        INotifications notifications,
        ILocalization localization,
        ILogger<TabSessionRestorer> logger)
    {
        _tabSessionStore = tabSessionStore;
        _recoveryTracker = recoveryTracker;
        _documents = documents;
        _tabHost = tabHost;
        _editors = editors;
        _resourceOpener = resourceOpener;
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

        _workspacePolicy.State.Skip(1).Subscribe(OnHostWorkspaceChanged).AttachTo(_lifetime.Lifetime);
        _fileSystems.ConnectionStateChanged.Subscribe(e => OnSchemeConnectionChanged(e.Scheme, e.State)).AttachTo(_lifetime.Lifetime);
    }

    public async Task RestoreStartupSessionAsync(CancellationToken cancellationToken = default)
    {
        if (_startupRestored || Volatile.Read(ref _disposed) != 0)
            return;

        _startupRestored = true;
        _observedWorkspaceId = _workspacePolicy.HostState.Id ?? WorkspacePathRules.EmptySessionId;

        var recoveryStore = _recoveryTracker.Store;
        var crashDrafts = recoveryStore is not null
            ? await recoveryStore.LoadPendingDraftsAsync(cancellationToken)
            : [];

        using (_tabSessionStore.EnterRestoreScope())
        {
            var session = _tabSessionStore.Storage is not null
                ? await _tabSessionStore.Storage.LoadSessionAsync(_observedWorkspaceId, cancellationToken)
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
            await _tabSessionStore.PersistActiveWorkspaceNowAsync(cancellationToken);
    }

    private async Task RunSerializedRestoreOnUiAsync(Func<CancellationToken, Task> operation, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        using (await _restoreGate.AcquireAsync(ct).ConfigureAwait(false))
        {
            if (Volatile.Read(ref _disposed) == 0 && !ct.IsCancellationRequested)
                await _ui.InvokeAsync(() => operation(ct)).ConfigureAwait(false);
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
        _tabSessionStore.ClearFrozenWorkspace(nextId);

        var restoreDef = _lifetime.Lifetime.CreateChild();
        Interlocked.Exchange(ref _activeWorkspaceRestoreLifetime, restoreDef)?.Dispose();

        restoreDef.Lifetime.RunBackground(
            ct => RunSerializedRestoreOnUiAsync(token => RestoreWorkspaceTabsCoreAsync(nextId, token), ct),
            ex => _logger.LogWarning(ex, "Failed to restore open tabs for workspace '{WorkspaceId}'.", nextId));
    }

    private void OnSchemeConnectionChanged(ResourceScheme scheme, FileSystemConnectionState state)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_startupRestored || state.Value is not FileSystemConnected)
            return;

        var targetWorkspaceId = _observedWorkspaceId;
        var activeLifetime = Volatile.Read(ref _activeWorkspaceRestoreLifetime)?.Lifetime ?? _lifetime.Lifetime;
        activeLifetime.RunBackground(
            ct => RunSerializedRestoreOnUiAsync(token => RestorePendingSchemeTabsCoreAsync(targetWorkspaceId, scheme, token), ct),
            ex => _logger.LogWarning(ex, "Failed to restore pending tabs for scheme '{Scheme}'.", scheme));
    }

    private async Task RestoreWorkspaceTabsCoreAsync(WorkspaceId workspaceId, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0 || _tabSessionStore.Storage is null)
            return;

        if ((_workspacePolicy.HostState.Id ?? WorkspacePathRules.EmptySessionId) != workspaceId)
            return;

        using (_tabSessionStore.EnterRestoreScope())
        {
            var session = await _tabSessionStore.Storage.LoadSessionAsync(workspaceId, ct);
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
            await _tabSessionStore.PersistActiveWorkspaceNowAsync(ct);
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

        var (pendingTabs, pendingActive) = _tabSessionStore.TakePendingTabsForScheme(workspaceId, scheme);
        if (pendingTabs.IsDefaultOrEmpty)
            return;

        using (_tabSessionStore.EnterRestoreScope())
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
            await _tabSessionStore.PersistActiveWorkspaceNowAsync(ct);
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
            _tabSessionStore.SetPendingTabs(workspaceId, [], null);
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
            else if (_fileSystems.Find(scheme) is not null)
            {
                pending.Add(tabRecord);
                if (session.ActiveTab == tabRecord)
                    pendingActive = tabRecord;
            }
        }

        _tabSessionStore.SetPendingTabs(workspaceId, pending.ToImmutable(), pendingActive);
    }

    private async Task<bool> TryRestoreSingleCrashDraftAsync(LoadedRecoveryDraft draft, CancellationToken ct)
    {
        await using var stream = new MemoryStream(draft.DraftBytes, writable: false);
        var restoredId = await _documents.TryRestoreRecoveredDocumentAsync(
            draft.Entry.ModelId,
            draft.Entry.Resource,
            stream,
            draft.Entry.BaseFingerprint,
            ct);
        if (restoredId is null)
            return false;

        var editorIds = draft.Entry.EditorIds
            .Where(id => _contributions.Current.TryGetEditor(id, out var e) && e.Editor.ModelId == draft.Entry.ModelId)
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
            if (await _resourceOpener.TryOpenRestoredTabSilentlyAsync(_editors, draft.Entry.Resource, editorId, ct))
                openedAny = true;
        }

        if (!openedAny)
        {
            await _documents.CloseAsync(restoredId.Value);
            return false;
        }

        return true;
    }

    private async Task OpenSavedTabRecordAsync(WorkspaceOpenTabRecord tabRecord, CancellationToken ct)
    {
        try
        {
            await _resourceOpener.TryOpenRestoredTabSilentlyAsync(_editors, tabRecord.Resource, tabRecord.EditorId, ct);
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
            _fileSystems.Find(resource.Scheme) is not { } fs)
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

        _lifetime.Dispose();
        _restoreGate.Dispose();
    }
}
