using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Shell.Chrome;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench.Editors;

internal sealed partial class DocumentTabsViewModel : ViewModelBase, IDisposable
{
    private static readonly CommandId NewUntitledCommandId = new("noqaro.workbench/document.new-untitled");

    private readonly WorkbenchTabHost _tabs;
    private readonly DocumentCloseCoordinator _closer;
    private readonly DocumentSaveWorkflow _saveWorkflow;
    private readonly IEditors _editorService;
    private readonly INotifications _notifications;
    private readonly ILocalization _localization;
    private readonly KeyBindingService _keyBindings;
    private readonly IDisposable _activeTabSubscription;
    private readonly IDisposable _keyBindingsSubscription;

    public DocumentTabsViewModel(
        WorkbenchTabHost tabs,
        DocumentCloseCoordinator closer,
        DocumentSaveWorkflow saveWorkflow,
        IEditors editorService,
        INotifications notifications,
        WorkbenchCommands commands,
        KeyBindingService keyBindings,
        IUiDispatcher ui,
        ILocalization localization)
    {
        _tabs = tabs;
        _closer = closer;
        _saveWorkflow = saveWorkflow;
        _editorService = editorService;
        _notifications = notifications;
        _localization = localization;
        _keyBindings = keyBindings;
        Commands = commands;
        _tabs.Tabs.CollectionChanged += OnTabsCollectionChanged;
        _activeTabSubscription = _tabs.ActiveTab.Subscribe(_ =>
        {
            OnPropertyChanged(nameof(SelectedDocument));
            OnPropertyChanged(nameof(SelectedDocumentTab));
        });
        _keyBindingsSubscription = _keyBindings.Subscribe(_ => ui.Post(() => OnPropertyChanged(nameof(NewFileShortcutHint))));
    }

    internal string Localize(LocalizationKey key) => _localization[key];

    public WorkbenchCommands Commands { get; }
    public ObservableCollection<WorkbenchTab> Documents => _tabs.Tabs;
    public ObservableCollection<WorkbenchTab> MountedDocuments => _tabs.MountedTabs;
    public WorkbenchTab? SelectedDocument => _tabs.SelectedTab;
    public DocumentTab? SelectedDocumentTab => _tabs.SelectedDocumentTab;
    public bool HasDocuments => Documents.Count > 0;
    public string? NewFileShortcutHint => _keyBindings.GetGestureText(NewUntitledCommandId);
    internal bool IsMutatingSelection => _tabs.IsMutatingSelection;

    public void SelectDocument(WorkbenchTab tab) => _tabs.SelectTab(tab);

    public void MoveDocument(int oldIndex, int newIndex) => _tabs.MoveTab(oldIndex, newIndex);

    [RelayCommand]
    private Task CloseTabAsync(WorkbenchTab? tab) =>
        tab is null ? Task.CompletedTask : _closer.CloseTabAsync(tab);

    [RelayCommand]
    private Task CloseOtherTabsAsync(WorkbenchTab? tab) =>
        tab is null ? Task.CompletedTask : _closer.CloseOtherTabsAsync(tab);

    [RelayCommand]
    private Task CloseAllTabsAsync() =>
        _closer.CloseAllAsync();

    [RelayCommand]
    private Task ReloadTabAsync(DocumentTab? tab, CancellationToken ct)
    {
        var target = tab ?? SelectedDocumentTab;
        return target is null ? Task.CompletedTask : _saveWorkflow.ReloadTabAsync(target, confirmIfDirty: true, ct);
    }

    [RelayCommand]
    private Task ReloadSelectedAsync(CancellationToken ct) =>
        SelectedDocumentTab is { } tab
            ? _saveWorkflow.ReloadTabAsync(tab, confirmIfDirty: false, ct)
            : Task.CompletedTask;

    [RelayCommand]
    private Task OverwriteSelectedAsync(CancellationToken ct) =>
        SelectedDocumentTab is { } tab
            ? _saveWorkflow.SaveTabAsync(tab, SaveConflictPolicy.Overwrite, ct)
            : Task.CompletedTask;

    [RelayCommand]
    private Task SaveSelectedAsAsync(CancellationToken ct) =>
        SelectedDocumentTab is { } tab
            ? _saveWorkflow.SaveTabAsAsync(tab, ct)
            : Task.CompletedTask;

    [RelayCommand]
    private Task DiscardAndCloseSelectedAsync(CancellationToken ct) =>
        SelectedDocumentTab is { } tab
            ? _closer.DiscardAndCloseTabAsync(tab, ct)
            : Task.CompletedTask;

    [RelayCommand]
    private async Task OpenWithAsync(DocumentTab? tab, CancellationToken ct)
    {
        var target = tab ?? SelectedDocumentTab;
        if (target is null)
            return;

        try
        {
            await _editorService.OpenAsync(target.Resource, chooseEditor: true, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            _notifications.Post(target.Title, ex.Message, NotificationSeverity.Error);
        }
    }

    private void OnTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasDocuments));
        if (e.Action is NotifyCollectionChangedAction.Move or NotifyCollectionChangedAction.Reset)
            OnPropertyChanged(nameof(SelectedDocument));
    }

    public void Dispose()
    {
        _tabs.Tabs.CollectionChanged -= OnTabsCollectionChanged;
        _activeTabSubscription.Dispose();
        _keyBindingsSubscription.Dispose();
    }
}
