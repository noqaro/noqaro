using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Workspace;
using R3;

namespace Noqaro.Workbench.Editors;

internal sealed class DocumentRecoveryTracker : IDisposable
{
    private readonly DocumentRegistry _documentRegistry;
    private readonly WorkspaceAccessPolicy _workspacePolicy;
    private readonly DocumentRecoveryStore? _recoveryStore;
    private readonly ILogger<DocumentRecoveryTracker> _logger;
    private readonly ConcurrentDictionary<DocumentId, ContentVersion> _stagedDirtyVersions = new();
    private readonly AsyncDebouncer _dirtyStageDebouncer;
    private readonly IDisposable _openDocumentsSubscription;
    private int _disposed;

    public DocumentRecoveryTracker(
        DocumentRegistry documentRegistry,
        WorkspaceAccessPolicy workspacePolicy,
        ILogger<DocumentRecoveryTracker> logger,
        DocumentRecoveryStore? recoveryStore = null,
        TimeProvider? timeProvider = null)
    {
        _documentRegistry = documentRegistry;
        _workspacePolicy = workspacePolicy;
        _recoveryStore = recoveryStore;
        _logger = logger;

        _dirtyStageDebouncer = new AsyncDebouncer(
            TimeSpan.FromMilliseconds(1500),
            StageDirtyDocumentsCoreAsync,
            ex => _logger.LogWarning(ex, "Failed to stage dirty document recovery draft."),
            timeProvider);

        _openDocumentsSubscription = _documentRegistry.OpenDocuments.Subscribe(OnOpenDocumentsChanged);
    }

    public DocumentRecoveryStore? Store => _recoveryStore;

    public Task FlushDirtyDraftsAsync(CancellationToken cancellationToken = default) =>
        StageDirtyDocumentsCoreAsync(cancellationToken);

    public async Task ClearAllRecoveryAsync(CancellationToken cancellationToken = default)
    {
        _stagedDirtyVersions.Clear();
        if (_recoveryStore is not null)
            await _recoveryStore.ClearAllAsync(cancellationToken).ConfigureAwait(false);
    }

    private void OnOpenDocumentsChanged(ImmutableArray<DocumentInfo> openDocs)
    {
        if (Volatile.Read(ref _disposed) != 0 || _recoveryStore is null)
            return;

        var dirtyIds = new HashSet<DocumentId>();
        var needsStage = false;

        foreach (var info in openDocs)
        {
            if (!info.IsDirty)
                continue;

            var docId = info.Id;
            dirtyIds.Add(docId);
            if (!_stagedDirtyVersions.TryGetValue(docId, out var stagedVer) ||
                stagedVer != info.Version)
            {
                needsStage = true;
            }
        }

        foreach (var trackedId in _stagedDirtyVersions.Keys)
        {
            if (!dirtyIds.Contains(trackedId) && _stagedDirtyVersions.TryRemove(trackedId, out _))
            {
                _recoveryStore.RemoveDraftAsync(trackedId).ObserveBackground(
                    ex => _logger.LogWarning(ex, "Failed to remove clean document recovery draft '{DocumentId}'.", trackedId));
            }
        }

        if (needsStage)
            _dirtyStageDebouncer.Trigger();
    }

    private async Task StageDirtyDocumentsCoreAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0 || _recoveryStore is null)
            return;

        var workspaceId = _workspacePolicy.HostState.Id ?? WorkspacePathRules.EmptySessionId;
        var sessions = _documentRegistry.GetActiveSessionsSnapshot();

        foreach (var session in sessions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (session.IsClosed)
                continue;

            var info = session.Info;
            var docId = info.Id;
            if (!info.IsDirty)
            {
                if (_stagedDirtyVersions.TryRemove(docId, out _))
                    await _recoveryStore.RemoveDraftAsync(docId, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (_stagedDirtyVersions.TryGetValue(docId, out var prevVer) && prevVer == info.Version)
                continue;

            try
            {
                using var buffer = new MemoryStream();
                await session.EncodeCurrentSnapshotAsync(buffer, cancellationToken).ConfigureAwait(false);
                var entry = new RecoveryDraftEntry(
                    docId,
                    workspaceId,
                    info.Resource,
                    info.ModelId,
                    session.GetOpenEditorIds(),
                    session.PersistedFingerprint);
                await _recoveryStore.UpsertDraftAsync(entry, buffer.ToArray(), cancellationToken).ConfigureAwait(false);
                _stagedDirtyVersions[docId] = info.Version;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to write recovery draft for '{Resource}'.", info.Resource);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _openDocumentsSubscription.Dispose();
        _dirtyStageDebouncer.Dispose();
    }
}
