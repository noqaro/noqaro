using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Shell.Chrome;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;
using R3;
using Zio;

namespace Noqaro.Workbench.Features.Workspace;

internal sealed partial class FileExplorerViewModel : ViewModelBase, IToolWindow, IDisposable
{
    internal const string TabWorkspaceId = "workspace";
    internal const string TabOpenFilesId = "open-files";

    private readonly WorkspaceService _workspace;
    private readonly WorkspaceMountDialogService _mountDialogs;
    private readonly IEditors _editors;
    private readonly IViewTabs _viewTabs;
    private readonly WorkbenchTabHost _editorTabs;
    private readonly WorkspaceTreeStore _treeStore;
    private readonly WorkspaceFileOperations _fileOperations;
    private readonly ReactiveProperty<bool> _hasWorkspaceState = new(false);
    private readonly ReactiveProperty<bool> _searchToggleState = new(false);
    private readonly ReactiveProperty<bool> _alwaysSelectOpenedState = new(false);
    private readonly Subject<Unit> _focusSearchRequested = new();
    private readonly IDisposable _treeStateSubscription;
    private readonly IDisposable _activeTabSubscription;
    private readonly IDisposable? _selectionRegistration;
    private readonly WorkspaceSelectionTracker? _selectionTracker;
    private bool _isOpenFilesTab;
    private bool _isSearchOpen;

    public ToolWindowChrome Chrome { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenWithSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedCommand))]
    public partial ExplorerNodeViewModel? SelectedNode { get; set; }

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    public FileExplorerViewModel(
        WorkspaceService workspace,
        WorkspaceMountDialogService mountDialogs,
        WorkspaceFileService fileService,
        IEditors editors,
        IViewTabs viewTabs,
        WorkbenchTabHost editorTabs,
        EditorResolver editorResolver,
        EditorAssociations associations,
        ContributionRegistry contributions,
        VfsResourceWatcher watcher,
        IWorkbenchPrompts prompts,
        ILocalization localization,
        IUiDispatcher ui,
        ILogger<FileExplorerViewModel> logger,
        WorkspaceSelectionTracker? selectionTracker = null,
        IToolWindowContext? context = null)
    {
        Chrome = context?.Chrome ?? new ToolWindowChrome();
        _workspace = workspace;
        _mountDialogs = mountDialogs;
        _editors = editors;
        _viewTabs = viewTabs;
        _editorTabs = editorTabs;
        _selectionTracker = selectionTracker;
        _treeStore = new WorkspaceTreeStore(
            workspace,
            fileService,
            editorResolver,
            associations,
            contributions,
            watcher,
            localization,
            ui,
            logger);
        _fileOperations = new WorkspaceFileOperations(_treeStore, fileService, editors, prompts, localization);
        _hasWorkspaceState.Value = _treeStore.HasWorkspace;

        ConfigureChrome();

        _treeStateSubscription = _treeStore.StateChanges.Subscribe(_ => OnTreeStateChanged());
        _editorTabs.DocumentTabs.CollectionChanged += OnOpenDocumentsChanged;
        _activeTabSubscription = _editorTabs.ActiveDocumentTab.Subscribe(tab =>
        {
            OnPropertyChanged(nameof(SelectedOpenDocument));
            LocateActiveFileCommand.NotifyCanExecuteChanged();
            if (_alwaysSelectOpenedState.Value && tab is not null)
                LocateActiveFileAsync().ObserveBackground();
        });
        _selectionRegistration = _selectionTracker?.RegisterExplorer(LocateWorkspacePathAsync);
    }

    public Observable<Unit> FocusSearchRequested => _focusSearchRequested;

    public ObservableCollection<ExplorerNodeViewModel> Roots => _treeStore.Roots;
    public ObservableCollection<DocumentTab> OpenDocuments => _editorTabs.DocumentTabs;
    public DocumentTab? SelectedOpenDocument => _editorTabs.SelectedDocumentTab;
    public bool HasOpenDocuments => _editorTabs.DocumentTabs.Count > 0;
    public bool HasWorkspace => _treeStore.HasWorkspace;
    public bool HasDegradedMounts => _treeStore.HasDegradedMounts;
    public string DegradedMountsMessage => _treeStore.DegradedMountsMessage;

    public bool IsWorkspaceTab => !_isOpenFilesTab;
    public bool IsOpenFilesTab => _isOpenFilesTab;
    public bool IsSearchOpen => _isSearchOpen && IsWorkspaceTab && HasWorkspace;

    public void SelectOpenDocument(DocumentTab tab) => _editorTabs.SelectTab(tab);

    internal void SelectTabById(string tabId)
    {
        var openFiles = string.Equals(tabId, TabOpenFilesId, StringComparison.Ordinal);
        if (_isOpenFilesTab == openFiles)
            return;

        _isOpenFilesTab = openFiles;
        Chrome.SelectTab(_isOpenFilesTab ? TabOpenFilesId : TabWorkspaceId);
        NotifyChromePropertiesChanged();
    }

    private void ConfigureChrome()
    {
        Chrome.SetTabs(
            [
                new ToolWindowTab(TabWorkspaceId, L10n.ExplorerTabWorkspace),
                new ToolWindowTab(TabOpenFilesId, L10n.ExplorerTabOpenFiles),
            ],
            activeTabId: TabWorkspaceId,
            onSelect: SelectTabById);

        Chrome.SetActions(
            ToolWindowAction.Toggle(
                L10n.ExplorerActionSearch,
                _searchToggleState,
                next =>
                {
                    if (next)
                        OpenSearchBar();
                    else
                        CloseSearchBar();
                },
                IntellijIcons.General.Search,
                isEnabled: _hasWorkspaceState,
                gestureHint: "Ctrl+F"),
            ToolWindowAction.Command(
                L10n.ExplorerActionLocate,
                LocateActiveFileCommand,
                IntellijIcons.General.Locate,
                gestureHint: "Alt+F1"),
            ToolWindowAction.Command(
                L10n.ExplorerActionCollapseAll,
                CollapseAllCommand,
                IntellijIcons.General.CollapseAll));

        Chrome.SetOverflowActions(
            ToolWindowAction.Command(L10n.ExplorerToolbarNewFile, NewFileCommand, IntellijIcons.Actions.AddFile),
            ToolWindowAction.Command(L10n.ExplorerToolbarNewFolder, NewFolderCommand, IntellijIcons.Actions.NewFolder),
            ToolWindowAction.Command(L10n.ExplorerToolbarRefresh, RefreshCommand, IntellijIcons.General.Refresh),
            ToolWindowAction.Separator,
            ToolWindowAction.Toggle(
                L10n.ExplorerActionAlwaysSelectOpened,
                _alwaysSelectOpenedState,
                next =>
                {
                    _alwaysSelectOpenedState.Value = next;
                    if (next)
                        LocateActiveFileAsync().ObserveBackground();
                }));
    }

    internal void OpenSearchBar()
    {
        var changed = _isOpenFilesTab || !_isSearchOpen;
        _isOpenFilesTab = false;
        if (!_isSearchOpen)
        {
            _isSearchOpen = true;
            FilterText = string.Empty;
        }

        if (changed)
        {
            Chrome.SelectTab(TabWorkspaceId);
            NotifyChromePropertiesChanged();
        }

        _focusSearchRequested.OnNext(Unit.Default);
    }

    internal void CloseSearchBar()
    {
        if (!_isSearchOpen)
            return;

        _isSearchOpen = false;
        FilterText = string.Empty;
        _treeStore.ApplyFilter(string.Empty);
        NotifyChromePropertiesChanged();
    }

    private async Task LocateWorkspacePathAsync(UPath workspacePath)
    {
        if (!HasWorkspace)
            return;

        if (!IsWorkspaceTab)
            SelectTabById(TabWorkspaceId);

        var located = await _treeStore.LocateByWorkspacePathAsync(workspacePath);
        if (located is not null)
            SelectedNode = located;
    }

    private void NotifyChromePropertiesChanged()
    {
        OnPropertyChanged(nameof(IsWorkspaceTab));
        OnPropertyChanged(nameof(IsOpenFilesTab));
        OnPropertyChanged(nameof(IsSearchOpen));
        _searchToggleState.Value = IsSearchOpen;
        CollapseAllCommand.NotifyCanExecuteChanged();
    }

    private void OnTreeStateChanged()
    {
        if (!HasWorkspace)
            SelectedNode = null;
        else if (SelectedNode is { } current && !_treeStore.TryGetNode(current.WorkspacePath, out _))
            SelectedNode = null;

        _hasWorkspaceState.Value = HasWorkspace;
        OnPropertyChanged(nameof(HasWorkspace));
        OnPropertyChanged(nameof(HasDegradedMounts));
        OnPropertyChanged(nameof(DegradedMountsMessage));
        OnPropertyChanged(nameof(IsSearchOpen));
        _searchToggleState.Value = IsSearchOpen;
        NewFileCommand.NotifyCanExecuteChanged();
        NewFolderCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        LocateActiveFileCommand.NotifyCanExecuteChanged();
        CollapseAllCommand.NotifyCanExecuteChanged();
    }

    private void OnOpenDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasOpenDocuments));
        LocateActiveFileCommand.NotifyCanExecuteChanged();
    }

    partial void OnFilterTextChanged(string value) => _treeStore.ApplyFilter(value);

    [RelayCommand(CanExecute = nameof(CanLocateActiveFile))]
    internal async Task LocateActiveFileAsync()
    {
        if (!HasWorkspace || _editorTabs.SelectedDocumentTab is not { } activeTab)
            return;

        if (!IsWorkspaceTab)
            SelectTabById(TabWorkspaceId);

        var located = await _treeStore.LocateByResourceAsync(activeTab.Resource);
        if (located is not null)
            SelectedNode = located;
    }

    private bool CanLocateActiveFile() => HasWorkspace && _editorTabs.SelectedDocumentTab is not null;

    [RelayCommand(CanExecute = nameof(CanCollapseAll))]
    private void CollapseAll() => _treeStore.CollapseAll();

    private bool CanCollapseAll() => HasWorkspace && IsWorkspaceTab;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => _treeStore.RefreshAsync();

    private bool CanRefresh() => HasWorkspace;

    [RelayCommand(CanExecute = nameof(CanOpenSelected))]
    private Task OpenSelectedAsync() =>
        SelectedNode is { CanOpenFile: true } node ? OpenFileAsync(node) : Task.CompletedTask;

    private bool CanOpenSelected() => SelectedNode is { CanOpenFile: true };

    [RelayCommand(CanExecute = nameof(CanOpenSelected))]
    private Task OpenWithSelectedAsync() =>
        SelectedNode is { CanOpenFile: true, SourceUri: { } uri }
            ? _editors.OpenAsync(uri, chooseEditor: true)
            : Task.CompletedTask;

    internal Task OpenFileAsync(ExplorerNodeViewModel node) =>
        node is { CanOpenFile: true, SourceUri: { } uri }
            ? _editors.OpenAsync(uri)
            : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanCreateInSelected))]
    private async Task NewFileAsync()
    {
        if (_treeStore.ResolveTargetWritableDirectory(SelectedNode) is { } targetFolder &&
            await _fileOperations.PromptCreateFileAsync(targetFolder) is { } newNode)
        {
            SelectedNode = newNode;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCreateInSelected))]
    private async Task NewFolderAsync()
    {
        if (_treeStore.ResolveTargetWritableDirectory(SelectedNode) is { } targetFolder &&
            await _fileOperations.PromptCreateFolderAsync(targetFolder) is { } newNode)
        {
            SelectedNode = newNode;
        }
    }

    private bool CanCreateInSelected() => _treeStore.ResolveTargetWritableDirectory(SelectedNode) is not null;

    [RelayCommand(CanExecute = nameof(CanMutateSelected))]
    private Task DeleteSelectedAsync() =>
        SelectedNode is { CanMutateNode: true } node
            ? _fileOperations.PromptDeleteAsync(node)
            : Task.CompletedTask;

    private bool CanMutateSelected() => SelectedNode is { CanMutateNode: true };

    [RelayCommand]
    private async Task UnmountAsync(ExplorerNodeViewModel? node)
    {
        if (node is not { IsMountRoot: true } || _workspace.Current.Id is not { } wsId)
            return;

        if (await _mountDialogs.ConfirmUnmountAsync(wsId, node.Mount.MountPath))
            await _workspace.UnmountAsync(node.Mount.Id, _treeStore.DisposalToken);
    }

    [RelayCommand]
    private Task ManageWorkspacesAsync() =>
        _viewTabs.OpenAsync(KnownWorkbenchIds.ViewTabs.Workspaces);

    [RelayCommand]
    private async Task ConnectMountAsync(ExplorerNodeViewModel? node)
    {
        if (node is { CanConnectMount: true })
            await _workspace.ConnectMountAsync(node.Mount.Id, _treeStore.DisposalToken);
    }

    [RelayCommand]
    private async Task RetryMountAsync(ExplorerNodeViewModel? node)
    {
        if (node is not { IsMountRoot: true })
            return;

        if (!await _mountDialogs.EnsureMountProviderSelectedAsync(node.Mount, _treeStore.DisposalToken))
            return;

        await _workspace.RetryMountAsync(node.Mount.Id, _treeStore.DisposalToken);
    }

    [RelayCommand]
    private async Task RetryAllDegradedAsync()
    {
        var seenSchemes = new HashSet<ResourceScheme>();
        foreach (var root in Roots.Where(r => r.IsDegraded && !r.Mount.IsConnecting).ToArray())
        {
            if (root.CanConnectMount && root.Mount.TargetSource is { } target)
            {
                if (seenSchemes.Add(target.Scheme))
                    await _workspace.ConnectMountAsync(root.Mount.Id, _treeStore.DisposalToken);
            }
            else
            {
                if (root.Mount.Resolution.Value is HostMountAmbiguousFileSystem amb &&
                    seenSchemes.Add(amb.Target.Scheme) &&
                    !await _mountDialogs.EnsureMountProviderSelectedAsync(root.Mount, _treeStore.DisposalToken))
                {
                    continue;
                }

                await _workspace.RetryMountAsync(root.Mount.Id, _treeStore.DisposalToken);
            }
        }
    }

    public void Dispose()
    {
        _editorTabs.DocumentTabs.CollectionChanged -= OnOpenDocumentsChanged;
        _activeTabSubscription.Dispose();
        _treeStateSubscription.Dispose();
        _selectionRegistration?.Dispose();
        _focusSearchRequested.OnCompleted();
        _focusSearchRequested.Dispose();
        _hasWorkspaceState.Dispose();
        _searchToggleState.Dispose();
        _alwaysSelectOpenedState.Dispose();
        _treeStore.Dispose();
    }
}
