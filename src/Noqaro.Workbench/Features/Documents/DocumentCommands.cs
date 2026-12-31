using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Pickers;
using R3;
using Zio;

namespace Noqaro.Workbench.Features.Documents;

internal sealed partial class DocumentCommands : IDisposable
{
    public static readonly CommandId SaveAsId = new($"{HostContract.WorkbenchOwnerId}/document.save-as");

    private readonly IDocuments _documents;
    private readonly IEditors _editors;
    private readonly EditorResolver _editorResolver;
    private readonly ResourceOpener _resourceOpener;
    private readonly IDialogHost _dialogs;
    private readonly IPathPickerService _pathPicker;
    private readonly TabHost _tabs;
    private readonly TabSaver _tabSaver;
    private readonly TabCloser _tabCloser;
    private readonly INotifications _notifications;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly IDisposable _contextSubscription;
    private readonly IDisposable _activeTabSubscription;
    private readonly IDisposable _contributionSubscription;

    public DocumentCommands(
        IDocuments documents,
        IEditors editors,
        EditorResolver editorResolver,
        ResourceOpener resourceOpener,
        IDialogHost dialogs,
        IPathPickerService pathPicker,
        TabHost tabs,
        TabSaver tabSaver,
        TabCloser tabCloser,
        INotifications notifications,
        ILocalization localization,
        ContributionRegistry contributions,
        IUiDispatcher ui)
    {
        _documents = documents;
        _editors = editors;
        _editorResolver = editorResolver;
        _resourceOpener = resourceOpener;
        _dialogs = dialogs;
        _pathPicker = pathPicker;
        _tabs = tabs;
        _tabSaver = tabSaver;
        _tabCloser = tabCloser;
        _notifications = notifications;
        _localization = localization;
        _ui = ui;

        _contextSubscription = _tabs.Context.Skip(1).Subscribe(_ => _ui.Post(NotifyDocumentStatesChanged));
        _activeTabSubscription = _tabs.ActiveTab.Skip(1).Subscribe(_ => _ui.Post(NotifyDocumentStatesChanged));
        _contributionSubscription = contributions.Subscribe(_ => _ui.Post(NewUntitledCommand.NotifyCanExecuteChanged), emitCurrent: false);
    }

    public bool CanCreateUntitled => _editorResolver.GetCreatableEditors().Length > 0;
    public bool HasActiveDocument => _tabs.Context.CurrentValue.HasActiveDocument;
    public bool CanReloadDocument => _tabs.Context.CurrentValue.CanReload;
    public bool HasActiveTab => _tabs.SelectedTab is not null;

    private void NotifyDocumentStatesChanged()
    {
        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        ReloadCommand.NotifyCanExecuteChanged();
        CloseActiveTabCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanCreateUntitled))]
    public async Task NewUntitledAsync(CancellationToken ct)
    {
        var creatable = _editorResolver.GetCreatableEditors();
        if (creatable.Length == 0)
            return;

        RegisteredEditor? selected;
        if (creatable.Length == 1)
        {
            selected = creatable[0];
        }
        else
        {
            var items = creatable.Select(e =>
            {
                var title = _localization[e.EditorName];
                var provider = e.Origin.FormatProviderSubtitle(_localization);
                var tooltip = provider is not null ? $"{title} — {provider}" : title;
                return new QuickPickItem<RegisteredEditor>(
                    Value: e,
                    Title: title,
                    Detail: provider,
                    Tooltip: tooltip,
                    IconContent: ResourceOpener.CreateQuickPickIcon(e.Icon));
            }).ToArray();

            var picked = await _dialogs.ShowQuickPickAsync(
                items,
                new QuickPickOptions<RegisteredEditor>
                {
                    Title = _localization[L10n.EditorNewFileTitle],
                    SearchPlaceholder = _localization[L10n.EditorNewFileHint],
                    FilterMode = QuickPickFilterMode.Auto,
                    Width = 300,
                },
                ct);
            selected = picked?.Value;
        }

        if (selected is null)
            return;

        var uri = _documents.NextUntitledUri();
        await _resourceOpener.OpenWithEditorAsync(_editors, uri, selected.EditorId, ct);
    }

    [RelayCommand]
    public async Task OpenAsync(CancellationToken ct)
    {
        var picked = await _pathPicker.PickAsync(
            new PathPickerRequest(
                _localization[L10n.EditorPickerOpenFile],
                new PickFile(),
                ConfirmText: _localization[L10n.CommonOpen]));

        if (picked is not { } resource)
            return;

        try
        {
            await _editors.OpenAsync(resource, chooseEditor: false, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            _notifications.Post(resource.Path.GetName(), ex.Message, NotificationSeverity.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(HasActiveDocument))]
    public async Task SaveAsync(CancellationToken ct)
    {
        if (_tabs.SelectedDocumentTab is { } tab)
            await _tabSaver.SaveTabAsync(tab, SaveConflictPolicy.Reject, ct);
    }

    [RelayCommand(CanExecute = nameof(HasActiveDocument))]
    public async Task SaveAsAsync(CancellationToken ct)
    {
        if (_tabs.SelectedDocumentTab is { } tab)
            await _tabSaver.SaveTabAsAsync(tab, ct);
    }

    [RelayCommand(CanExecute = nameof(CanReloadDocument))]
    public async Task ReloadAsync(CancellationToken ct)
    {
        if (_tabs.SelectedDocumentTab is { } tab)
            await _tabSaver.ReloadTabAsync(tab, confirmIfDirty: true, ct);
    }

    [RelayCommand(CanExecute = nameof(HasActiveTab))]
    public async Task CloseActiveTabAsync()
    {
        if (_tabs.SelectedTab is { } activeTab)
            await _tabCloser.CloseTabAsync(activeTab);
    }

    public void Dispose()
    {
        _contributionSubscription.Dispose();
        _activeTabSubscription.Dispose();
        _contextSubscription.Dispose();
    }
}
