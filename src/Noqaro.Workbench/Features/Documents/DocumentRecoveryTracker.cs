using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using R3;

namespace Noqaro.Workbench.Features.Documents;

internal sealed class DocumentRecoveryTracker : IDisposable
{
    private readonly DocumentService _documents;
    private readonly WorkspaceAccessPolicy _workspacePolicy;
    private readonly DocumentRecoveryStore? _recoveryStore;
    private readonly ILogger<DocumentRecoveryTracker> _logger;
    private readonly ConcurrentDictionary<DocumentId, ContentVersion> _stagedDirtyVersions = new();
    private readonly AsyncDebouncer _dirtyStageDebouncer;
    private readonly LifetimeDefinition _lifetime = new();
    private int _disposed;

    public DocumentRecoveryTracker(
        DocumentService documents,
        WorkspaceAccessPolicy workspacePolicy,
        ILogger<DocumentRecoveryTracker> logger,
        DocumentRecoveryStore? recoveryStore = null,
        TimeProvider? timeProvider = null)
    {
        _documents = documents;
        _workspacePolicy = workspacePolicy;
        _recoveryStore = recoveryStore;
        _logger = logger;

        _dirtyStageDebouncer = new AsyncDebouncer(
            TimeSpan.FromMilliseconds(1500),
            StageDirtyDocumentsCoreAsync,
            ex => _logger.LogWarning(ex, "Failed to stage dirty document recovery draft."),
            timeProvider);

        _documents.OpenDocuments.Subscribe(OnOpenDocumentsChanged).AttachTo(_lifetime.Lifetime);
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
                var removedId = trackedId;
                _lifetime.Lifetime.RunBackground(
                    ct => _recoveryStore.RemoveDraftAsync(removedId, ct),
                    ex => _logger.LogWarning(ex, "Failed to remove clean document recovery draft '{DocumentId}'.", removedId));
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
        var openDocs = _documents.GetOpenDocumentsSnapshot();

        foreach (var doc in openDocs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (doc.IsClosed)
                continue;

            var info = doc.Info;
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
                await doc.EncodeCurrentSnapshotAsync(buffer, cancellationToken).ConfigureAwait(false);
                var entry = new RecoveryDraftEntry(
                    docId,
                    workspaceId,
                    info.Resource,
                    info.ModelId,
                    doc.GetOpenEditorIds(),
                    doc.PersistedFingerprint);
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

        _lifetime.Dispose();
        _dirtyStageDebouncer.Dispose();
    }
}
