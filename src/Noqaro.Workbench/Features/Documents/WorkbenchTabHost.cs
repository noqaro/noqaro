using System.Collections.Immutable;
using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Workspace;
using R3;

namespace Noqaro.Workbench.Editors;

internal sealed class WorkbenchTabHost : IDisposable
{
    private readonly WorkspaceAccessPolicy _workspacePolicy;
    private readonly EditorViewFactory _views;
    private readonly EditorResolver _resolver;
    private readonly ContributionRegistry _contributions;
    private readonly IUiDispatcher _ui;
    private readonly ILocalization _localization;
    private readonly DocumentSaveWorkflow? _saveWorkflow;
    private readonly IWorkbenchPrompts? _prompts;
    private readonly ILogger<WorkbenchTabHost>? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<WorkbenchTab> _mruOrder = [];
    private readonly ReactiveProperty<WorkbenchTab?> _activeTab = new(null);
    private readonly ReactiveProperty<DocumentTab?> _activeDocumentTab = new(null);
    private readonly Subject<DocumentTab?> _activeDocumentInstanceUpdates = new();
    private readonly ReactiveProperty<ViewTabItem?> _activeViewTab = new(null);
    private readonly ReactiveProperty<ImmutableHashSet<(ViewTabId Id, string InstanceKey)>> _openViewTabs =
        new(ImmutableHashSet<(ViewTabId, string)>.Empty);
    private readonly ReactiveProperty<EditorContextFlags> _context = new(default);
    private readonly Subject<Unit> _tabLayoutChanged = new();
    private readonly IDisposable _cleanDeletionSubscription;
    private int _selectionMutationDepth;
    private bool _closed;
    private int _disposed;

    public WorkbenchTabHost(
        WorkspaceAccessPolicy workspacePolicy,
        DocumentRegistry documentRegistry,
        EditorViewFactory views,
        EditorResolver resolver,
        ContributionRegistry contributions,
        IUiDispatcher ui,
        ILocalization localization,
        ILogger<WorkbenchTabHost>? logger = null,
        DocumentSaveWorkflow? saveWorkflow = null,
        IWorkbenchPrompts? prompts = null)
    {
        _workspacePolicy = workspacePolicy;
        _views = views;
        _resolver = resolver;
        _contributions = contributions;
        _ui = ui;
        _localization = localization;
        _logger = logger;
        _saveWorkflow = saveWorkflow;
        _prompts = prompts;
        _cleanDeletionSubscription = documentRegistry.CleanDocumentDeletedExternally.Subscribe(OnCleanDocumentDeletedExternally);
    }

    public ObservableCollection<WorkbenchTab> Tabs { get; } = [];
    public ObservableCollection<WorkbenchTab> MountedTabs { get; } = [];
    public ObservableCollection<DocumentTab> DocumentTabs { get; } = [];
    public ReadOnlyReactiveProperty<WorkbenchTab?> ActiveTab => _activeTab;
    public ReadOnlyReactiveProperty<DocumentTab?> ActiveDocumentTab => _activeDocumentTab;
    internal Observable<DocumentTab?> ActiveDocumentInstanceUpdates => _activeDocumentInstanceUpdates;
    public ReadOnlyReactiveProperty<ViewTabItem?> ActiveViewTab => _activeViewTab;
    public ReadOnlyReactiveProperty<ImmutableHashSet<(ViewTabId Id, string InstanceKey)>> OpenViewTabs => _openViewTabs;
    public ReadOnlyReactiveProperty<EditorContextFlags> Context => _context;
    public Observable<Unit> TabLayoutChanged => _tabLayoutChanged;
    public WorkbenchTab? SelectedTab => _activeTab.CurrentValue;
    public DocumentTab? SelectedDocumentTab => _activeDocumentTab.CurrentValue;
    public ViewTabItem? SelectedViewTab => _activeViewTab.CurrentValue;
    internal bool IsMutatingSelection => _selectionMutationDepth > 0;

    public IReadOnlyList<WorkbenchTab> GetMruTabs() => [.. _mruOrder];

    public void SelectTab(WorkbenchTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (!_ui.CheckAccess())
        {
            _ui.Post(() => SelectTab(tab));
            return;
        }

        if (_closed || !Tabs.Contains(tab))
            return;

        PromoteInMru(tab);
        if (ReferenceEquals(_activeTab.CurrentValue, tab) && tab.IsSelected)
            return;

        using (BeginSelectionMutation())
            ApplySelectedTabCore(tab);

        _tabLayoutChanged.OnNext(Unit.Default);
    }

    public void MoveTab(int oldIndex, int newIndex)
    {
        if (!_ui.CheckAccess())
        {
            _ui.Post(() => MoveTab(oldIndex, newIndex));
            return;
        }

        if (_closed ||
            oldIndex < 0 || oldIndex >= Tabs.Count ||
            newIndex < 0 || newIndex >= Tabs.Count ||
            oldIndex == newIndex)
        {
            return;
        }

        using (BeginSelectionMutation())
            Tabs.Move(oldIndex, newIndex);

        _tabLayoutChanged.OnNext(Unit.Default);
    }

    internal async Task<TResult> RunExclusiveAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _ui.InvokeAsync(() => operation(cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal Task RunExclusiveAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(async ct =>
        {
            await operation(ct);
            return true;
        }, cancellationToken);

    public Task<EditorShowResult> ShowAsync(
        DocumentId documentId,
        EditorId editorId,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync<EditorShowResult>(async ct =>
        {
            if (_closed)
                return new EditorShowRejected("The editor workbench is closed.");

            var existing = DocumentTabs.FirstOrDefault(tab => tab.DocumentId == documentId && tab.EditorId == editorId);
            if (existing is not null)
            {
                SelectTab(existing);
                return new EditorShown(existing.DocumentId, existing.EditorId);
            }

            DocumentTab? createdTab = null;
            var createResult = await _views.TryCreateViewAsync(
                documentId,
                editorId,
                (id, lease) => new WorkbenchEditorContext(
                    id,
                    lease,
                    activate: () =>
                    {
                        if (createdTab is not null)
                            SelectTab(createdTab);
                    },
                    closeAsync: () => RequestCloseTabAsync(() => createdTab)),
                ct);
            if (createResult is EditorShowRejected rejected)
                return rejected;

            var view = ((EditorViewCreated)createResult.Value!).View;
            var icon = _resolver.ResolveOpenDocumentIcon(view.EditorId, view.InitialInfo.Resource);
            createdTab = new DocumentTab(
                view,
                _workspacePolicy,
                _ui,
                _localization,
                icon,
                OnTabMetadataChanged,
                OnTabInstanceReplaced);
            AddAndSelectTabCore(createdTab);
            return new EditorShown(createdTab.DocumentId, createdTab.EditorId);
        }, cancellationToken);

    public Task<bool> ShowViewTabAsync(
        ViewTabId id,
        string instanceKey = "",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instanceKey);
        return RunExclusiveAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            if (_closed)
                return Task.FromResult(false);

            var existing = Tabs.OfType<ViewTabItem>().FirstOrDefault(tab =>
                tab.Id == id &&
                string.Equals(tab.InstanceKey, instanceKey, StringComparison.Ordinal));
            if (existing is not null)
            {
                SelectTab(existing);
                return Task.FromResult(true);
            }

            if (!_contributions.Current.TryGetViewTab(id, out var item))
                return Task.FromResult(false);

            ViewTabItem? createdTab = null;
            ViewTabHeader? initialCustomHeader = null;
            var defaultIcon = ResourceIcons.ForViewTab(item.Entry.Icon);
            var context = new WorkbenchViewTabContext(
                id,
                instanceKey,
                defaultHeader: () => new ViewTabHeader(_localization[item.Entry.Title], defaultIcon),
                setHeader: header =>
                {
                    if (createdTab is not null)
                        createdTab.ApplyHeader(header);
                    else
                        initialCustomHeader = header;
                },
                resetHeader: () =>
                {
                    if (createdTab is not null)
                        createdTab.ResetHeader();
                    else
                        initialCustomHeader = null;
                },
                activate: () =>
                {
                    if (createdTab is not null)
                        SelectTab(createdTab);
                },
                closeAsync: () => RequestCloseTabAsync(() => createdTab));

            ViewActivation activation;
            try
            {
                activation = _contributions.Activate(item.ViewFactory, context);
            }
            catch
            {
                context.Dispose();
                throw;
            }

            createdTab = new ViewTabItem(
                id,
                instanceKey,
                item.Entry.Title,
                activation,
                context,
                _ui,
                _localization,
                item.Entry.Icon,
                initialCustomHeader,
                _logger);
            AddAndSelectTabCore(createdTab);
            return Task.FromResult(true);
        }, cancellationToken);
    }

    internal Task<bool> CloseTabsAsync(Func<WorkbenchTab, bool> predicate, CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(async ct =>
        {
            var targets = Tabs.Where(predicate).ToArray();
            if (targets.Length == 0)
                return true;

            if (!await ConfirmTargetsCanCloseOnUiAsync(targets, ct))
                return false;

            foreach (var tab in targets)
                await RemoveTabAsync(tab);

            return true;
        }, cancellationToken);

    internal async Task<bool> ConfirmTargetsCanCloseOnUiAsync(
        WorkbenchTab[] targets,
        CancellationToken cancellationToken)
    {
        if (targets.Length == 0)
            return true;

        foreach (var tab in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await tab.CanCloseAsync())
                return false;
        }

        var targetedDocTabs = targets.OfType<DocumentTab>().ToArray();
        if (targetedDocTabs.Length == 0)
            return true;

        var remainingDocuments = DocumentTabs.Except(targetedDocTabs).Select(static tab => tab.DocumentId).ToHashSet();
        foreach (var document in targetedDocTabs.DistinctBy(static tab => tab.DocumentId))
        {
            if (!remainingDocuments.Contains(document.DocumentId) &&
                !await ConfirmCloseDocumentOnUiAsync(document, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    private async Task<bool> ConfirmCloseDocumentOnUiAsync(DocumentTab tab, CancellationToken cancellationToken)
    {
        var info = await tab.GetInfoAsync();
        if (!info.IsDirty || _prompts is null)
            return true;

        var choice = await _prompts.ConfirmUnsavedCloseAsync(info.Title);
        cancellationToken.ThrowIfCancellationRequested();

        return choice switch
        {
            UnsavedCloseChoice.Discard => true,
            UnsavedCloseChoice.Save when _saveWorkflow is not null =>
                await _saveWorkflow.SaveTabAsync(tab, SaveConflictPolicy.Reject, cancellationToken),
            _ => false
        };
    }

    private Task<bool> RequestCloseTabAsync(Func<WorkbenchTab?> getTab)
    {
        var tab = getTab();
        return tab is null
            ? Task.FromResult(true)
            : CloseTabsAsync(candidate => ReferenceEquals(candidate, tab));
    }

    internal void MarkClosed() => _closed = true;

    internal async Task RemoveTabAsync(WorkbenchTab tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index >= 0)
        {
            _mruOrder.Remove(tab);
            var wasSelected = ReferenceEquals(_activeTab.CurrentValue, tab);

            using (BeginSelectionMutation())
            {
                tab.IsSelected = false;
                Tabs.RemoveAt(index);
                MountedTabs.Remove(tab);

                if (tab is DocumentTab docTab)
                    DocumentTabs.Remove(docTab);
                else if (tab is ViewTabItem viewTab)
                    _openViewTabs.Value = _openViewTabs.Value.Remove((viewTab.Id, viewTab.InstanceKey));

                if (wasSelected)
                {
                    var nextSelected = Tabs.Count == 0
                        ? null
                        : _mruOrder.FirstOrDefault(Tabs.Contains) ?? Tabs[Math.Min(index, Tabs.Count - 1)];
                    if (nextSelected is not null)
                        PromoteInMru(nextSelected);

                    ApplySelectedTabCore(nextSelected);
                }
            }

            _tabLayoutChanged.OnNext(Unit.Default);
        }

        await tab.CloseAsync();
    }

    private void AddAndSelectTabCore(WorkbenchTab tab)
    {
        PromoteInMru(tab);
        using (BeginSelectionMutation())
        {
            if (_activeTab.CurrentValue is { } previous)
                previous.IsSelected = false;

            tab.IsSelected = true;
            Tabs.Add(tab);
            MountedTabs.Add(tab);

            if (tab is DocumentTab docTab)
                DocumentTabs.Add(docTab);
            else if (tab is ViewTabItem viewTab)
                _openViewTabs.Value = _openViewTabs.Value.Add((viewTab.Id, viewTab.InstanceKey));

            UpdateActiveProjections(tab);
        }

        _tabLayoutChanged.OnNext(Unit.Default);
    }

    private void ApplySelectedTabCore(WorkbenchTab? selected)
    {
        foreach (var candidate in Tabs)
            candidate.IsSelected = ReferenceEquals(candidate, selected);

        UpdateActiveProjections(selected);
    }

    private void UpdateActiveProjections(WorkbenchTab? selected)
    {
        _activeTab.Value = selected;
        _activeDocumentTab.Value = selected as DocumentTab;
        _activeViewTab.Value = selected as ViewTabItem;
        _context.Value = selected?.DeriveContextFlags() ?? default;
    }

    private void PromoteInMru(WorkbenchTab tab)
    {
        _mruOrder.Remove(tab);
        _mruOrder.Insert(0, tab);
    }

    private void OnTabMetadataChanged(DocumentTab tab, bool resourceChanged)
    {
        if (!_ui.CheckAccess())
        {
            _ui.Post(() => OnTabMetadataChanged(tab, resourceChanged));
            return;
        }

        if (ReferenceEquals(_activeTab.CurrentValue, tab))
            _context.Value = tab.DeriveContextFlags();

        if (resourceChanged && Tabs.Contains(tab))
            _tabLayoutChanged.OnNext(Unit.Default);
    }

    private void OnTabInstanceReplaced(DocumentTab tab)
    {
        if (!_ui.CheckAccess())
        {
            _ui.Post(() => OnTabInstanceReplaced(tab));
            return;
        }

        if (ReferenceEquals(_activeDocumentTab.CurrentValue, tab))
        {
            _context.Value = tab.DeriveContextFlags();
            _activeDocumentInstanceUpdates.OnNext(tab);
        }
    }

    private IDisposable BeginSelectionMutation()
    {
        _selectionMutationDepth++;
        return Disposable.Create(() => _selectionMutationDepth--);
    }

    private void OnCleanDocumentDeletedExternally(DocumentId documentId)
    {
        if (_closed || Volatile.Read(ref _disposed) != 0)
            return;

        RunExclusiveAsync(async _ =>
        {
            if (_closed)
                return;

            var matching = DocumentTabs.Where(t => t.DocumentId == documentId).ToArray();
            if (matching.Length == 0)
                return;

            var latestInfo = await matching[0].GetInfoAsync();
            if (latestInfo.IsDirty)
                return;

            foreach (var tab in matching)
                await RemoveTabAsync(tab);
        }).ObserveBackground();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _cleanDeletionSubscription.Dispose();
        _tabLayoutChanged.Dispose();
        _context.Dispose();
        _openViewTabs.Dispose();
        _activeViewTab.Dispose();
        _activeDocumentInstanceUpdates.Dispose();
        _activeDocumentTab.Dispose();
        _activeTab.Dispose();
        _gate.Dispose();
    }
}
