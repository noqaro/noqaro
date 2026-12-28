using System.Collections.Immutable;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;
using R3;
using Zio;

namespace Noqaro.Workbench.Shell.Chrome;

internal sealed partial class StatusBarViewModel : ViewModelBase, IDisposable
{

    private readonly IEditors _editorService;
    private readonly IToolWindows _toolWindows;
    private readonly WorkspaceService _workspace;
    private readonly WorkspaceFileService _fileService;
    private readonly EditorResolver _editorResolver;
    private readonly WorkspaceSelectionTracker _selectionTracker;
    private readonly INotifications _notifications;
    private readonly ILocalization _localization;
    private DisposableBag _subscriptions;
    private DocumentTab? _observedTab;
    private NavigationTarget? _currentTarget;
    private BreadcrumbSnapshot _breadcrumbSnapshot = BreadcrumbSnapshot.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBreadcrumbs))]
    public partial IReadOnlyList<BreadcrumbSegment> BreadcrumbSegments { get; private set; } = [];

    [ObservableProperty]
    public partial bool ShowFileStatus { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditorStatusLabel))]
    public partial string EditorNameKey { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsEditorReadOnly { get; private set; }

    public bool HasBreadcrumbs => BreadcrumbSegments.Count > 0;

    public string EditorStatusLabel =>
        !string.IsNullOrEmpty(EditorNameKey) ? _localization[EditorNameKey] : _localization[L10n.EditorToolbarOpenWith];

    public StatusBarViewModel(
        WorkbenchTabHost editors,
        IEditors editorService,
        IToolWindows toolWindows,
        WorkspaceService workspace,
        WorkspaceFileService fileService,
        EditorResolver editorResolver,
        EditorAssociations associations,
        ContributionRegistry contributions,
        WorkspaceSelectionTracker selectionTracker,
        INotifications notifications,
        ILocalization localization,
        IUiDispatcher ui)
        : base(localization, ui)
    {
        _editorService = editorService;
        _toolWindows = toolWindows;
        _workspace = workspace;
        _fileService = fileService;
        _editorResolver = editorResolver;
        _selectionTracker = selectionTracker;
        _notifications = notifications;
        _localization = localization;

        _subscriptions.Add(editors.ActiveDocumentTab.Subscribe(ObserveTab));
        _subscriptions.Add(workspace.HostState.Skip(1).Subscribe(
            ui.OnUi<Primitives.HostWorkspaceState>(_ => RebuildBreadcrumbs())));
        _subscriptions.Add(associations.Subscribe(() => ui.Post(RebuildBreadcrumbs)));
        _subscriptions.Add(contributions.Subscribe(
            ui.OnUi<ContributionSnapshot>(_ => RebuildBreadcrumbs()),
            emitCurrent: false));
    }

    protected override void OnLocaleChanged() => OnPropertyChanged(nameof(EditorStatusLabel));

    [RelayCommand]
    private async Task OpenActiveDocumentWithAsync(CancellationToken ct)
    {
        if (_observedTab is not { } tab)
            return;

        try
        {
            await _editorService.OpenAsync(tab.Resource, chooseEditor: true, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            _notifications.Post(tab.Title, ex.Message, NotificationSeverity.Error);
        }
    }

    internal async Task<ImmutableArray<DirectoryPopupItem>> LoadDirectoryEntriesAsync(
        UPath workspaceDirectory,
        CancellationToken ct = default)
    {
        var listResult = await _fileService.EnumerateChildrenAsync(workspaceDirectory, ct);
        if (listResult.Value is not DirectoryListed { Items: { IsDefaultOrEmpty: false } entries })
            return [];

        var builder = ImmutableArray.CreateBuilder<DirectoryPopupItem>(entries.Length);
        foreach (var entry in entries)
        {
            builder.Add(new DirectoryPopupItem(
                entry.Name,
                entry.WorkspacePath,
                entry.SourceUri,
                entry.IsDirectory,
                _editorResolver.ResolveEntryIcon(entry.IsDirectory, entry.SourceUri)));
        }

        return builder.MoveToImmutable();
    }

    internal async Task ActivateEntryAsync(
        UPath? workspacePath,
        ResourceUri? sourceUri,
        bool isDirectory,
        CancellationToken ct = default)
    {
        try
        {
            if (isDirectory)
            {
                if (workspacePath is { } dirPath)
                {
                    _toolWindows.Show(KnownWorkbenchIds.ToolWindows.Explorer);
                    await _selectionTracker.LocateDirectoryAsync(dirPath);
                }

                return;
            }

            if (sourceUri is { } fileUri)
                await _editorService.OpenAsync(fileUri, chooseEditor: false, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            var title = sourceUri?.Path.GetName() ?? _localization[L10n.ExtensionName];
            _notifications.Post(title, ex.Message, NotificationSeverity.Error);
        }
    }

    private void ObserveTab(DocumentTab? tab)
    {
        if (ReferenceEquals(_observedTab, tab))
            return;

        if (_observedTab is not null)
            _observedTab.PropertyChanged -= OnTabPropertyChanged;

        _observedTab = tab;
        if (_observedTab is not null)
            _observedTab.PropertyChanged += OnTabPropertyChanged;

        RefreshEditorMetrics();
        UpdateTarget(BuildNavigationTarget(tab));
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentTab.IsEditorReadOnly))
            RefreshEditorMetrics();
        else if (e.PropertyName == nameof(DocumentTab.ResourceAddress))
            UpdateTarget(BuildNavigationTarget(_observedTab));
    }

    private static NavigationTarget? BuildNavigationTarget(DocumentTab? tab) =>
        tab is not null
            ? new NavigationTarget(WorkspacePath: null, tab.Resource, IsDirectory: false)
            : null;

    private void UpdateTarget(NavigationTarget? nextTarget)
    {
        if (Equals(_currentTarget, nextTarget))
            return;

        _currentTarget = nextTarget;
        RebuildBreadcrumbs();
    }

    private void RebuildBreadcrumbs()
    {
        var next = BreadcrumbBuilder.BuildSegments(
            _currentTarget,
            _workspace.Current,
            _editorResolver.ResolveFileIcon);

        if (Equals(next, _breadcrumbSnapshot))
            return;

        _breadcrumbSnapshot = next;
        BreadcrumbSegments = next.Segments;
    }

    private void RefreshEditorMetrics()
    {
        ShowFileStatus = _observedTab is not null;
        EditorNameKey = _observedTab?.EditorNameKey ?? string.Empty;
        IsEditorReadOnly = _observedTab?.IsEditorReadOnly ?? false;
    }

    public void Dispose()
    {
        _subscriptions.Dispose();
        if (_observedTab is not null)
            _observedTab.PropertyChanged -= OnTabPropertyChanged;
    }
}
