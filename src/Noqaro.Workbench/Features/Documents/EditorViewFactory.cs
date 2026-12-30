using Avalonia.Controls;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench.Editors;

internal sealed class WorkbenchEditorContext(
    EditorId id,
    DocumentViewLease lease,
    Action activate,
    Func<Task<bool>> closeAsync) : IEditorContext, IDisposable
{
    private readonly ReactiveProperty<bool> _isActive = new(false);
    private readonly CancellationTokenSource _closedCts = new();
    private int _disposed;

    public EditorId Id { get; } = id;
    public ReadOnlyReactiveProperty<bool> IsActive => _isActive;
    public ReadOnlyReactiveProperty<DocumentInfo> Document => lease.InfoFeed;
    public CancellationToken Closed => _closedCts.Token;

    internal CancellationTokenSource ClosedCts => _closedCts;

    public Task<DocumentSaveResult> SaveAsync(
        SaveConflictPolicy conflictPolicy = SaveConflictPolicy.Reject,
        CancellationToken cancellationToken = default) =>
        lease.SaveAsync(conflictPolicy, cancellationToken);

    public Task<DocumentSaveResult> SaveAsAsync(
        ResourceUri destination,
        SaveAsMode mode = SaveAsMode.CreateNew,
        CancellationToken cancellationToken = default) =>
        lease.SaveAsAsync(destination, mode, cancellationToken);

    public Task<DocumentReloadResult> ReloadAsync(CancellationToken cancellationToken = default) =>
        lease.ReloadAsync(cancellationToken);

    public void Activate() => activate();
    public Task<bool> CloseAsync() => closeAsync();

    internal void SetActive(bool isActive)
    {
        if (Volatile.Read(ref _disposed) == 0)
            _isActive.Value = isActive;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _closedCts.Cancel();
        _closedCts.Dispose();
        _isActive.Dispose();
    }
}

internal sealed class EditorViewFactory(
    DocumentRegistry documentRegistry,
    ContributionRegistry contributions,
    IUiDispatcher ui,
    ILogger<EditorViewFactory>? logger = null)
{
    public async Task<EditorViewCreateResult> TryCreateViewAsync(
        DocumentId documentId,
        EditorId editorId,
        Func<EditorId, DocumentViewLease, WorkbenchEditorContext> createContext,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!contributions.Current.TryGetEditor(editorId, out var item) ||
            item.SessionFactory is null ||
            item.ServiceProviderSelector is null)
        {
            return new EditorShowRejected($"Editor '{editorId}' is not registered.");
        }

        var descriptor = item.Descriptor;
        var leaseResult = await documentRegistry.TryReserveViewAsync(
            documentId,
            descriptor.EditorId,
            descriptor.EditorName,
            descriptor.ModelId,
            descriptor.SupportsConcurrentEditors);

        if (leaseResult.Value is ViewLeaseRejected(var reason))
            return new EditorShowRejected(reason);

        var (lease, initialDocument) = (ViewLeaseGranted)leaseResult.Value!;

        WorkbenchEditorContext? currentContext = null;
        ViewLifecycleSlot? currentSlot = null;
        IEditorSession? currentSession = null;
        IDocument currentDocument = initialDocument;
        var viewChanged = new Subject<Control>();
        var instanceChanged = new Subject<(IDocument Document, IEditorSession Session)>();
        var disposed = 0;

        try
        {
            var extProvider = contributions.Activate(item.ServiceProviderSelector);
            currentContext = createContext(editorId, lease);
            var activation = item.SessionFactory(extProvider, initialDocument, currentContext);
            currentSession = (IEditorSession)activation.ViewModel;

            var info = await lease.CommitAsync(
                flushPendingEditsAsync: () =>
                    currentSession is IFlushEdits flushable
                        ? flushable.FlushPendingEditsAsync()
                        : Task.CompletedTask,
                replaceDocumentOnUi: nextDoc =>
                {
                    if (Volatile.Read(ref disposed) != 0)
                        return static () => Task.CompletedTask;

                    var wasActive = currentContext?.IsActive.CurrentValue ?? false;
                    var oldContext = currentContext;
                    var oldSlot = currentSlot;

                    var nextContext = createContext(editorId, lease);
                    nextContext.SetActive(wasActive);
                    var nextActivation = item.SessionFactory(extProvider, nextDoc, nextContext);
                    var nextSession = (IEditorSession)nextActivation.ViewModel;
                    var nextSlot = new ViewLifecycleSlot(
                        nextActivation,
                        ownedCts: null,
                        closedToken: nextContext.Closed,
                        ui: ui,
                        onViewChanged: nextControl => viewChanged.OnNext(nextControl),
                        slotId: $"{editorId.Value}:{documentId}",
                        logger: logger);

                    currentDocument = nextDoc;
                    currentSession = nextSession;
                    currentContext = nextContext;
                    currentSlot = nextSlot;

                    viewChanged.OnNext(nextSlot.CurrentView);
                    instanceChanged.OnNext((nextDoc, nextSession));

                    return () => DisposeSlotPairAsync(oldContext, oldSlot);
                });

            currentSlot = new ViewLifecycleSlot(
                activation,
                ownedCts: null,
                closedToken: currentContext.Closed,
                ui: ui,
                onViewChanged: nextControl => viewChanged.OnNext(nextControl),
                slotId: $"{editorId.Value}:{documentId}",
                logger: logger);

            var view = new EditorView(
                currentSlot.CurrentView,
                viewChanged,
                instanceChanged,
                () => currentDocument,
                () => currentSession!,
                isActive => currentContext?.SetActive(isActive),
                editorId,
                descriptor.EditorName,
                info,
                lease,
                () => currentSlot?.CanCloseAsync() ?? Task.FromResult(true),
                async () =>
                {
                    if (Interlocked.Exchange(ref disposed, 1) != 0)
                        return;

                    try
                    {
                        await DisposeSlotPairAsync(currentContext, currentSlot);
                    }
                    finally
                    {
                        viewChanged.OnCompleted();
                        viewChanged.Dispose();
                        instanceChanged.OnCompleted();
                        instanceChanged.Dispose();
                    }
                });

            return new EditorViewCreated(view);
        }
        catch
        {
            Volatile.Write(ref disposed, 1);
            try
            {
                await DisposeSlotPairAsync(currentContext, currentSlot);
            }
            finally
            {
                viewChanged.Dispose();
                instanceChanged.Dispose();
                await lease.DisposeAsync();
            }
            throw;
        }
    }

    private static async Task DisposeSlotPairAsync(WorkbenchEditorContext? context, ViewLifecycleSlot? slot)
    {
        try
        {
            context?.ClosedCts.Cancel();
            if (slot is not null)
                await slot.DisposeAsync();
        }
        finally
        {
            context?.Dispose();
        }
    }
}

internal sealed record EditorViewCreated(EditorView View);

internal union EditorViewCreateResult(EditorViewCreated, EditorShowRejected);

internal sealed record EditorView(
    Control InitialControl,
    Observable<Control> ControlChanges,
    Observable<(IDocument Document, IEditorSession Session)> InstanceChanges,
    Func<IDocument> GetDocument,
    Func<IEditorSession> GetSession,
    Action<bool> SetActive,
    EditorId EditorId,
    ScopedLocalizationKey EditorNameKey,
    DocumentInfo InitialInfo,
    DocumentViewLease DocumentLease,
    Func<Task<bool>> CanCloseAsync,
    Func<Task> DisposeViewAsync);
