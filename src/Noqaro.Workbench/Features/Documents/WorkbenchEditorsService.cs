using Noqaro.Extensibility;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Runtime;
using R3;

namespace Noqaro.Workbench.Editors;

internal sealed class WorkbenchEditorsService : IEditors, IDisposable
{
    private readonly WorkbenchTabHost _tabHost;
    private readonly DocumentCloseCoordinator _closeCoordinator;
    private readonly OpenResourceWorkflow _openWorkflow;
    private readonly ContributionRegistry _contributions;
    private readonly ReadOnlyReactiveProperty<ActiveEditor> _active;

    public WorkbenchEditorsService(
        WorkbenchTabHost tabHost,
        DocumentCloseCoordinator closeCoordinator,
        OpenResourceWorkflow openWorkflow,
        ContributionRegistry contributions)
    {
        _tabHost = tabHost;
        _closeCoordinator = closeCoordinator;
        _openWorkflow = openWorkflow;
        _contributions = contributions;
        _active = CreateActiveFeed(tabHost, HostContract.WorkbenchOwner);
    }

    public ReadOnlyReactiveProperty<ActiveEditor> Active => _active;

    public IEditors CreateScoped(ExtensionId callerId) => new ScopedEditors(this, callerId);

    private static ReadOnlyReactiveProperty<ActiveEditor> CreateActiveFeed(WorkbenchTabHost tabHost, ExtensionId callerId) =>
        Observable.Merge(tabHost.ActiveDocumentTab.AsObservable(), tabHost.ActiveDocumentInstanceUpdates)
            .Select(tab => ProjectActiveEditor(tab, callerId))
            .ToReadOnlyReactiveProperty(ProjectActiveEditor(tabHost.ActiveDocumentTab.CurrentValue, callerId));

    private static ActiveEditor ProjectActiveEditor(DocumentTab? tab, ExtensionId callerId)
    {
        if (tab is null)
            return NoActiveEditor.Instance;

        if (tab.EditorId.Owner == callerId && tab.ModelId.Owner == callerId)
            return new LocalActiveEditor(tab.DocumentId, tab.EditorId, tab.Document, tab.EditorSession);

        return new ExternalActiveEditor(tab.DocumentId, tab.EditorId);
    }

    public Task<EditorShowResult> ShowAsync(DocumentId documentId, EditorId editorId) =>
        _tabHost.ShowAsync(documentId, editorId);

    public Task<EditorShowResult> ShowAsync<TSession>(DocumentId documentId)
        where TSession : class, IEditorSession
    {
        if (!_contributions.Current.TryGetEditorBySession(typeof(TSession), out var item))
            return Task.FromResult<EditorShowResult>(new EditorShowRejected($"Editor session '{typeof(TSession).Name}' is not registered."));

        return ShowAsync(documentId, item.Descriptor.EditorId);
    }

    public Task<ResourceOpenResult> OpenAsync(
        ResourceUri resource,
        bool chooseEditor = false,
        CancellationToken cancellationToken = default) =>
        _openWorkflow.OpenAsync(this, resource, chooseEditor, cancellationToken);

    public Task<bool> CloseAsync(DocumentId documentId, EditorId? editorId = null) =>
        _closeCoordinator.CloseAsync(documentId, editorId);

    public Task<bool> CloseAllAsync() =>
        _closeCoordinator.CloseAllDocumentsAsync();

    public void Dispose() => _active.Dispose();

    private sealed class ScopedEditors(WorkbenchEditorsService inner, ExtensionId callerId) : IEditors, IDisposable
    {
        private readonly ReadOnlyReactiveProperty<ActiveEditor> _active = CreateActiveFeed(inner._tabHost, callerId);

        public ReadOnlyReactiveProperty<ActiveEditor> Active => _active;

        public Task<EditorShowResult> ShowAsync(DocumentId documentId, EditorId editorId) =>
            inner.ShowAsync(documentId, editorId);

        public Task<EditorShowResult> ShowAsync<TSession>(DocumentId documentId)
            where TSession : class, IEditorSession =>
            inner.ShowAsync<TSession>(documentId);

        public Task<ResourceOpenResult> OpenAsync(
            ResourceUri resource,
            bool chooseEditor = false,
            CancellationToken cancellationToken = default) =>
            inner.OpenAsync(resource, chooseEditor, cancellationToken);

        public Task<bool> CloseAsync(DocumentId documentId, EditorId? editorId = null) =>
            inner.CloseAsync(documentId, editorId);

        public Task<bool> CloseAllAsync() =>
            inner.CloseAllAsync();

        public void Dispose() => _active.Dispose();
    }
}

internal sealed class WorkbenchViewTabsService : IViewTabs, IDisposable
{
    private static readonly ReadOnlyReactiveProperty<bool> NeverOpen = new ReactiveProperty<bool>(false);

    private readonly WorkbenchTabHost _tabHost;
    private readonly DocumentCloseCoordinator _closeCoordinator;
    private readonly ContributionRegistry _contributions;
    private readonly ReadOnlyReactiveProperty<ActiveViewTab> _active;
    private readonly Lock _observersGate = new();
    private readonly Dictionary<(ViewTabId Id, string InstanceKey), ReadOnlyReactiveProperty<bool>> _openObservers = [];

    public WorkbenchViewTabsService(
        WorkbenchTabHost tabHost,
        DocumentCloseCoordinator closeCoordinator,
        ContributionRegistry contributions)
    {
        _tabHost = tabHost;
        _closeCoordinator = closeCoordinator;
        _contributions = contributions;
        _active = CreateActiveFeed(tabHost, HostContract.WorkbenchOwner);
    }

    public ReadOnlyReactiveProperty<ActiveViewTab> Active => _active;

    public IViewTabs CreateScoped(ExtensionId callerId) => new ScopedViewTabs(this, callerId);

    private static ReadOnlyReactiveProperty<ActiveViewTab> CreateActiveFeed(WorkbenchTabHost tabHost, ExtensionId callerId) =>
        tabHost.ActiveViewTab
            .Select(tab => ProjectActiveViewTab(tab, callerId))
            .ToReadOnlyReactiveProperty(ProjectActiveViewTab(tabHost.ActiveViewTab.CurrentValue, callerId));

    private static ActiveViewTab ProjectActiveViewTab(ViewTabItem? tab, ExtensionId callerId)
    {
        if (tab is null)
            return NoActiveViewTab.Instance;

        if (tab.Id.Owner == callerId && tab.ViewModel is IViewTab viewTab)
            return new LocalActiveViewTab(tab.Id, tab.InstanceKey, viewTab);

        return new ExternalActiveViewTab(tab.Id);
    }

    public Task<bool> OpenAsync(ViewTabId id, string instanceKey = "") =>
        _tabHost.ShowViewTabAsync(id, instanceKey);

    public Task<bool> OpenAsync<TViewModel>(string instanceKey = "")
        where TViewModel : class, IViewTab =>
        _contributions.Current.TryGetViewTabByViewModel(typeof(TViewModel), out var item)
            ? OpenAsync(item.Entry.Id, instanceKey)
            : Task.FromResult(false);

    public Task<bool> CloseAsync(ViewTabId id, string instanceKey = "") =>
        _closeCoordinator.CloseViewTabAsync(id, instanceKey);

    public Task<bool> CloseAsync<TViewModel>(string instanceKey = "")
        where TViewModel : class, IViewTab =>
        _contributions.Current.TryGetViewTabByViewModel(typeof(TViewModel), out var item)
            ? CloseAsync(item.Entry.Id, instanceKey)
            : Task.FromResult(false);

    public ReadOnlyReactiveProperty<bool> ObserveOpen(ViewTabId id, string instanceKey = "")
    {
        ArgumentNullException.ThrowIfNull(instanceKey);
        var key = (id, instanceKey);
        lock (_observersGate)
        {
            if (!_openObservers.TryGetValue(key, out var observer))
            {
                observer = _tabHost.OpenViewTabs
                    .Select(set => set.Contains(key))
                    .ToReadOnlyReactiveProperty(_tabHost.OpenViewTabs.CurrentValue.Contains(key));
                _openObservers[key] = observer;
            }

            return observer;
        }
    }

    public ReadOnlyReactiveProperty<bool> ObserveOpen<TViewModel>(string instanceKey = "")
        where TViewModel : class, IViewTab
    {
        ArgumentNullException.ThrowIfNull(instanceKey);
        return _contributions.Current.TryGetViewTabByViewModel(typeof(TViewModel), out var item)
            ? ObserveOpen(item.Entry.Id, instanceKey)
            : NeverOpen;
    }

    public void Dispose()
    {
        _active.Dispose();
        lock (_observersGate)
        {
            foreach (var observer in _openObservers.Values)
                observer.Dispose();
            _openObservers.Clear();
        }
    }

    private sealed class ScopedViewTabs(WorkbenchViewTabsService inner, ExtensionId callerId) : IViewTabs, IDisposable
    {
        private readonly ReadOnlyReactiveProperty<ActiveViewTab> _active = CreateActiveFeed(inner._tabHost, callerId);

        public ReadOnlyReactiveProperty<ActiveViewTab> Active => _active;

        public Task<bool> OpenAsync(ViewTabId id, string instanceKey = "") =>
            inner.OpenAsync(id, instanceKey);

        public Task<bool> OpenAsync<TViewModel>(string instanceKey = "")
            where TViewModel : class, IViewTab =>
            inner.OpenAsync<TViewModel>(instanceKey);

        public Task<bool> CloseAsync(ViewTabId id, string instanceKey = "") =>
            inner.CloseAsync(id, instanceKey);

        public Task<bool> CloseAsync<TViewModel>(string instanceKey = "")
            where TViewModel : class, IViewTab =>
            inner.CloseAsync<TViewModel>(instanceKey);

        public ReadOnlyReactiveProperty<bool> ObserveOpen(ViewTabId id, string instanceKey = "") =>
            inner.ObserveOpen(id, instanceKey);

        public ReadOnlyReactiveProperty<bool> ObserveOpen<TViewModel>(string instanceKey = "")
            where TViewModel : class, IViewTab =>
            inner.ObserveOpen<TViewModel>(instanceKey);

        public void Dispose() => _active.Dispose();
    }
}
