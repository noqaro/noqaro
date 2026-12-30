using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Workspace;
using R3;

namespace Noqaro.Workbench.Documents;

public sealed record ViewLeaseGranted(DocumentViewLease Lease, IDocument Document);
public sealed record ViewLeaseRejected(string Reason);

public union ViewLeaseResult(ViewLeaseGranted, ViewLeaseRejected);

public sealed partial class DocumentRegistry : IDocuments, IDocumentSessionHost, IAsyncDisposable
{
    private readonly ContributionRegistry? _contributions;
    private readonly FileSystemRegistry _fileSystems;
    private readonly VfsResourceStorage _storage;
    private readonly VfsResourceWatcher _watcher;
    private readonly WorkspaceAccessPolicy? _accessPolicy;
    private readonly ILogger<DocumentRegistry> _logger;
    private readonly IEqualityComparer<ResourceUri> _resourceComparer;
    private readonly Lock _registryLock = new();
    private readonly Dictionary<DocumentId, DocumentSession> _sessionsById = [];
    private readonly Dictionary<(ResourceUri Resource, DocumentModelId ModelId), Task<DocumentSessionResult>> _inFlightOpens;
    private readonly HashSet<ResourceUri> _reservedSaveDestinations;
    private readonly HashSet<ResourceUri> _pendingChangedDirectories;
    private readonly AsyncDebouncer _externalCheckDebouncer;
    private readonly SynchronizedReactiveProperty<ImmutableArray<DocumentInfo>> _openDocuments = new([]);
    private readonly Subject<DocumentId> _cleanDeletedDocuments = new();
    private readonly Subject<DocumentInfo> _opened = new();
    private readonly Subject<DocumentInfo> _saved = new();
    private readonly Subject<DocumentInfo> _closed = new();
    private readonly FifoPublisher<(ImmutableArray<DocumentInfo> Snapshot, bool SyncWatchers)> _openDocumentsPublisher;
    private readonly IDisposable _watcherSub;
    private readonly IDisposable _connectionSub;
    private readonly IDisposable? _accessPolicySub;
    private readonly CancellationTokenSource _disposeCts = new();
    private int _disposed;

    public ReadOnlyReactiveProperty<ImmutableArray<DocumentInfo>> OpenDocuments => _openDocuments;
    public Observable<DocumentInfo> Opened => _opened;
    public Observable<DocumentInfo> Saved => _saved;
    public Observable<DocumentInfo> Closed => _closed;
    public Observable<DocumentId> CleanDocumentDeletedExternally => _cleanDeletedDocuments;

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not check for external document changes.")]
    private static partial void LogExternalChangeCheckFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not refresh mount read-only policy for open documents.")]
    private static partial void LogMountPolicyRefreshFailed(ILogger logger, Exception error);

    private sealed record DocumentSessionReady(DocumentSession Session);
    private sealed record DocumentSessionRejected(DocumentContentRejection Rejection);
    private union DocumentSessionResult(DocumentSessionReady, DocumentSessionRejected);

    private sealed class OpenRequestKeyComparer(IEqualityComparer<ResourceUri> resourceComparer)
        : IEqualityComparer<(ResourceUri Resource, DocumentModelId ModelId)>
    {
        public bool Equals((ResourceUri Resource, DocumentModelId ModelId) x, (ResourceUri Resource, DocumentModelId ModelId) y) =>
            resourceComparer.Equals(x.Resource, y.Resource) && x.ModelId == y.ModelId;

        public int GetHashCode((ResourceUri Resource, DocumentModelId ModelId) obj) =>
            HashCode.Combine(resourceComparer.GetHashCode(obj.Resource), obj.ModelId);
    }

    public DocumentRegistry(
        FileSystemRegistry fileSystems,
        VfsResourceStorage storage,
        VfsResourceWatcher watcher,
        ILogger<DocumentRegistry> logger,
        WorkspaceAccessPolicy? accessPolicy = null,
        TimeProvider? timeProvider = null,
        ContributionRegistry? contributions = null)
    {
        _contributions = contributions;
        _fileSystems = fileSystems;
        _storage = storage;
        _watcher = watcher;
        _accessPolicy = accessPolicy;
        _logger = logger;
        _resourceComparer = fileSystems.ResourceComparer;
        _openDocumentsPublisher = new FifoPublisher<(ImmutableArray<DocumentInfo> Snapshot, bool SyncWatchers)>(
            _registryLock,
            PublishOpenDocuments);
        _inFlightOpens = new Dictionary<(ResourceUri, DocumentModelId), Task<DocumentSessionResult>>(
            new OpenRequestKeyComparer(_resourceComparer));
        _reservedSaveDestinations = new HashSet<ResourceUri>(_resourceComparer);
        _pendingChangedDirectories = new HashSet<ResourceUri>(_resourceComparer);
        _externalCheckDebouncer = new AsyncDebouncer(
            TimeSpan.FromMilliseconds(200),
            CheckPendingExternalDirectoriesAsync,
            ex => LogExternalChangeCheckFailed(_logger, ex),
            timeProvider);
        _watcherSub = _watcher.DirectoriesChanged.Subscribe(OnDirectoriesChanged);
        _connectionSub = _fileSystems.ConnectionStateChanged.Subscribe(e =>
        {
            if (e.State.Value is FileSystemConnected)
                OnDirectoriesChanged([new ResourceUri(e.Scheme, Zio.UPath.Root)]);
        });
        _accessPolicySub = _accessPolicy?.Changed.Subscribe(_ => OnAccessPolicyChanged());
    }

    public int OpenDocumentCount
    {
        get
        {
            lock (_registryLock)
                return _sessionsById.Count;
        }
    }

    public ImmutableArray<DocumentInfo> Current => _openDocuments.CurrentValue;

    internal DocumentSession? TryGetSession(DocumentId documentId)
    {
        lock (_registryLock)
            return _sessionsById.GetValueOrDefault(documentId);
    }

    internal ImmutableArray<DocumentSession> GetActiveSessionsSnapshot()
    {
        lock (_registryLock)
            return [.. _sessionsById.Values];
    }

    internal async Task<DocumentId?> TryRestoreRecoveredDocumentAsync(
        DocumentModelId modelId,
        ResourceUri resource,
        Stream draftStream,
        ContentFingerprint baseFingerprint,
        CancellationToken cancellationToken = default)
    {
        if (_contributions?.TryCreateDocumentSessionFactory(modelId) is not { } factory)
            return null;

        ContentFingerprint persistedFp;
        bool isFileReadOnly;
        DocumentExternalStatus externalStatus;

        if (resource.Scheme == ResourceScheme.Untitled)
        {
            persistedFp = ContentFingerprint.Empty;
            isFileReadOnly = false;
            externalStatus = DocumentExternalStatus.InSync;
        }
        else
        {
            var inspected = await _storage.InspectAsync(resource, baseFingerprint, cancellationToken).ConfigureAwait(false);
            (persistedFp, isFileReadOnly, externalStatus) = inspected switch
            {
                StorageUnchanged(var refreshedFp, var ro) => (refreshedFp, ro, DocumentExternalStatus.InSync),
                StorageModified(_, var ro) => (baseFingerprint, ro, DocumentExternalStatus.ModifiedExternally),
                StorageDeleted => (baseFingerprint, false, DocumentExternalStatus.DeletedExternally),
                StorageUnavailable => (baseFingerprint, false, DocumentExternalStatus.InSync)
            };
        }

        var isMountReadOnly = _accessPolicy?.IsReadOnly(resource) == true;
        var recoveredActor = await factory.TryCreateRecoveredSessionAsync(
            this,
            modelId,
            resource,
            draftStream,
            persistedFp,
            isFileReadOnly,
            isMountReadOnly,
            externalStatus,
            _accessPolicy,
            cancellationToken).ConfigureAwait(false);
        if (recoveredActor is null)
            return null;

        DocumentId registeredId;
        bool reusedExisting = false;
        lock (_registryLock)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (FindActiveSessionByResource(resource) is { } existing)
            {
                registeredId = existing.Id;
                reusedExisting = true;
            }
            else
            {
                registeredId = recoveredActor.Id;
                _sessionsById.Add(registeredId, recoveredActor);
            }
        }

        if (reusedExisting)
        {
            await recoveredActor.DisposeSessionAsync().ConfigureAwait(false);
            return registeredId;
        }

        SyncOpenDocumentsState(syncWatchers: true);
        if (Volatile.Read(ref _disposed) == 0)
            _opened.OnNext(recoveredActor.Info);
        return registeredId;
    }

    public async Task<DocumentOpenResult<TDocument>> OpenAsync<TDocument>(
        ResourceUri resource,
        CancellationToken cancellationToken = default)
        where TDocument : class, IDocument
    {
        if (_contributions is null || !_contributions.Current.TryGetDocumentByType(typeof(TDocument), out var item))
            throw new NotSupportedException($"Document type '{typeof(TDocument).Name}' is not registered.");

        var untyped = await OpenAsync(item.Descriptor.ModelId, resource, cancellationToken).ConfigureAwait(false);
        return untyped.Value switch
        {
            DocumentOpened<IDocument>(var id, var doc) when doc is TDocument typed => new DocumentOpened<TDocument>(id, typed),
            DocumentOpened<IDocument>(_, var doc) => throw new NotSupportedException(
                $"The open document is of type '{doc.GetType().Name}', not '{typeof(TDocument).Name}'."),
            DocumentOpenRejected rejected => rejected,
            DocumentOpenOccupied occupied => occupied,
            _ => throw new InvalidOperationException($"Unexpected document open result '{untyped}'.")
        };
    }

    public async Task<DocumentOpenResult<IDocument>> OpenAsync(
        DocumentModelId modelId,
        ResourceUri resource,
        CancellationToken ct = default)
    {
        var factory = _contributions?.TryCreateDocumentSessionFactory(modelId)
            ?? throw new NotSupportedException($"Document model '{modelId}' is not registered.");
        var openKey = (resource, modelId);

        DocumentSession? existing;
        Task<DocumentSessionResult>? inFlightTask;
        TaskCompletionSource<DocumentSessionResult>? newOpen = null;

        lock (_registryLock)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_reservedSaveDestinations.Contains(resource))
                throw new IOException("The resource is being saved.");

            existing = FindActiveSessionByResource(resource);
            if (existing is not null)
            {
                if (existing.ModelId != modelId)
                    return new DocumentOpenOccupied(FormatCrossModelOccupiedMessage(existing, factory.ModelName));

                inFlightTask = null;
            }
            else if (!_inFlightOpens.TryGetValue(openKey, out inFlightTask))
            {
                newOpen = new TaskCompletionSource<DocumentSessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                inFlightTask = newOpen.Task;
                _inFlightOpens.Add(openKey, inFlightTask);
            }
        }

        if (newOpen is not null)
            _ = CompleteOpenAsync(modelId, resource, factory, openKey, newOpen);

        if (existing is null)
        {
            var result = await inFlightTask!.WaitAsync(ct).ConfigureAwait(false);
            switch (result)
            {
                case DocumentSessionRejected(var rejection):
                    return new DocumentOpenRejected(rejection);
                case DocumentSessionReady(var actor):
                    existing = actor;
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected session open result '{result}'.");
            }

            if (existing.ModelId != modelId)
                return new DocumentOpenOccupied(FormatCrossModelOccupiedMessage(existing, factory.ModelName));
        }

        return new DocumentOpened<IDocument>(existing.Id, existing.Document);
    }

    private async Task CompleteOpenAsync(
        DocumentModelId modelId,
        ResourceUri resource,
        DocumentSessionFactory factory,
        (ResourceUri Resource, DocumentModelId ModelId) openKey,
        TaskCompletionSource<DocumentSessionResult> completion)
    {
        try
        {
            completion.SetResult(await OpenSessionCoreAsync(modelId, resource, factory, openKey).ConfigureAwait(false));
        }
        catch (OperationCanceledException canceled)
        {
            completion.SetCanceled(canceled.CancellationToken);
        }
        catch (Exception error)
        {
            completion.SetException(error);
        }
    }

    private async Task<DocumentSessionResult> OpenSessionCoreAsync(
        DocumentModelId modelId,
        ResourceUri resource,
        DocumentSessionFactory factory,
        (ResourceUri Resource, DocumentModelId ModelId) openKey)
    {
        try
        {
            var shutdownCt = _disposeCts.Token;
            ContentFingerprint fingerprint;
            bool isFileReadOnly;
            object? initialContent;

            if (resource.Scheme == ResourceScheme.Untitled)
            {
                if (!factory.CanCreateNew)
                {
                    return new DocumentSessionRejected(
                        new DocumentContentRejection(
                            DocumentContentRejectionKind.UnsupportedContent,
                            $"'{factory.ModelName}' does not support creating new untitled documents."));
                }

                fingerprint = ContentFingerprint.Empty;
                isFileReadOnly = false;
                initialContent = factory.CreateInitialContent(resource);
            }
            else
            {
                var (readOutcome, readFingerprint, readOnly) = await _storage.ReadStreamAsync(
                    resource,
                    (stream, ct) => factory.ReadAsync(resource, stream, ct),
                    static result => result.Value is UntypedDocumentRead,
                    shutdownCt).ConfigureAwait(false);
                if (readOutcome.Value is DocumentReadRejected rejected)
                    return new DocumentSessionRejected(rejected.Reason);

                if (readOutcome.Value is not UntypedDocumentRead(var decodedContent))
                    throw new InvalidOperationException("The document format returned no content.");

                fingerprint = readFingerprint;
                isFileReadOnly = readOnly;
                initialContent = decodedContent;
            }

            var isMountReadOnly = _accessPolicy?.IsReadOnly(resource) == true;
            var candidateActor = await factory.CreateSessionAsync(
                this,
                modelId,
                resource,
                fingerprint,
                isFileReadOnly,
                initialContent,
                isMountReadOnly,
                _accessPolicy).ConfigureAwait(false);

            DocumentSession? winner = null;
            bool lostRace = false;
            lock (_registryLock)
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (_reservedSaveDestinations.Contains(resource))
                    throw new IOException("The resource is being saved.");

                var concurrent = FindActiveSessionByResource(resource);
                if (concurrent is not null)
                {
                    winner = concurrent;
                    lostRace = true;
                }
                else
                {
                    _sessionsById.Add(candidateActor.Id, candidateActor);
                    winner = candidateActor;
                }
            }

            if (lostRace)
            {
                await candidateActor.DisposeSessionAsync().ConfigureAwait(false);
                return new DocumentSessionReady(winner!);
            }

            SyncOpenDocumentsState(syncWatchers: true);
            if (Volatile.Read(ref _disposed) == 0)
                _opened.OnNext(winner!.Info);
            return new DocumentSessionReady(winner!);
        }
        finally
        {
            lock (_registryLock)
                _inFlightOpens.Remove(openKey);
        }
    }

    public async Task<DocumentSaveResult> SaveAsync(
        DocumentId documentId,
        SaveConflictPolicy conflictPolicy = SaveConflictPolicy.Reject,
        CancellationToken cancellationToken = default)
    {
        var actor = TryGetSession(documentId);
        if (actor is null)
            return new DocumentSaveFailed("The document is closed.");

        var result = await actor.SaveAsync(conflictPolicy, cancellationToken).ConfigureAwait(false);
        if (result.Value is DocumentSaved && Volatile.Read(ref _disposed) == 0)
            _saved.OnNext(actor.Info);
        return result;
    }

    public async Task<DocumentSaveResult> SaveAsAsync(
        DocumentId documentId,
        ResourceUri destination,
        SaveAsMode mode = SaveAsMode.CreateNew,
        CancellationToken cancellationToken = default)
    {
        var actor = TryGetSession(documentId);
        if (actor is null)
            return new DocumentSaveFailed("The document is closed.");

        var result = await actor.SaveAsAsync(destination, mode, cancellationToken).ConfigureAwait(false);
        if (result.Value is DocumentSaved && Volatile.Read(ref _disposed) == 0)
            _saved.OnNext(actor.Info);
        return result;
    }

    public Task<DocumentReloadResult> ReloadAsync(
        DocumentId documentId,
        CancellationToken cancellationToken = default)
    {
        var session = TryGetSession(documentId);
        return session is not null
            ? session.ReloadAsync(cancellationToken)
            : Task.FromResult<DocumentReloadResult>(new DocumentReloadRejected("The document is closed."));
    }

    public async Task CloseAsync(DocumentId documentId)
    {
        var actor = TryGetSession(documentId);
        if (actor is null)
            return;

        var closeResult = await actor.CloseWithoutViewsAsync().ConfigureAwait(false);
        if (closeResult.Value is CloseBlockedByViews)
            throw new InvalidOperationException("An editor is open or being created for this document.");
    }

    public async Task<ViewLeaseResult> TryReserveViewAsync(
        DocumentId documentId,
        EditorId editorId,
        ScopedLocalizationKey editorName,
        DocumentModelId editorModelId,
        bool supportsConcurrentEditors)
    {
        var actor = TryGetSession(documentId);
        if (actor is null)
            return new ViewLeaseRejected("The document is closed.");

        if (actor.ModelId != editorModelId)
            return new ViewLeaseRejected("The editor does not support this document model.");

        var reservation = await actor.ReserveViewAsync(editorId, editorName, supportsConcurrentEditors)
            .ConfigureAwait(false);

        return reservation switch
        {
            ViewReservationGranted granted => new ViewLeaseGranted(
                new DocumentViewLease(actor, granted.LeaseId),
                actor.Document),
            ViewReservationRejected rejected => new ViewLeaseRejected(rejected.Message)
        };
    }

    public Task CheckExternalChangesAsync(CancellationToken cancellationToken = default) =>
        CheckActorsExternalChangesAsync(changedDirectories: null, cancellationToken);

    private Task CheckPendingExternalDirectoriesAsync(CancellationToken cancellationToken)
    {
        ImmutableArray<ResourceUri> directories;
        lock (_registryLock)
        {
            if (_disposed != 0 || _pendingChangedDirectories.Count == 0)
                return Task.CompletedTask;

            directories = [.. _pendingChangedDirectories];
            _pendingChangedDirectories.Clear();
        }

        return CheckActorsExternalChangesAsync(directories, cancellationToken);
    }

    private async Task CheckActorsExternalChangesAsync(
        ImmutableArray<ResourceUri>? changedDirectories,
        CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        DocumentSession[] actors;
        lock (_registryLock)
        {
            actors =
            [
                .. _sessionsById.Values.Where(s =>
                    changedDirectories is not { } dirs || IsUnderAnyDirectory(s.Info.Resource, dirs))
            ];
        }

        foreach (var actor in actors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await actor.CheckExternalChangeAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (IOException)
            {
                // Isolate per-document storage failures so other documents still receive external change checks.
            }
        }
    }

    private bool IsUnderAnyDirectory(ResourceUri documentUri, ImmutableArray<ResourceUri> changedDirectories)
    {
        var docPath = documentUri.Path.FullName;
        foreach (var dir in changedDirectories)
        {
            if (documentUri.Scheme != dir.Scheme)
                continue;

            var dirPath = dir.Path.FullName;
            if (dirPath == "/")
                return true;

            var prefix = dirPath.EndsWith('/') ? dirPath : dirPath + "/";
            var comparison = _fileSystems.IsCaseSensitive(documentUri.Scheme)
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;
            if (docPath.StartsWith(prefix, comparison))
                return true;
        }

        return false;
    }

    private void OnDirectoriesChanged(ImmutableArray<ResourceUri> directories)
    {
        if (Volatile.Read(ref _disposed) != 0 || directories.IsDefaultOrEmpty)
            return;

        lock (_registryLock)
        {
            if (_disposed != 0)
                return;

            foreach (var dir in directories)
                _pendingChangedDirectories.Add(dir);
        }

        _externalCheckDebouncer.Trigger();
    }

    private void OnAccessPolicyChanged()
    {
        if (Volatile.Read(ref _disposed) != 0 || _accessPolicy is null)
            return;

        DocumentSession[] actors;
        lock (_registryLock)
            actors = [.. _sessionsById.Values];

        foreach (var actor in actors)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            var isMountReadOnly = _accessPolicy.IsReadOnly(actor.Info.Resource);
            _ = ObserveMountPolicyUpdateAsync(actor.UpdateMountPolicyAsync(isMountReadOnly, CancellationToken.None));
        }
    }

    private async Task ObserveMountPolicyUpdateAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            LogMountPolicyRefreshFailed(_logger, ex);
        }
    }

    void IDocumentSessionHost.OnSessionClosed(DocumentSession actor)
    {
        lock (_registryLock)
            _sessionsById.Remove(actor.Id);

        SyncOpenDocumentsState(syncWatchers: true);
        if (Volatile.Read(ref _disposed) == 0)
            _closed.OnNext(actor.Info);
    }

    void IDocumentSessionHost.OnSessionInfoChanged(DocumentSession actor) =>
        SyncOpenDocumentsState(syncWatchers: false);

    void IDocumentSessionHost.OnDestinationSaved(ResourceUri destination) =>
        SyncOpenDocumentsState(syncWatchers: true);

    void IDocumentSessionHost.OnCleanSessionDeletedExternally(DocumentId documentId)
    {
        if (Volatile.Read(ref _disposed) == 0)
            _cleanDeletedDocuments.OnNext(documentId);
    }

    private void SyncOpenDocumentsState(bool syncWatchers)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        bool shouldDrain;
        lock (_registryLock)
        {
            if (_disposed != 0)
                return;

            ImmutableArray<DocumentInfo> snapshot = [.. _sessionsById.Values.Select(static s => s.Info)];
            shouldDrain = _openDocumentsPublisher.EnqueueUnderLock((snapshot, syncWatchers));
        }

        if (shouldDrain)
            _openDocumentsPublisher.Drain();
    }

    private void PublishOpenDocuments((ImmutableArray<DocumentInfo> Snapshot, bool SyncWatchers) next)
    {
        _openDocuments.Value = next.Snapshot;
        if (next.SyncWatchers)
        {
            _watcher.SyncDocumentDirectories(
                next.Snapshot.Select(static info => new ResourceUri(info.Resource.Scheme, info.Resource.Path.GetParentOrRoot())));
        }
    }

    bool IDocumentSessionHost.TryReserveSaveDestination(
        DocumentSession actor,
        ResourceUri destination,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IDisposable? reservation,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? conflictReason)
    {
        lock (_registryLock)
        {
            if (FindActiveSessionByResource(destination) is { } existing && existing != actor)
            {
                var openEditors = existing.GetOpenEditorNames();
                var whereOpen = openEditors.Length > 0
                    ? $" in {FormatEditorList(openEditors)}"
                    : $" as '{existing.ModelName}'";
                reservation = null;
                conflictReason =
                    $"Cannot overwrite '{existing.Info.Title}' because it is currently open{whereOpen}.\n\n" +
                    $"Solution: Close the open tab(s) for '{existing.Info.Title}' first, or save to a different file path.";
                return false;
            }

            if (!_reservedSaveDestinations.Add(destination))
            {
                reservation = null;
                conflictReason = "The destination is currently being saved.";
                return false;
            }
        }

        reservation = new DestinationReservation(this, destination);
        conflictReason = null;
        return true;
    }

    private void ReleaseSaveDestination(ResourceUri destination)
    {
        lock (_registryLock)
            _reservedSaveDestinations.Remove(destination);
    }

    private DocumentSession? FindActiveSessionByResource(ResourceUri resource) =>
        _sessionsById.Values.FirstOrDefault(session =>
            !session.IsClosed &&
            _storage.IsSameResource(session.Info.Resource, resource));

    private static string FormatEditorList(IEnumerable<string> editorNames) =>
        string.Join(", ", editorNames.Distinct(StringComparer.Ordinal).Select(name => $"'{name}'"));

    private static string FormatCrossModelOccupiedMessage(DocumentSession existing, ScopedLocalizationKey requestedModelName)
    {
        var existingModelDisplay = existing.GetResolvedModelName();
        var requestedModelDisplay = existing.ResolveKeyOrRaw(requestedModelName);
        var openEditors = existing.GetOpenEditorNames();
        var occupiedBy = openEditors.Length > 0
            ? $"open in {FormatEditorList(openEditors)} using the '{existingModelDisplay}' document model"
            : $"open with the '{existingModelDisplay}' document model ({existing.ModelId})";
        var resolution = openEditors.Length > 0
            ? $"Close the {FormatEditorList(openEditors)} tab(s) for '{existing.Info.Title}' first, or switch to that open tab."
            : $"Close the existing '{existingModelDisplay}' document session for '{existing.Info.Title}' first, then try again.";

        return $"Cannot open '{existing.Info.Title}' as '{requestedModelDisplay}' because it is currently {occupiedBy}. Different document models cannot synchronize state for the same resource simultaneously.\n\n" +
               $"Solution: {resolution}";
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _disposeCts.Cancel();
        _watcherSub.Dispose();
        _connectionSub.Dispose();
        _accessPolicySub?.Dispose();
        _externalCheckDebouncer.Dispose();

        DocumentSession[] actors;
        lock (_registryLock)
        {
            actors = [.. _sessionsById.Values];
            _sessionsById.Clear();
            _inFlightOpens.Clear();
            _pendingChangedDirectories.Clear();
            _openDocumentsPublisher.ClearUnderLock();
        }

        foreach (var actor in actors)
            await actor.DisposeSessionAsync().ConfigureAwait(false);

        _closed.OnCompleted();
        _closed.Dispose();
        _saved.OnCompleted();
        _saved.Dispose();
        _opened.OnCompleted();
        _opened.Dispose();
        _cleanDeletedDocuments.OnCompleted();
        _cleanDeletedDocuments.Dispose();
        _openDocuments.Dispose();
        _disposeCts.Dispose();
    }

    private sealed class DestinationReservation(DocumentRegistry owner, ResourceUri destination) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                owner.ReleaseSaveDestination(destination);
        }
    }
}
