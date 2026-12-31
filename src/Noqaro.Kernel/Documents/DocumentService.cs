using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Kernel.Extensibility;
using Noqaro.Kernel.FileSystem;
using Noqaro.Kernel.Workspaces;
using R3;
using Zio;

namespace Noqaro.Kernel.Documents;

public sealed record ViewLeaseGranted(DocumentViewLease Lease, IDocument Document);
public sealed record ViewLeaseRejected(string Reason);
public union ViewLeaseResult(ViewLeaseGranted, ViewLeaseRejected);

public sealed partial class DocumentService : IDocuments, IDocumentHost, IAsyncDisposable
{
    private readonly ContributionRegistry? _contributions;
    private readonly FileSystemRegistry _fileSystems;
    private readonly ResourceStorage _storage;
    private readonly ResourceWatcher _watcher;
    private readonly WorkspaceAccessPolicy? _accessPolicy;
    private readonly ILogger<DocumentService> _logger;
    private readonly IEqualityComparer<ResourceUri> _resourceComparer;
    private readonly Lock _registryLock = new();
    private readonly Dictionary<DocumentId, OpenDocument> _documentsById = [];
    private readonly Dictionary<(ResourceUri Resource, DocumentModelId ModelId), Task<OpenOutcome>> _inFlightOpens;
    private readonly HashSet<ResourceUri> _reservedSaveDestinations;
    private readonly HashSet<ResourceUri> _pendingChangedDirectories;
    private readonly AsyncDebouncer _externalCheckDebouncer;
    private readonly SynchronizedReactiveProperty<ImmutableArray<DocumentInfo>> _openDocuments = new([]);
    private readonly Subject<DocumentId> _cleanDeletedDocuments = new();
    private readonly Subject<DocumentInfo> _opened = new();
    private readonly Subject<DocumentInfo> _saved = new();
    private readonly Subject<DocumentInfo> _closed = new();
    private readonly FifoPublisher<(ImmutableArray<DocumentInfo> Snapshot, bool SyncWatchers)> _openDocumentsPublisher;
    private readonly LifetimeDefinition _lifetime = new();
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

    private sealed record OpenOutcomeReady(OpenDocument Document);
    private sealed record OpenOutcomeRejected(DocumentContentRejection Rejection);
    private union OpenOutcome(OpenOutcomeReady, OpenOutcomeRejected);

    private sealed class OpenRequestKeyComparer(IEqualityComparer<ResourceUri> resourceComparer)
        : IEqualityComparer<(ResourceUri Resource, DocumentModelId ModelId)>
    {
        public bool Equals((ResourceUri Resource, DocumentModelId ModelId) x, (ResourceUri Resource, DocumentModelId ModelId) y) =>
            resourceComparer.Equals(x.Resource, y.Resource) && x.ModelId == y.ModelId;

        public int GetHashCode((ResourceUri Resource, DocumentModelId ModelId) obj) =>
            HashCode.Combine(resourceComparer.GetHashCode(obj.Resource), obj.ModelId);
    }

    public DocumentService(
        FileSystemRegistry fileSystems,
        ResourceStorage storage,
        ResourceWatcher watcher,
        ILogger<DocumentService> logger,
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
        _inFlightOpens = new Dictionary<(ResourceUri, DocumentModelId), Task<OpenOutcome>>(
            new OpenRequestKeyComparer(_resourceComparer));
        _reservedSaveDestinations = new HashSet<ResourceUri>(_resourceComparer);
        _pendingChangedDirectories = new HashSet<ResourceUri>(_resourceComparer);
        _externalCheckDebouncer = new AsyncDebouncer(
            TimeSpan.FromMilliseconds(200),
            CheckPendingExternalDirectoriesAsync,
            ex => LogExternalChangeCheckFailed(_logger, ex),
            timeProvider);
        _externalCheckDebouncer.AttachTo(_lifetime.Lifetime);

        _watcher.DirectoriesChanged.Subscribe(OnDirectoriesChanged).AttachTo(_lifetime.Lifetime);
        _fileSystems.ConnectionStateChanged.Subscribe(e =>
        {
            if (e.State.Value is FileSystemConnected)
                OnDirectoriesChanged([new ResourceUri(e.Scheme, UPath.Root)]);
        }).AttachTo(_lifetime.Lifetime);
        _accessPolicy?.Changed.Subscribe(_ => OnAccessPolicyChanged()).AttachTo(_lifetime.Lifetime);
    }

    public int OpenDocumentCount
    {
        get
        {
            lock (_registryLock)
                return _documentsById.Count;
        }
    }

    public ImmutableArray<DocumentInfo> Current => _openDocuments.CurrentValue;

    public OpenDocument? TryGetOpenDocument(DocumentId documentId)
    {
        lock (_registryLock)
            return _documentsById.GetValueOrDefault(documentId);
    }

    public ImmutableArray<OpenDocument> GetOpenDocumentsSnapshot()
    {
        lock (_registryLock)
            return [.. _documentsById.Values];
    }

    public async Task<DocumentId?> TryRestoreRecoveredDocumentAsync(
        DocumentModelId modelId,
        ResourceUri resource,
        Stream draftStream,
        ContentFingerprint baseFingerprint,
        CancellationToken cancellationToken = default)
    {
        if (_contributions?.TryCreateOpenDocumentFactory(modelId) is not { } factory)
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
                ResourceUnchanged(var refreshedFp, var ro) => (refreshedFp, ro, DocumentExternalStatus.InSync),
                ResourceModified(_, var ro) => (baseFingerprint, ro, DocumentExternalStatus.ModifiedExternally),
                ResourceDeleted => (baseFingerprint, false, DocumentExternalStatus.DeletedExternally),
                ResourceUnavailable => (baseFingerprint, false, DocumentExternalStatus.InSync)
            };
        }

        var isMountReadOnly = _accessPolicy?.IsReadOnly(resource) == true;
        var recoveredDoc = await factory.TryCreateRecoveredAsync(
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
        if (recoveredDoc is null)
            return null;

        DocumentId registeredId;
        bool reusedExisting = false;
        lock (_registryLock)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (FindActiveByResource(resource) is { } existing)
            {
                registeredId = existing.Id;
                reusedExisting = true;
            }
            else
            {
                registeredId = recoveredDoc.Id;
                _documentsById.Add(registeredId, recoveredDoc);
            }
        }

        if (reusedExisting)
        {
            await recoveredDoc.DisposeDocumentAsync().ConfigureAwait(false);
            return registeredId;
        }

        SyncOpenDocumentsState(syncWatchers: true);
        if (Volatile.Read(ref _disposed) == 0)
            _opened.OnNext(recoveredDoc.Info);
        return registeredId;
    }

    public async Task<DocumentOpenResult<TDocument>> OpenAsync<TDocument>(
        ResourceUri resource,
        CancellationToken cancellationToken = default)
        where TDocument : class, IDocument
    {
        if (_contributions is null || !_contributions.Current.TryGetDocumentByType(typeof(TDocument), out var item))
            throw new NotSupportedException($"Document type '{typeof(TDocument).Name}' is not registered.");

        var untyped = await OpenAsync(item.Model.ModelId, resource, cancellationToken).ConfigureAwait(false);
        return untyped switch
        {
            DocumentOpened<IDocument>(var id, var doc) when doc is TDocument typed => new DocumentOpened<TDocument>(id, typed),
            DocumentOpened<IDocument>(_, var doc) => throw new NotSupportedException(
                $"The open document is of type '{doc.GetType().Name}', not '{typeof(TDocument).Name}'."),
            DocumentOpenRejected rejected => rejected,
            DocumentOpenOccupied occupied => occupied
        };
    }

    public async Task<DocumentOpenResult<IDocument>> OpenAsync(
        DocumentModelId modelId,
        ResourceUri resource,
        CancellationToken ct = default)
    {
        var factory = _contributions?.TryCreateOpenDocumentFactory(modelId)
            ?? throw new NotSupportedException($"Document model '{modelId}' is not registered.");
        var openKey = (resource, modelId);

        OpenDocument? existing;
        Task<OpenOutcome>? inFlightTask;
        TaskCompletionSource<OpenOutcome>? newOpen = null;

        lock (_registryLock)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_reservedSaveDestinations.Contains(resource))
                throw new IOException("The resource is being saved.");

            existing = FindActiveByResource(resource);
            if (existing is not null)
            {
                if (existing.ModelId != modelId)
                    return new DocumentOpenOccupied(FormatCrossModelOccupiedMessage(existing, factory.ModelName));

                inFlightTask = null;
            }
            else if (!_inFlightOpens.TryGetValue(openKey, out inFlightTask))
            {
                newOpen = new TaskCompletionSource<OpenOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
                inFlightTask = newOpen.Task;
                _inFlightOpens.Add(openKey, inFlightTask);
            }
        }

        if (newOpen is not null)
            _ = CompleteOpenAsync(modelId, resource, factory, openKey, newOpen);

        if (existing is null)
        {
            var result = await inFlightTask!.WaitAsync(ct).ConfigureAwait(false);
            if (result is OpenOutcomeRejected(var rejection))
                return new DocumentOpenRejected(rejection);

            existing = result switch
            {
                OpenOutcomeReady(var openedDoc) => openedDoc,
                OpenOutcomeRejected => throw new InvalidOperationException()
            };

            if (existing.ModelId != modelId)
                return new DocumentOpenOccupied(FormatCrossModelOccupiedMessage(existing, factory.ModelName));
        }

        return new DocumentOpened<IDocument>(existing.Id, existing.Document);
    }

    private async Task CompleteOpenAsync(
        DocumentModelId modelId,
        ResourceUri resource,
        OpenDocumentFactory factory,
        (ResourceUri Resource, DocumentModelId ModelId) openKey,
        TaskCompletionSource<OpenOutcome> completion)
    {
        try
        {
            completion.SetResult(await OpenCoreAsync(modelId, resource, factory, openKey).ConfigureAwait(false));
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

    private async Task<OpenOutcome> OpenCoreAsync(
        DocumentModelId modelId,
        ResourceUri resource,
        OpenDocumentFactory factory,
        (ResourceUri Resource, DocumentModelId ModelId) openKey)
    {
        try
        {
            var shutdownCt = _lifetime.Lifetime.Token;
            ContentFingerprint fingerprint;
            bool isFileReadOnly;
            object? initialContent;

            if (resource.Scheme == ResourceScheme.Untitled)
            {
                if (!factory.CanCreateNew)
                {
                    return new OpenOutcomeRejected(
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
                    return new OpenOutcomeRejected(rejected.Reason);

                if (readOutcome.Value is not UntypedDocumentRead(var decodedContent))
                    throw new InvalidOperationException("The document format returned no content.");

                fingerprint = readFingerprint;
                isFileReadOnly = readOnly;
                initialContent = decodedContent;
            }

            var isMountReadOnly = _accessPolicy?.IsReadOnly(resource) == true;
            var candidate = await factory.CreateAsync(
                this,
                modelId,
                resource,
                fingerprint,
                isFileReadOnly,
                initialContent,
                isMountReadOnly,
                _accessPolicy).ConfigureAwait(false);

            OpenDocument? winner;
            bool lostRace = false;
            lock (_registryLock)
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (_reservedSaveDestinations.Contains(resource))
                    throw new IOException("The resource is being saved.");

                var concurrent = FindActiveByResource(resource);
                if (concurrent is not null)
                {
                    winner = concurrent;
                    lostRace = true;
                }
                else
                {
                    _documentsById.Add(candidate.Id, candidate);
                    winner = candidate;
                }
            }

            if (lostRace)
            {
                await candidate.DisposeDocumentAsync().ConfigureAwait(false);
                return new OpenOutcomeReady(winner);
            }

            SyncOpenDocumentsState(syncWatchers: true);
            if (Volatile.Read(ref _disposed) == 0)
                _opened.OnNext(winner.Info);
            return new OpenOutcomeReady(winner);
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
        var doc = TryGetOpenDocument(documentId);
        if (doc is null)
            return new DocumentSaveFailed("The document is closed.");

        var result = await doc.SaveAsync(conflictPolicy, cancellationToken).ConfigureAwait(false);
        if (result.Value is DocumentSaved && Volatile.Read(ref _disposed) == 0)
            _saved.OnNext(doc.Info);
        return result;
    }

    public async Task<DocumentSaveResult> SaveAsAsync(
        DocumentId documentId,
        ResourceUri destination,
        SaveAsMode mode = SaveAsMode.CreateNew,
        CancellationToken cancellationToken = default)
    {
        var doc = TryGetOpenDocument(documentId);
        if (doc is null)
            return new DocumentSaveFailed("The document is closed.");

        var result = await doc.SaveAsAsync(destination, mode, cancellationToken).ConfigureAwait(false);
        if (result.Value is DocumentSaved && Volatile.Read(ref _disposed) == 0)
            _saved.OnNext(doc.Info);
        return result;
    }

    public Task<DocumentReloadResult> ReloadAsync(
        DocumentId documentId,
        CancellationToken cancellationToken = default)
    {
        var doc = TryGetOpenDocument(documentId);
        return doc is not null
            ? doc.ReloadAsync(cancellationToken)
            : Task.FromResult<DocumentReloadResult>(new DocumentReloadRejected("The document is closed."));
    }

    public async Task CloseAsync(DocumentId documentId)
    {
        var doc = TryGetOpenDocument(documentId);
        if (doc is null)
            return;

        var closeResult = await doc.CloseWithoutViewsAsync().ConfigureAwait(false);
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
        var doc = TryGetOpenDocument(documentId);
        if (doc is null)
            return new ViewLeaseRejected("The document is closed.");

        if (doc.ModelId != editorModelId)
            return new ViewLeaseRejected("The editor does not support this document model.");

        var reservation = await doc.ReserveViewAsync(editorId, editorName, supportsConcurrentEditors)
            .ConfigureAwait(false);

        return reservation switch
        {
            ViewReservationGranted granted => new ViewLeaseGranted(
                new DocumentViewLease(doc, granted.LeaseId),
                doc.Document),
            ViewReservationRejected rejected => new ViewLeaseRejected(rejected.Message)
        };
    }

    public Task CheckExternalChangesAsync(CancellationToken cancellationToken = default) =>
        CheckOpenDocumentsExternalChangesAsync(changedDirectories: null, cancellationToken);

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

        return CheckOpenDocumentsExternalChangesAsync(directories, cancellationToken);
    }

    private async Task CheckOpenDocumentsExternalChangesAsync(
        ImmutableArray<ResourceUri>? changedDirectories,
        CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        OpenDocument[] docs;
        lock (_registryLock)
        {
            docs =
            [
                .. _documentsById.Values.Where(s =>
                    changedDirectories is not { } dirs || IsUnderAnyDirectory(s.Info.Resource, dirs))
            ];
        }

        foreach (var doc in docs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await doc.CheckExternalChangeAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (IOException)
            {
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

        OpenDocument[] docs;
        lock (_registryLock)
            docs = [.. _documentsById.Values];

        foreach (var doc in docs)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            var isMountReadOnly = _accessPolicy.IsReadOnly(doc.Info.Resource);
            _lifetime.Lifetime.RunBackground(
                ct => doc.UpdateMountPolicyAsync(isMountReadOnly, ct),
                ex => LogMountPolicyRefreshFailed(_logger, ex));
        }
    }

    void IDocumentHost.OnDocumentClosed(OpenDocument doc)
    {
        lock (_registryLock)
            _documentsById.Remove(doc.Id);

        SyncOpenDocumentsState(syncWatchers: true);
        if (Volatile.Read(ref _disposed) == 0)
            _closed.OnNext(doc.Info);
    }

    void IDocumentHost.OnDocumentInfoChanged(OpenDocument doc) =>
        SyncOpenDocumentsState(syncWatchers: false);

    void IDocumentHost.OnDestinationSaved(ResourceUri destination) =>
        SyncOpenDocumentsState(syncWatchers: true);

    void IDocumentHost.OnCleanDocumentDeletedExternally(DocumentId documentId)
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

            ImmutableArray<DocumentInfo> snapshot = [.. _documentsById.Values.Select(static s => s.Info)];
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

    bool IDocumentHost.TryReserveSaveDestination(
        OpenDocument doc,
        ResourceUri destination,
        [NotNullWhen(true)] out IDisposable? reservation,
        [NotNullWhen(false)] out string? conflictReason)
    {
        lock (_registryLock)
        {
            if (FindActiveByResource(destination) is { } existing && existing != doc)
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

    private OpenDocument? FindActiveByResource(ResourceUri resource) =>
        _documentsById.Values.FirstOrDefault(doc =>
            !doc.IsClosed &&
            _storage.IsSameResource(doc.Info.Resource, resource));

    private static string FormatEditorList(IEnumerable<string> editorNames) =>
        string.Join(", ", editorNames.Distinct(StringComparer.Ordinal).Select(name => $"'{name}'"));

    private static string FormatCrossModelOccupiedMessage(OpenDocument existing, ScopedLocalizationKey requestedModelName)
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

        _lifetime.Dispose();

        OpenDocument[] docs;
        lock (_registryLock)
        {
            docs = [.. _documentsById.Values];
            _documentsById.Clear();
            _inFlightOpens.Clear();
            _pendingChangedDirectories.Clear();
            _openDocumentsPublisher.ClearUnderLock();
        }

        foreach (var doc in docs)
            await doc.DisposeDocumentAsync().ConfigureAwait(false);

        _closed.OnCompleted();
        _closed.Dispose();
        _saved.OnCompleted();
        _saved.Dispose();
        _opened.OnCompleted();
        _opened.Dispose();
        _cleanDeletedDocuments.OnCompleted();
        _cleanDeletedDocuments.Dispose();
        _openDocuments.Dispose();
    }

    private sealed class DestinationReservation(DocumentService owner, ResourceUri destination) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                owner.ReleaseSaveDestination(destination);
        }
    }
}

public sealed record RecoveryDraftEntry(
    DocumentId DocumentId,
    WorkspaceId WorkspaceId,
    ResourceUri Resource,
    DocumentModelId ModelId,
    ImmutableArray<EditorId> EditorIds,
    ContentFingerprint BaseFingerprint);

public sealed record LoadedRecoveryDraft(
    RecoveryDraftEntry Entry,
    byte[] DraftBytes);

public sealed partial class DocumentRecoveryStore(AppHome home) : IDisposable
{
    private static readonly UPath RecoveryDir = UPath.Root / "recovery";
    private static readonly UPath IndexPath = RecoveryDir / "index.json";

    private readonly AsyncLock _ioLock = new();
    private readonly Dictionary<DocumentId, RecoveryEntryDto> _activeEntries = [];
    private int _disposed;

    [JsonSourceGenerationOptions(
        WriteIndented = true,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(RecoveryIndexDto))]
    private sealed partial class DocumentRecoveryJsonContext : JsonSerializerContext;

    private sealed record RecoveryIndexDto(List<RecoveryEntryDto> Entries);

    private sealed record RecoveryEntryDto(
        string DocumentId,
        string WorkspaceId,
        string Resource,
        string ModelId,
        List<string> EditorIds,
        long BaseLength,
        long BaseLastWriteUtcTicks,
        string? BaseSha256Hex,
        string DraftFileName);

    public async Task<ImmutableArray<LoadedRecoveryDraft>> LoadPendingDraftsAsync(CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var json = await AppHome.ReadTextIfExistsAsync(home.State, IndexPath, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
                return [];

            RecoveryIndexDto? index;
            try
            {
                index = JsonSerializer.Deserialize(json, DocumentRecoveryJsonContext.Default.RecoveryIndexDto);
            }
            catch (JsonException)
            {
                return [];
            }

            if (index?.Entries is not { Count: > 0 } entries)
                return [];

            var results = ImmutableArray.CreateBuilder<LoadedRecoveryDraft>(entries.Count);
            foreach (var dto in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryFromDto(dto, out var entry))
                    continue;

                var blobPath = RecoveryDir / dto.DraftFileName;
                if (!await home.State.FileExistsAsync(blobPath, cancellationToken).ConfigureAwait(false))
                    continue;

                try
                {
                    var bytes = await AppHome.ReadBytesAsync(home.State, blobPath, cancellationToken).ConfigureAwait(false);
                    results.Add(new LoadedRecoveryDraft(entry, bytes));
                }
                catch (IOException)
                {
                }
            }

            return results.ToImmutable();
        }
    }

    public async Task UpsertDraftAsync(
        RecoveryDraftEntry entry,
        ReadOnlyMemory<byte> draftBytes,
        CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            var draftFileName = $"{entry.DocumentId.Value:N}.bak";
            var blobPath = RecoveryDir / draftFileName;
            await AppHome.WriteBytesAtomicallyAsync(home.State, blobPath, draftBytes, cancellationToken).ConfigureAwait(false);

            _activeEntries[entry.DocumentId] = ToDto(entry, draftFileName);
            await WriteIndexLockedAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task RemoveDraftAsync(DocumentId documentId, CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var draftFileName = _activeEntries.Remove(documentId, out var removed)
                ? removed.DraftFileName
                : $"{documentId.Value:N}.bak";

            await AppHome.DeleteIfExistsAsync(home.State, RecoveryDir / draftFileName, recursive: false, cancellationToken).ConfigureAwait(false);
            if (_activeEntries.Count == 0)
                await AppHome.DeleteIfExistsAsync(home.State, RecoveryDir, recursive: true, cancellationToken).ConfigureAwait(false);
            else
                await WriteIndexLockedAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task PruneStaleDraftFilesAsync(CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            if (_activeEntries.Count == 0)
            {
                await AppHome.DeleteIfExistsAsync(home.State, RecoveryDir, recursive: true, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (!await home.State.DirectoryExistsAsync(RecoveryDir, cancellationToken).ConfigureAwait(false))
                return;

            var keepFiles = _activeEntries.Values
                .Select(static e => e.DraftFileName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            keepFiles.Add("index.json");

            await foreach (var filePath in home.State.EnumerateFilesAsync(RecoveryDir, cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = filePath.GetName();
                if (!keepFiles.Contains(name))
                    await AppHome.DeleteIfExistsAsync(home.State, filePath, recursive: false, cancellationToken).ConfigureAwait(false);
            }

            await WriteIndexLockedAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task ClearAllAsync(CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            _activeEntries.Clear();
            await AppHome.DeleteIfExistsAsync(home.State, RecoveryDir, recursive: true, cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _ioLock.Dispose();
    }

    private Task WriteIndexLockedAsync(CancellationToken ct)
    {
        var dto = new RecoveryIndexDto([.. _activeEntries.Values]);
        var json = JsonSerializer.Serialize(dto, DocumentRecoveryJsonContext.Default.RecoveryIndexDto);
        return AppHome.WriteTextAtomicallyAsync(home.State, IndexPath, json, ct);
    }

    private static RecoveryEntryDto ToDto(RecoveryDraftEntry entry, string draftFileName) =>
        new(
            entry.DocumentId.Value.ToString("N"),
            entry.WorkspaceId.Value.ToString("D"),
            entry.Resource.ToString(),
            entry.ModelId.Value,
            [.. entry.EditorIds.Select(static e => e.Value)],
            entry.BaseFingerprint.Length,
            entry.BaseFingerprint.LastWriteUtc.Ticks,
            entry.BaseFingerprint.HasHash ? Convert.ToHexString(entry.BaseFingerprint.Sha256.AsSpan()) : null,
            draftFileName);

    private static bool TryFromDto(
        RecoveryEntryDto dto,
        [NotNullWhen(true)] out RecoveryDraftEntry? entry)
    {
        entry = null;
        if (!Guid.TryParse(dto.DocumentId, out var docGuid) ||
            string.IsNullOrWhiteSpace(dto.Resource) ||
            !ResourceUri.TryParse(dto.Resource, out var resource) ||
            string.IsNullOrWhiteSpace(dto.ModelId) ||
            !DocumentModelId.TryParse(dto.ModelId, null, out var modelId) ||
            string.IsNullOrWhiteSpace(dto.DraftFileName))
        {
            return false;
        }

        var wsId = Guid.TryParse(dto.WorkspaceId, out var wsGuid)
            ? new WorkspaceId(wsGuid)
            : WorkspacePathRules.EmptySessionId;

        var editorIds = ImmutableArray.CreateBuilder<EditorId>();
        if (dto.EditorIds is not null)
        {
            foreach (var rawEditor in dto.EditorIds)
            {
                if (EditorId.TryParse(rawEditor, null, out var parsedEditor) && !editorIds.Contains(parsedEditor))
                    editorIds.Add(parsedEditor);
            }
        }

        ImmutableArray<byte> sha256 = [];
        if (!string.IsNullOrWhiteSpace(dto.BaseSha256Hex))
        {
            try
            {
                sha256 = ImmutableCollectionsMarshal.AsImmutableArray(Convert.FromHexString(dto.BaseSha256Hex));
            }
            catch (FormatException)
            {
                sha256 = [];
            }
        }

        var baseFp = new ContentFingerprint(
            dto.BaseLength,
            new DateTime(dto.BaseLastWriteUtcTicks, DateTimeKind.Utc),
            sha256);

        entry = new RecoveryDraftEntry(
            new DocumentId(docGuid),
            wsId,
            resource,
            modelId,
            editorIds.ToImmutable(),
            baseFp);
        return true;
    }
}
