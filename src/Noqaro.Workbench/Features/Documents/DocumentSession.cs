using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.Ports;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Workspace;
using R3;
using Zio;

namespace Noqaro.Workbench.Documents;

public sealed record ViewReservationRejected(string Message);
public sealed record ViewReservationGranted(Guid LeaseId);
public union ViewReservationResult(ViewReservationGranted, ViewReservationRejected);

public sealed record CloseAllowed
{
    private CloseAllowed() { }
    public static CloseAllowed Instance { get; } = new();
}

public sealed record CloseAlreadyClosed
{
    private CloseAlreadyClosed() { }
    public static CloseAlreadyClosed Instance { get; } = new();
}

public sealed record CloseBlockedByViews
{
    private CloseBlockedByViews() { }
    public static CloseBlockedByViews Instance { get; } = new();
}

public union CloseSessionResult(CloseAllowed, CloseAlreadyClosed, CloseBlockedByViews);

internal interface IDocumentSessionHost
{
    bool TryReserveSaveDestination(
        DocumentSession session,
        ResourceUri destination,
        [NotNullWhen(true)] out IDisposable? reservation,
        [NotNullWhen(false)] out string? conflictReason);
    void OnDestinationSaved(ResourceUri destination);
    void OnSessionInfoChanged(DocumentSession session);
    void OnSessionClosed(DocumentSession session);
    void OnCleanSessionDeletedExternally(DocumentId documentId);
}

public sealed class DocumentViewLease : IAsyncDisposable
{
    private readonly DocumentSession _session;
    private readonly Guid _leaseId;
    private int _released;

    internal DocumentViewLease(DocumentSession session, Guid leaseId)
    {
        _session = session;
        _leaseId = leaseId;
    }

    internal DocumentSession Session => _session;
    public ReadOnlyReactiveProperty<DocumentInfo> InfoFeed => _session.InfoFeed;

    public IDisposable SubscribeInfo(Action<DocumentInfo> onChanged) =>
        _session.SubscribeInfo(onChanged);

    internal Task<DocumentInfo> CommitAsync(
        Func<Task>? flushPendingEditsAsync = null,
        Func<IDocument, Func<Task>>? replaceDocumentOnUi = null) =>
        _session.CommitViewAsync(_leaseId, flushPendingEditsAsync, replaceDocumentOnUi);

    public Task<DocumentInfo> GetInfoAsync() => _session.GetInfoAsync();

    public Task<DocumentSaveResult> SaveAsync(
        SaveConflictPolicy conflictPolicy = SaveConflictPolicy.Reject,
        CancellationToken cancellationToken = default) =>
        _session.SaveAsync(conflictPolicy, cancellationToken);

    public Task<DocumentSaveResult> SaveAsAsync(
        ResourceUri destination,
        SaveAsMode mode = SaveAsMode.CreateNew,
        CancellationToken cancellationToken = default) =>
        _session.SaveAsAsync(destination, mode, cancellationToken);

    public Task<DocumentReloadResult> ReloadAsync(CancellationToken cancellationToken = default) =>
        _session.ReloadAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0)
            return;

        try
        {
            await _session.ReleaseViewAsync(_leaseId).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
    }
}

public sealed class DocumentSessionFactory(
    IDocumentRuntimeAdapter adapter,
    IServiceProvider services,
    VfsResourceStorage storage,
    ScopedLocalizationKey modelName,
    WorkspaceAccessPolicy? accessPolicy = null,
    IUiDispatcher? ui = null,
    ILocalization? localization = null)
{
    private readonly IUiDispatcher _ui = ui ?? ImmediateUiDispatcher.Instance;

    public ScopedLocalizationKey ModelName { get; } = modelName;
    public IDocumentRuntimeAdapter Adapter => adapter;
    public bool CanCreateNew => adapter.CanCreateNew;

    public object? CreateInitialContent(ResourceUri resource) =>
        adapter.CreateInitialContent(resource);

    public Task<UntypedDocumentReadResult> ReadAsync(
        ResourceUri resource,
        Stream content,
        CancellationToken cancellationToken) =>
        adapter.ReadAsync(services, resource, content, cancellationToken);

    internal Task<DocumentSession> CreateSessionAsync(
        IDocumentSessionHost host,
        DocumentModelId modelId,
        ResourceUri resource,
        ContentFingerprint fingerprint,
        bool isFileReadOnly,
        object? initialContent,
        bool isMountReadOnly = false,
        WorkspaceAccessPolicy? runtimeAccessPolicy = null) =>
        _ui.InvokeAsync(() => DocumentSession.CreateInitial(
            adapter,
            services,
            storage,
            host,
            _ui,
            modelId,
            ModelName,
            resource,
            fingerprint,
            isFileReadOnly,
            isMountReadOnly,
            initialContent,
            runtimeAccessPolicy ?? accessPolicy,
            localization));

    internal async Task<DocumentSession?> TryCreateRecoveredSessionAsync(
        IDocumentSessionHost host,
        DocumentModelId modelId,
        ResourceUri resource,
        Stream draftContent,
        ContentFingerprint persistedFingerprint,
        bool isFileReadOnly,
        bool isMountReadOnly,
        DocumentExternalStatus externalStatus,
        WorkspaceAccessPolicy? runtimeAccessPolicy,
        CancellationToken cancellationToken)
    {
        var readResult = await adapter.ReadAsync(services, resource, draftContent, cancellationToken).ConfigureAwait(false);
        if (readResult.Value is not UntypedDocumentRead(var content))
            return null;

        return await _ui.InvokeAsync(() => DocumentSession.CreateRecovered(
            adapter,
            services,
            storage,
            host,
            _ui,
            modelId,
            ModelName,
            resource,
            persistedFingerprint,
            isFileReadOnly,
            isMountReadOnly,
            externalStatus,
            content,
            runtimeAccessPolicy ?? accessPolicy,
            localization)).ConfigureAwait(false);
    }
}

/// <summary>
/// Per-document runtime session pairing UI-affine <see cref="IDocument"/> state with serialized background storage I/O.
/// </summary>
internal sealed class DocumentSession : IDocumentHostCallbacks
{
    private sealed record ViewSlot(
        Guid LeaseId,
        EditorId EditorId,
        ScopedLocalizationKey EditorName,
        bool SupportsConcurrentEditors,
        bool IsCommitted,
        Func<Task>? Flusher = null,
        Func<IDocument, Func<Task>>? ReplaceOnUi = null);

    private readonly IDocumentRuntimeAdapter _adapter;
    private readonly IServiceProvider _services;
    private readonly VfsResourceStorage _storage;
    private readonly IDocumentSessionHost _host;
    private readonly IUiDispatcher _ui;
    private readonly WorkspaceAccessPolicy? _accessPolicy;
    private readonly ILocalization? _localization;
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly Lock _stateGate = new();
    private readonly Dictionary<Guid, ViewSlot> _views = [];
    private readonly SynchronizedReactiveProperty<DocumentInfo> _infoFeed;

    private DocumentActivation _activation;
    private CompositeDisposable _docSubscriptions = new();
    private ContentVersion _savedVersion;
    private ContentFingerprint _persistedFingerprint;
    private ResourceUri _resource;
    private LocalizedText? _customTitle;
    private bool _isContentReadOnly;
    private bool _isFileReadOnly;
    private bool _isMountReadOnly;
    private DocumentExternalStatus _externalStatus;
    private bool _hasEverHadView;
    private bool _isClosed;
    private int _disposed;

    private DocumentSession(
        DocumentId id,
        DocumentModelId modelId,
        ScopedLocalizationKey modelName,
        IDocumentRuntimeAdapter adapter,
        IServiceProvider services,
        VfsResourceStorage storage,
        IDocumentSessionHost host,
        IUiDispatcher ui,
        WorkspaceAccessPolicy? accessPolicy,
        ILocalization? localization,
        ResourceUri resource,
        ContentFingerprint persistedFingerprint,
        bool isFileReadOnly,
        bool isMountReadOnly,
        DocumentExternalStatus externalStatus)
    {
        Id = id;
        ModelId = modelId;
        ModelName = modelName;
        _adapter = adapter;
        _services = services;
        _storage = storage;
        _host = host;
        _ui = ui;
        _accessPolicy = accessPolicy;
        _localization = localization;
        _resource = resource;
        _persistedFingerprint = persistedFingerprint;
        _isFileReadOnly = isFileReadOnly;
        _isMountReadOnly = isMountReadOnly;
        _externalStatus = externalStatus;
        _activation = null!;
        _infoFeed = new SynchronizedReactiveProperty<DocumentInfo>(
            new DocumentInfo(id, default, resource, modelId, ResolveEffectiveTitle(resource, customTitle: null)));
    }

    internal static DocumentSession CreateInitial(
        IDocumentRuntimeAdapter adapter,
        IServiceProvider services,
        VfsResourceStorage storage,
        IDocumentSessionHost host,
        IUiDispatcher ui,
        DocumentModelId modelId,
        ScopedLocalizationKey modelName,
        ResourceUri resource,
        ContentFingerprint fingerprint,
        bool isFileReadOnly,
        bool isMountReadOnly,
        object? initialContent,
        WorkspaceAccessPolicy? accessPolicy,
        ILocalization? localization = null)
    {
        var session = new DocumentSession(
            DocumentId.New(),
            modelId,
            modelName,
            adapter,
            services,
            storage,
            host,
            ui,
            accessPolicy,
            localization,
            resource,
            fingerprint,
            isFileReadOnly,
            isMountReadOnly,
            DocumentExternalStatus.InSync);

        session.ActivateInitialOnUi(initialContent, isRecoveredDirty: false);
        return session;
    }

    internal static DocumentSession CreateRecovered(
        IDocumentRuntimeAdapter adapter,
        IServiceProvider services,
        VfsResourceStorage storage,
        IDocumentSessionHost host,
        IUiDispatcher ui,
        DocumentModelId modelId,
        ScopedLocalizationKey modelName,
        ResourceUri resource,
        ContentFingerprint persistedFingerprint,
        bool isFileReadOnly,
        bool isMountReadOnly,
        DocumentExternalStatus externalStatus,
        object? recoveredContent,
        WorkspaceAccessPolicy? accessPolicy,
        ILocalization? localization = null)
    {
        var session = new DocumentSession(
            DocumentId.New(),
            modelId,
            modelName,
            adapter,
            services,
            storage,
            host,
            ui,
            accessPolicy,
            localization,
            resource,
            persistedFingerprint,
            isFileReadOnly,
            isMountReadOnly,
            externalStatus);

        session.ActivateInitialOnUi(recoveredContent, isRecoveredDirty: true);
        return session;
    }

    internal DocumentId Id { get; }
    internal DocumentModelId ModelId { get; }
    internal ScopedLocalizationKey ModelName { get; }
    internal IDocument Document => Volatile.Read(ref _activation).Document;
    internal DocumentInfo Info => _infoFeed.CurrentValue;
    internal ReadOnlyReactiveProperty<DocumentInfo> InfoFeed => _infoFeed;

    internal ContentFingerprint PersistedFingerprint
    {
        get
        {
            lock (_stateGate)
                return _persistedFingerprint;
        }
    }

    internal bool IsClosed
    {
        get
        {
            lock (_stateGate)
                return _isClosed;
        }
    }

    internal ImmutableArray<EditorId> GetOpenEditorIds()
    {
        lock (_stateGate)
            return [.. _views.Values.Where(static v => v.IsCommitted).Select(static v => v.EditorId).Distinct()];
    }

    internal ImmutableArray<string> GetOpenEditorNames()
    {
        lock (_stateGate)
        {
            return
            [
                .. _views.Values
                    .Select(v => ResolveKeyOrRaw(v.EditorName))
                    .Distinct(StringComparer.Ordinal)
            ];
        }
    }

    internal string GetResolvedModelName() => ResolveKeyOrRaw(ModelName);

    internal string ResolveKeyOrRaw(ScopedLocalizationKey key) =>
        _localization is not null && key.IsInitialized
            ? _localization[key]
            : (key.Key.IsInitialized ? key.Key.Value : key.ToString());

    internal IDisposable SubscribeInfo(Action<DocumentInfo> onChanged) =>
        _infoFeed.Skip(1).Subscribe(onChanged);

    void IDocumentHostCallbacks.SetTitle(LocalizedText? customTitle)
    {
        DocumentInfo? next = null;
        lock (_stateGate)
        {
            if (_isClosed || _customTitle == customTitle)
                return;

            _customTitle = customTitle;
            if (_activation is not null)
                _ = TryComputeInfoLocked(out next);
        }

        if (next is not null)
            PublishInfoChange(next);
    }

    void IDocumentHostCallbacks.SetContentReadOnly(bool isReadOnly)
    {
        DocumentInfo? next = null;
        lock (_stateGate)
        {
            if (_isClosed || _isContentReadOnly == isReadOnly)
                return;

            _isContentReadOnly = isReadOnly;
            if (_activation is not null)
                _ = TryComputeInfoLocked(out next);
        }

        if (next is not null)
            PublishInfoChange(next);
    }

    private void ActivateInitialOnUi(object? initialContent, bool isRecoveredDirty)
    {
        var initialEffectiveRo = ComputeReadOnlyReasons(_isContentReadOnly, _isFileReadOnly, _isMountReadOnly, _externalStatus) != DocumentReadOnlyReasons.None;
        var activation = _adapter.ActivateDocument(_services, Id, _resource, initialEffectiveRo, initialContent, this);

        DocumentInfo initialInfo;
        lock (_stateGate)
        {
            _activation = activation;
            _savedVersion = isRecoveredDirty ? default : activation.Document.Version.CurrentValue;
            _ = TryComputeInfoLocked(out var computed, force: true);
            initialInfo = computed!;
        }

        activation.UpdateIsReadOnly(initialInfo.IsReadOnly);
        _infoFeed.Value = initialInfo;
        BindDocumentStreams(activation);
    }

    private void BindDocumentStreams(DocumentActivation activation)
    {
        var bag = new CompositeDisposable();
        var doc = activation.Document;

        doc.Version.Skip(1).Subscribe(_ => RefreshAndPublishIfChanged(activation)).AddTo(bag);
        _localization?.Culture.Skip(1).Subscribe(_ => RefreshAndPublishIfChanged(activation)).AddTo(bag);

        Interlocked.Exchange(ref _docSubscriptions, bag).Dispose();
    }

    private void RefreshAndPublishIfChanged(DocumentActivation expectedActivation)
    {
        DocumentInfo? next = null;
        lock (_stateGate)
        {
            if (_isClosed || !ReferenceEquals(_activation, expectedActivation))
                return;

            _ = TryComputeInfoLocked(out next);
        }

        if (next is not null)
            PublishInfoChange(next);
    }

    private bool TryComputeInfoLocked([NotNullWhen(true)] out DocumentInfo? next, bool force = false)
    {
        var doc = _activation.Document;
        var version = doc.Version.CurrentValue;
        var reasons = ComputeReadOnlyReasons(_isContentReadOnly, _isFileReadOnly, _isMountReadOnly, _externalStatus);
        var isDirty = version != _savedVersion;
        var title = ResolveEffectiveTitle(_resource, _customTitle);

        var candidate = new DocumentInfo(
            Id,
            version,
            _resource,
            ModelId,
            title,
            reasons,
            isDirty,
            _externalStatus);

        if (!force && candidate == _infoFeed.CurrentValue)
        {
            next = null;
            return false;
        }

        next = candidate;
        return true;
    }

    private void PublishInfoChange(DocumentInfo next)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _activation.UpdateIsReadOnly(next.IsReadOnly);
        _infoFeed.Value = next;
        _host.OnSessionInfoChanged(this);
    }

    private static DocumentReadOnlyReasons ComputeReadOnlyReasons(
        bool isContentReadOnly,
        bool isFileReadOnly,
        bool isMountReadOnly,
        DocumentExternalStatus externalStatus)
    {
        var effectiveFileReadOnly = externalStatus == DocumentExternalStatus.DeletedExternally ? false : isFileReadOnly;
        return
            (isContentReadOnly ? DocumentReadOnlyReasons.ContentModel : DocumentReadOnlyReasons.None) |
            (effectiveFileReadOnly ? DocumentReadOnlyReasons.FileAttribute : DocumentReadOnlyReasons.None) |
            (isMountReadOnly ? DocumentReadOnlyReasons.MountPolicy : DocumentReadOnlyReasons.None);
    }

    private string ResolveEffectiveTitle(ResourceUri resource, LocalizedText? customTitle)
    {
        if (customTitle is { IsEmpty: false } custom)
        {
            return custom.Value switch
            {
                LocalizationKey key when key.IsInitialized =>
                    _localization is not null
                        ? _localization[new ScopedLocalizationKey(ModelId.Owner, key)]
                        : key.Value,
                string literal => literal,
                _ => DefaultTitle(resource)
            };
        }

        if (resource.Scheme == ResourceScheme.Untitled &&
            _localization is not null &&
            TryParseCanonicalUntitledName(resource.Path.GetName(), out var index, out var extension))
        {
            return _localization.Format(L10n.EditorUntitledTitle, ("index", index)) + extension;
        }

        return DefaultTitle(resource);
    }

    private static bool TryParseCanonicalUntitledName(string? name, out int index, out string extension)
    {
        index = 0;
        extension = string.Empty;
        if (string.IsNullOrEmpty(name) || !name.StartsWith("Untitled-", StringComparison.Ordinal))
            return false;

        var rest = name.AsSpan("Untitled-".Length);
        var dot = rest.IndexOf('.');
        var digits = dot >= 0 ? rest[..dot] : rest;
        if (digits.IsEmpty || !int.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out index) || index <= 0)
            return false;

        extension = dot >= 0 ? rest[dot..].ToString() : string.Empty;
        return true;
    }

    private static string DefaultTitle(ResourceUri resource)
    {
        var name = resource.Path.GetName();
        return string.IsNullOrWhiteSpace(name) ? resource.ToString() : name;
    }

    private async Task<T> RunSerializedIoAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await operation(ct).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    internal async Task<DocumentInfo> GetInfoAsync()
    {
        await FlushViewsAsync().ConfigureAwait(false);
        return await RunSerializedIoAsync(_ => Task.FromResult(Info)).ConfigureAwait(false);
    }

    internal async Task<DocumentSaveResult> SaveAsync(
        SaveConflictPolicy conflictPolicy,
        CancellationToken cancellationToken)
    {
        await FlushViewsAsync().ConfigureAwait(false);
        try
        {
            return await RunSerializedIoAsync(
                ct => ExecuteSaveCoreAsync(destination: null, destinationMode: null, conflictPolicy, ct),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new DocumentSaveFailed("The save operation was canceled.");
        }
    }

    internal async Task<DocumentSaveResult> SaveAsAsync(
        ResourceUri destination,
        SaveAsMode mode,
        CancellationToken cancellationToken)
    {
        await FlushViewsAsync().ConfigureAwait(false);
        try
        {
            return await RunSerializedIoAsync(async ct =>
            {
                ResourceUri currentResource;
                lock (_stateGate)
                    currentResource = _resource;

                if (_storage.IsSameResource(destination, currentResource))
                    return await ExecuteSaveCoreAsync(destination, destinationMode: null, SaveConflictPolicy.Overwrite, ct).ConfigureAwait(false);

                if (!_host.TryReserveSaveDestination(this, destination, out var reservation, out var conflictReason))
                    return new DocumentSaveConflict(conflictReason);

                using (reservation)
                {
                    var result = await ExecuteSaveCoreAsync(destination, mode, SaveConflictPolicy.Overwrite, ct).ConfigureAwait(false);
                    if (result.Value is DocumentSaved)
                        _host.OnDestinationSaved(destination);
                    return result;
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new DocumentSaveFailed("The save operation was canceled.");
        }
    }

    private async Task<DocumentSaveResult> ExecuteSaveCoreAsync(
        ResourceUri? destination,
        SaveAsMode? destinationMode,
        SaveConflictPolicy conflictPolicy,
        CancellationToken cancellationToken)
    {
        ResourceUri target;
        ResourceUri originResource;
        ContentFingerprint baseFp;
        DocumentInfo preSaveInfo;
        bool isClosed;

        lock (_stateGate)
        {
            isClosed = _isClosed;
            originResource = _resource;
            target = destination ?? _resource;
            baseFp = _persistedFingerprint;
            preSaveInfo = _infoFeed.CurrentValue;
        }

        if (isClosed)
            return new DocumentSaveFailed("The document is closed.");

        if (target.Scheme == ResourceScheme.Untitled)
            return new DocumentSaveFailed("Untitled documents must be saved with Save As.");

        bool sameResource = _storage.IsSameResource(target, originResource);
        bool destinationMountReadOnly = _accessPolicy?.IsReadOnly(target) == true;

        if (destinationMode is null)
        {
            if (preSaveInfo.IsReadOnly || destinationMountReadOnly)
                return new DocumentSaveFailed("The document is read-only. Use Save As to save to a writable location.");

            if (conflictPolicy == SaveConflictPolicy.Reject)
            {
                if (preSaveInfo.ExternalStatus == DocumentExternalStatus.DeletedExternally)
                    return new DocumentSaveConflict($"'{target.Path}' was deleted on disk.");
                if (preSaveInfo.ExternalStatus == DocumentExternalStatus.ModifiedExternally)
                    return new DocumentSaveConflict($"'{target.Path}' was modified externally on disk.");
            }
        }
        else
        {
            if (destinationMountReadOnly)
                return new DocumentSaveFailed($"Destination '{target}' is in a read-only workspace mount.");

            if (destinationMode == SaveAsMode.CreateNew && !sameResource)
            {
                var existingInspect = await _storage.InspectAsync(target, ContentFingerprint.Empty, cancellationToken).ConfigureAwait(false);
                if (existingInspect.Value is not StorageDeleted and not StorageUnavailable)
                    return new DocumentSaveConflict($"'{target.Path}' already exists.");
            }
        }

        var (capturedContent, capturedVersion) = await _ui.InvokeAsync(() =>
        {
            var doc = _activation.Document;
            return (_adapter.ExportContent(doc), doc.Version.CurrentValue);
        }).ConfigureAwait(false);

        try
        {
            bool overwriteOrSaveAs = destinationMode is not null || conflictPolicy == SaveConflictPolicy.Overwrite;
            ContentFingerprint? expectedFingerprint = overwriteOrSaveAs ? null : baseFp;

            var writeResult = await _storage.WriteStreamAsync(
                target,
                (output, ct) => _adapter.WriteAsync(_services, capturedContent, target, output, ct),
                expectedFingerprint,
                cancellationToken,
                createParentDirectory: overwriteOrSaveAs).ConfigureAwait(false);

            ContentFingerprint writtenFingerprint;
            switch (writeResult)
            {
                case StorageWriteConflict conflict:
                    if (sameResource)
                    {
                        var inspect = await _storage.InspectAsync(target, baseFp, cancellationToken).ConfigureAwait(false);
                        if (inspect.Value is not StorageUnavailable)
                        {
                            var nextExternal = inspect.Value is StorageDeleted
                                ? DocumentExternalStatus.DeletedExternally
                                : DocumentExternalStatus.ModifiedExternally;
                            bool? fileRo = inspect.Value is StorageModified(_, var ro) ? ro : null;
                            UpdateExternalStatus(nextExternal, fileRo);
                        }
                    }

                    return new DocumentSaveConflict(conflict.Message);

                case StorageWritten written:
                    writtenFingerprint = written.Fingerprint;
                    break;

                default:
                    throw new InvalidOperationException($"Unexpected write result '{writeResult}'.");
            }

            var savedInfo = await _ui.InvokeAsync(() =>
            {
                DocumentInfo? next;
                bool resourceChanged = !sameResource;
                lock (_stateGate)
                {
                    _resource = target;
                    _persistedFingerprint = writtenFingerprint;
                    if (overwriteOrSaveAs || !sameResource)
                        _isFileReadOnly = false;
                    _isMountReadOnly = destinationMountReadOnly;
                    _externalStatus = DocumentExternalStatus.InSync;
                    _savedVersion = capturedVersion;
                    _ = TryComputeInfoLocked(out next, force: true);
                }

                if (resourceChanged)
                    _activation.UpdateResource(target);

                if (next is not null)
                    PublishInfoChange(next);

                return _infoFeed.CurrentValue;
            }).ConfigureAwait(false);

            return new DocumentSaved(savedInfo);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DocumentSaveFailed(ex.Message);
        }
    }

    internal async Task<DocumentReloadResult> ReloadAsync(CancellationToken cancellationToken)
    {
        await FlushViewsAsync().ConfigureAwait(false);
        try
        {
            return await RunSerializedIoAsync(async ct =>
            {
                ResourceUri resource;
                bool isClosed;
                lock (_stateGate)
                {
                    isClosed = _isClosed;
                    resource = _resource;
                }

                if (isClosed)
                    return (DocumentReloadResult)new DocumentReloadRejected("The document is closed.");

                if (resource.Scheme == ResourceScheme.Untitled)
                    return new DocumentReloadRejected("Untitled documents cannot be reloaded from storage.");

                try
                {
                    var (readOutcome, readFp, isFileReadOnly) = await _storage.ReadStreamAsync(
                        resource,
                        (stream, token) => _adapter.ReadAsync(_services, resource, stream, token),
                        static result => result.Value is UntypedDocumentRead,
                        ct).ConfigureAwait(false);

                    if (readOutcome.Value is DocumentReadRejected rejected)
                        return new DocumentReloadRejected(rejected.Reason.Message);

                    if (readOutcome.Value is not UntypedDocumentRead(var reloadedContent))
                        return new DocumentReloadRejected("The document format returned no content.");

                    var isMountReadOnly = _accessPolicy?.IsReadOnly(resource) == true;
                    var reloadedInfo = await ApplyReloadedContentOnUiAsync(
                        reloadedContent,
                        readFp,
                        isFileReadOnly,
                        isMountReadOnly).ConfigureAwait(false);
                    return new DocumentReloaded(reloadedInfo);
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    if (Info.IsDirty)
                        UpdateExternalStatus(DocumentExternalStatus.DeletedExternally, isFileReadOnly: false);

                    return new DocumentReloadRejected($"'{resource.Path}' no longer exists on disk.");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return new DocumentReloadRejected(ex.Message);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new DocumentReloadRejected("The reload operation was canceled.");
        }
    }

    private async Task<DocumentInfo> ApplyReloadedContentOnUiAsync(
        object? reloadedContent,
        ContentFingerprint readFp,
        bool isFileReadOnly,
        bool isMountReadOnly)
    {
        var (info, oldViewCleanups, oldActivationToDispose) = await _ui.InvokeAsync(() =>
        {
            if (_adapter.TryReloadInPlace(_activation.Document, reloadedContent))
            {
                DocumentInfo? next;
                lock (_stateGate)
                {
                    _persistedFingerprint = readFp;
                    _isFileReadOnly = isFileReadOnly;
                    _isMountReadOnly = isMountReadOnly;
                    _externalStatus = DocumentExternalStatus.InSync;
                    _savedVersion = _activation.Document.Version.CurrentValue;
                    _ = TryComputeInfoLocked(out next, force: true);
                }

                if (next is not null)
                    PublishInfoChange(next);

                return (_infoFeed.CurrentValue, ImmutableArray<Func<Task>>.Empty, (DocumentActivation?)null);
            }

            var nextEffectiveRo = ComputeReadOnlyReasons(
                isContentReadOnly: false,
                isFileReadOnly,
                isMountReadOnly,
                DocumentExternalStatus.InSync) != DocumentReadOnlyReasons.None;

            LocalizedText? stagedTitle = null;
            bool stagedContentRo = false;
            var stagingCallbacks = new StagingHostCallbacks(
                t => stagedTitle = t,
                ro => stagedContentRo = ro);

            var nextActivation = _adapter.ActivateDocument(
                _services,
                Id,
                _resource,
                nextEffectiveRo,
                reloadedContent,
                stagingCallbacks);
            stagingCallbacks.ForwardTo(this);

            DocumentActivation oldActivation;
            DocumentInfo? replacedInfo;
            Func<IDocument, Func<Task>>[] viewReplacers;
            lock (_stateGate)
            {
                oldActivation = _activation;
                _activation = nextActivation;
                _customTitle = stagedTitle;
                _isContentReadOnly = stagedContentRo;
                _persistedFingerprint = readFp;
                _isFileReadOnly = isFileReadOnly;
                _isMountReadOnly = isMountReadOnly;
                _externalStatus = DocumentExternalStatus.InSync;
                _savedVersion = nextActivation.Document.Version.CurrentValue;
                viewReplacers = [.. _views.Values.Where(static v => v.IsCommitted && v.ReplaceOnUi is not null).Select(static v => v.ReplaceOnUi!)];
                _ = TryComputeInfoLocked(out replacedInfo, force: true);
            }

            BindDocumentStreams(nextActivation);
            if (replacedInfo is not null)
                PublishInfoChange(replacedInfo);

            // Hot-swap every open editor view synchronously in the same UI frame before disposing old sessions or document.
            var cleanups = ImmutableArray.CreateBuilder<Func<Task>>(viewReplacers.Length);
            foreach (var replaceOnUi in viewReplacers)
                cleanups.Add(replaceOnUi(nextActivation.Document));

            return (_infoFeed.CurrentValue, cleanups.ToImmutable(), (DocumentActivation?)oldActivation);
        }).ConfigureAwait(false);

        foreach (var disposeOldViewAsync in oldViewCleanups)
            await _ui.InvokeAsync(disposeOldViewAsync).ConfigureAwait(false);

        if (oldActivationToDispose is not null)
            await _ui.InvokeAsync(async () => await oldActivationToDispose.DisposeAsync()).ConfigureAwait(false);

        return info;
    }

    internal async Task EncodeCurrentSnapshotAsync(Stream output, CancellationToken cancellationToken)
    {
        await FlushViewsAsync().ConfigureAwait(false);
        var (capturedContent, targetResource) = await RunSerializedIoAsync(
            _ => _ui.InvokeAsync(() =>
            {
                ResourceUri res;
                lock (_stateGate)
                    res = _resource;
                return (_adapter.ExportContent(_activation.Document), res);
            }),
            cancellationToken).ConfigureAwait(false);

        await _adapter.WriteAsync(_services, capturedContent, targetResource, output, cancellationToken).ConfigureAwait(false);
    }

    internal async Task CheckExternalChangeAsync(CancellationToken cancellationToken)
    {
        if (IsClosed || Info.Resource.Scheme == ResourceScheme.Untitled)
            return;

        await FlushViewsAsync().ConfigureAwait(false);
        await RunSerializedIoAsync(async ct =>
        {
            ResourceUri resource;
            ContentFingerprint persistedFp;
            bool isClosed;
            lock (_stateGate)
            {
                isClosed = _isClosed;
                resource = _resource;
                persistedFp = _persistedFingerprint;
            }

            if (isClosed || resource.Scheme == ResourceScheme.Untitled)
                return false;

            var inspected = await _storage.InspectAsync(resource, persistedFp, ct).ConfigureAwait(false);
            switch (inspected)
            {
                case StorageUnavailable:
                    break;

                case StorageUnchanged(var refreshedFp, var isFileRo):
                {
                    DocumentInfo? next = null;
                    lock (_stateGate)
                    {
                        _persistedFingerprint = refreshedFp;
                        if (_isFileReadOnly != isFileRo || _externalStatus != DocumentExternalStatus.InSync)
                        {
                            _isFileReadOnly = isFileRo;
                            _externalStatus = DocumentExternalStatus.InSync;
                            _ = TryComputeInfoLocked(out next);
                        }
                    }

                    if (next is not null)
                        PublishInfoChange(next);
                    break;
                }

                case StorageDeleted:
                    await HandleExternalDeletionLockedIoAsync().ConfigureAwait(false);
                    break;

                case StorageModified(_, var isFileRo):
                {
                    if (Info.IsDirty)
                    {
                        UpdateExternalStatus(DocumentExternalStatus.ModifiedExternally, isFileRo);
                        break;
                    }

                    try
                    {
                        var (readOutcome, readFp, readRo) = await _storage.ReadStreamAsync(
                            resource,
                            (stream, token) => _adapter.ReadAsync(_services, resource, stream, token),
                            static result => result.Value is UntypedDocumentRead,
                            ct).ConfigureAwait(false);

                        if (readOutcome.Value is UntypedDocumentRead(var reloadedContent))
                        {
                            var isMountRo = _accessPolicy?.IsReadOnly(resource) == true;
                            await ApplyReloadedContentOnUiAsync(reloadedContent, readFp, readRo, isMountRo).ConfigureAwait(false);
                        }
                        else
                        {
                            UpdateExternalStatus(DocumentExternalStatus.ModifiedExternally, isFileRo);
                        }
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                    {
                        await HandleExternalDeletionLockedIoAsync().ConfigureAwait(false);
                    }
                    break;
                }
            }

            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleExternalDeletionLockedIoAsync()
    {
        bool isDirty;
        bool hasViews;
        lock (_stateGate)
        {
            isDirty = _infoFeed.CurrentValue.IsDirty;
            hasViews = _views.Count > 0;
        }

        if (!isDirty)
        {
            if (!hasViews)
                await CloseAndDisposeActivationAsync().ConfigureAwait(false);
            else
                _host.OnCleanSessionDeletedExternally(Id);
            return;
        }

        UpdateExternalStatus(DocumentExternalStatus.DeletedExternally, isFileReadOnly: false);
    }

    private void UpdateExternalStatus(DocumentExternalStatus nextStatus, bool? isFileReadOnly)
    {
        DocumentInfo? next = null;
        lock (_stateGate)
        {
            if (_isClosed)
                return;

            _externalStatus = nextStatus;
            if (isFileReadOnly is { } fileRo)
                _isFileReadOnly = fileRo;
            _ = TryComputeInfoLocked(out next);
        }

        if (next is not null)
            PublishInfoChange(next);
    }

    internal Task UpdateMountPolicyAsync(bool isMountReadOnly, CancellationToken cancellationToken) =>
        RunSerializedIoAsync(ct =>
        {
            DocumentInfo? next = null;
            lock (_stateGate)
            {
                if (_isClosed || _isMountReadOnly == isMountReadOnly)
                    return Task.FromResult(false);

                _isMountReadOnly = isMountReadOnly;
                _ = TryComputeInfoLocked(out next);
            }

            if (next is not null)
                PublishInfoChange(next);

            return Task.FromResult(true);
        }, cancellationToken);

    internal Task<ViewReservationResult> ReserveViewAsync(
        EditorId editorId,
        ScopedLocalizationKey editorName,
        bool supportsConcurrentEditors) =>
        RunSerializedIoAsync(_ =>
        {
            lock (_stateGate)
            {
                if (_isClosed)
                    return Task.FromResult<ViewReservationResult>(new ViewReservationRejected("The document is closed."));

                if (_views.Values.Any(v => v.EditorId == editorId))
                    return Task.FromResult<ViewReservationResult>(new ViewReservationRejected("This editor is already open for the document."));

                if (_views.Count > 0 && (!supportsConcurrentEditors || _views.Values.Any(static v => !v.SupportsConcurrentEditors)))
                    return Task.FromResult<ViewReservationResult>(new ViewReservationRejected("The open editor does not support concurrent views on this document."));

                var leaseId = Guid.NewGuid();
                _views[leaseId] = new ViewSlot(leaseId, editorId, editorName, supportsConcurrentEditors, IsCommitted: false);
                _hasEverHadView = true;
                return Task.FromResult<ViewReservationResult>(new ViewReservationGranted(leaseId));
            }
        });

    internal Task<DocumentInfo> CommitViewAsync(
        Guid leaseId,
        Func<Task>? flushPendingEditsAsync,
        Func<IDocument, Func<Task>>? replaceDocumentOnUi = null) =>
        RunSerializedIoAsync(_ =>
        {
            lock (_stateGate)
            {
                if (_isClosed)
                    throw new IOException("The document is closed.");

                if (!_views.TryGetValue(leaseId, out var slot))
                    throw new InvalidOperationException($"Document view lease '{leaseId}' is no longer valid.");

                _views[leaseId] = slot with
                {
                    IsCommitted = true,
                    Flusher = flushPendingEditsAsync,
                    ReplaceOnUi = replaceDocumentOnUi
                };
                return Task.FromResult(_infoFeed.CurrentValue);
            }
        });

    internal Task ReleaseViewAsync(Guid leaseId) =>
        RunSerializedIoAsync(async _ =>
        {
            bool shouldClose = false;
            lock (_stateGate)
            {
                if (_views.Remove(leaseId) && _views.Count == 0 && _hasEverHadView && !_isClosed)
                    shouldClose = true;
            }

            if (shouldClose)
                await CloseAndDisposeActivationAsync().ConfigureAwait(false);

            return true;
        });

    internal Task<CloseSessionResult> CloseWithoutViewsAsync() =>
        RunSerializedIoAsync<CloseSessionResult>(async _ =>
        {
            lock (_stateGate)
            {
                if (_isClosed)
                    return CloseAlreadyClosed.Instance;

                if (_views.Count > 0)
                    return CloseBlockedByViews.Instance;
            }

            await CloseAndDisposeActivationAsync().ConfigureAwait(false);
            return CloseAllowed.Instance;
        });

    private async Task CloseAndDisposeActivationAsync()
    {
        DocumentActivation? toDispose;
        lock (_stateGate)
        {
            if (_isClosed)
                return;

            _isClosed = true;
            toDispose = _activation;
        }

        _docSubscriptions.Dispose();
        _host.OnSessionClosed(this);
        await _ui.InvokeAsync(async () => await toDispose.DisposeAsync()).ConfigureAwait(false);
    }

    private async Task FlushViewsAsync()
    {
        Func<Task>[] flushers;
        lock (_stateGate)
        {
            if (_isClosed || _views.Count == 0)
                return;

            flushers = [.. _views.Values.Where(static v => v.IsCommitted && v.Flusher is not null).Select(static v => v.Flusher!)];
        }

        foreach (var flusher in flushers)
            await _ui.InvokeAsync(flusher).ConfigureAwait(false);
    }

    internal async Task DisposeSessionAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await _ioGate.WaitAsync().ConfigureAwait(false);
        try
        {
            DocumentActivation? toDispose = null;
            lock (_stateGate)
            {
                _views.Clear();
                if (!_isClosed)
                {
                    _isClosed = true;
                    toDispose = _activation;
                }
            }

            _docSubscriptions.Dispose();
            if (toDispose is not null)
                await _ui.InvokeAsync(async () => await toDispose.DisposeAsync()).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
            _ioGate.Dispose();
        }

        _infoFeed.Dispose();
    }

    private sealed class StagingHostCallbacks(
        Action<LocalizedText?> onTitle,
        Action<bool> onReadOnly) : IDocumentHostCallbacks
    {
        private IDocumentHostCallbacks? _target;

        public void ForwardTo(IDocumentHostCallbacks target) => _target = target;

        public void SetTitle(LocalizedText? customTitle)
        {
            if (_target is not null)
                _target.SetTitle(customTitle);
            else
                onTitle(customTitle);
        }

        public void SetContentReadOnly(bool isReadOnly)
        {
            if (_target is not null)
                _target.SetContentReadOnly(isReadOnly);
            else
                onReadOnly(isReadOnly);
        }
    }
}
