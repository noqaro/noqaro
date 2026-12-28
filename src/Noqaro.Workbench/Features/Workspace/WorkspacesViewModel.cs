using System.Collections.Immutable;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Jewel.Icons;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Workspace;
using R3;
using Zio;

namespace Noqaro.Workbench.Features.Workspace;

internal sealed partial class PathVariableFlyoutRowViewModel : ObservableObject
{
    private readonly Func<string, string, Task<bool>> _commitValueAsync;
    private readonly Func<string, string, Task> _browseAsync;
    private readonly Func<string, Task> _removeAsync;
    private string _originalValue;

    public PathVariableFlyoutRowViewModel(
        string name,
        string value,
        bool isInUse,
        Func<string, string, Task<bool>> commitValueAsync,
        Func<string, string, Task> browseAsync,
        Func<string, Task> removeAsync)
    {
        Name = name;
        Token = $"${{{name}}}";
        _originalValue = value;
        EditUriText = value;
        IsInUse = isInUse;
        _commitValueAsync = commitValueAsync;
        _browseAsync = browseAsync;
        _removeAsync = removeAsync;

        BrowseCommand = new AsyncRelayCommand(() => _browseAsync(Name, _originalValue));
        RemoveCommand = new AsyncRelayCommand(() => _removeAsync(Name));
    }

    public string Name { get; }
    public string Token { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanModify))]
    public partial bool IsInUse { get; private set; }

    public bool CanModify => !IsInUse;

    [ObservableProperty]
    public partial string EditUriText { get; set; }

    public IAsyncRelayCommand BrowseCommand { get; }
    public IAsyncRelayCommand RemoveCommand { get; }

    public void UpdateInPlace(string value, bool isInUse)
    {
        var wasClean = string.Equals(EditUriText, _originalValue, StringComparison.Ordinal);
        _originalValue = value;
        IsInUse = isInUse;
        if (wasClean)
            EditUriText = value;
    }

    public async Task CommitIfChangedAsync()
    {
        if (IsInUse)
            return;

        var trimmed = EditUriText.Trim();
        if (string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, _originalValue, StringComparison.Ordinal))
        {
            EditUriText = _originalValue;
            return;
        }

        if (await _commitValueAsync(Name, trimmed))
            _originalValue = trimmed;
        else
            EditUriText = _originalValue;
    }

    public void CancelEdit() => EditUriText = _originalValue;
}

internal sealed class UndefinedVariableSuggestionItem(string name, string? hint, Action<string> prefill)
{
    public string Name { get; } = name;
    public string Token { get; } = $"${{{name}}}";
    public string? Hint { get; } = string.IsNullOrWhiteSpace(hint) ? null : hint;
    public IRelayCommand FillCommand { get; } = new RelayCommand(() => prefill(name));
}

internal sealed class WorkspaceMountItemViewModel
{
    public WorkspaceMountItemViewModel(
        UPath mountPath,
        string sourceText,
        bool isVariableExpression,
        string? firstMissingVariableName,
        string? missingVariableHint,
        bool isResolved,
        string resolvedUriText,
        string undefinedVarLinkText,
        bool isGlobalVariable,
        bool isReadOnly,
        bool isEditable,
        Func<Task> editAsync,
        Func<Task> unmountAsync)
    {
        MountPathText = mountPath.FullName;
        SourceText = sourceText;
        IsVariableExpression = isVariableExpression;
        IsLiteralExpression = !isVariableExpression;
        VariableName = firstMissingVariableName;
        IsResolved = isVariableExpression && isResolved;
        var hasUnresolved = isVariableExpression && !isResolved && !string.IsNullOrEmpty(undefinedVarLinkText);
        IsEditable = isEditable;
        IsUnresolvedEditable = hasUnresolved && isEditable;
        IsUnresolvedReadOnly = hasUnresolved && !isEditable;
        ResolvedUriText = resolvedUriText;
        UndefinedVarLinkText = undefinedVarLinkText;
        UndefinedVarTooltipText = !string.IsNullOrWhiteSpace(missingVariableHint)
            ? missingVariableHint
            : undefinedVarLinkText;
        SourceTooltipText = isVariableExpression && isResolved && !string.IsNullOrEmpty(resolvedUriText)
            ? $"{sourceText} → {resolvedUriText}"
            : !string.IsNullOrWhiteSpace(missingVariableHint)
                ? $"{sourceText} — {missingVariableHint}"
                : sourceText;
        IsGlobalVariable = isGlobalVariable;
        IsReadOnly = isReadOnly;

        EditCommand = new AsyncRelayCommand(editAsync);
        UnmountCommand = new AsyncRelayCommand(unmountAsync);
    }

    public string MountPathText { get; }
    public string SourceText { get; }
    public bool IsVariableExpression { get; }
    public bool IsLiteralExpression { get; }
    public string? VariableName { get; }
    public bool IsResolved { get; }
    public bool IsEditable { get; }
    public bool IsUnresolvedEditable { get; }
    public bool IsUnresolvedReadOnly { get; }
    public string ResolvedUriText { get; }
    public string UndefinedVarLinkText { get; }
    public string UndefinedVarTooltipText { get; }
    public string SourceTooltipText { get; }
    public bool IsGlobalVariable { get; }
    public bool IsReadOnly { get; }

    public IAsyncRelayCommand EditCommand { get; }
    public IAsyncRelayCommand UnmountCommand { get; }
}

internal sealed partial class WorkspaceGroupItemViewModel : ObservableObject
{
    private readonly Action<WorkspaceId, bool> _onExpandedChanged;
    private readonly Func<string, Task> _commitRenameAsync;
    private readonly Func<Task<ResourceUri?>> _pickLocalVarDirectoryAsync;
    private readonly Func<string, string, bool, Task<bool>> _addWorkspaceVarAsync;
    private ImmutableDictionary<string, string> _variableHints;
    private bool _suppressExpandCallback;

    public WorkspaceGroupItemViewModel(
        WorkspaceId id,
        string name,
        bool isActive,
        bool isArchived,
        bool showTopDivider,
        bool isExpanded,
        bool startEditingName,
        string mountCountLabel,
        string undefinedVarBadgeText,
        ImmutableDictionary<string, string> variableHints,
        ImmutableArray<WorkspaceMountItemViewModel> mounts,
        ImmutableArray<PathVariableFlyoutRowViewModel> localVariables,
        ImmutableArray<string> undefinedVariableNames,
        Action<WorkspaceId, bool> onExpandedChanged,
        Func<string, Task> commitRenameAsync,
        Func<Task<ResourceUri?>> pickLocalVarDirectoryAsync,
        Func<string, string, bool, Task<bool>> addWorkspaceVarAsync,
        Func<Task> addMountAsync,
        Func<Task> exportAsync,
        Func<Task> switchAsync,
        Func<Task> closeAsync,
        Func<Task> archiveAsync,
        Func<Task> restoreAsync,
        Func<Task> deleteAsync)
    {
        Id = id;
        Name = name;
        EditNameText = name;
        IsActive = isActive;
        IsArchived = isArchived;
        ShowTopDivider = showTopDivider;
        UndefinedVarBadgeText = undefinedVarBadgeText;
        _variableHints = variableHints;
        _onExpandedChanged = onExpandedChanged;
        _commitRenameAsync = commitRenameAsync;
        _pickLocalVarDirectoryAsync = pickLocalVarDirectoryAsync;
        _addWorkspaceVarAsync = addWorkspaceVarAsync;

        _suppressExpandCallback = true;
        IsExpanded = isExpanded;
        _suppressExpandCallback = false;

        IsEditingName = !isArchived && startEditingName;
        MountCountLabel = mountCountLabel;
        Mounts = mounts;
        HasMounts = mounts.Length > 0;

        foreach (var row in localVariables)
            LocalVariables.Add(row);
        HasLocalVariables = LocalVariables.Count > 0;
        LocalVariableCountText = LocalVariables.Count.ToString();
        UndefinedVariables = [.. undefinedVariableNames.Select(v =>
            new UndefinedVariableSuggestionItem(v, variableHints.GetValueOrDefault(v), PrefillLocalVariable))];
        HasUndefinedVariables = UndefinedVariables.Length > 0;

        NewLocalVarName = undefinedVariableNames.Length > 0 ? undefinedVariableNames[0] : string.Empty;
        NewLocalVarUri = string.Empty;
        RefreshNewVarHint();

        BrowseNewLocalVarCommand = new AsyncRelayCommand(BrowseNewLocalVarAsync);
        AddLocalVariableCommand = new AsyncRelayCommand(AddLocalVariableAsync);
        AddMountCommand = new AsyncRelayCommand(addMountAsync);
        ExportCommand = new AsyncRelayCommand(exportAsync);
        SwitchCommand = new AsyncRelayCommand(switchAsync);
        CloseCommand = new AsyncRelayCommand(closeAsync);
        ArchiveCommand = new AsyncRelayCommand(archiveAsync);
        RestoreCommand = new AsyncRelayCommand(restoreAsync);
        DeleteCommand = new AsyncRelayCommand(deleteAsync);
    }

    public WorkspaceId Id { get; }

    [ObservableProperty]
    public partial string Name { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCloseButton))]
    [NotifyPropertyChangedFor(nameof(ShowSwitchButton))]
    public partial bool IsActive { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyPropertyChangedFor(nameof(ShowActiveNameDisplay))]
    [NotifyPropertyChangedFor(nameof(ShowCloseButton))]
    [NotifyPropertyChangedFor(nameof(ShowSwitchButton))]
    [NotifyPropertyChangedFor(nameof(LeadingIconKey))]
    [NotifyPropertyChangedFor(nameof(LeadingIconOpacity))]
    public partial bool IsArchived { get; private set; }

    public bool CanEdit => !IsArchived;
    public bool ShowActiveNameDisplay => !IsArchived && !IsEditingName;
    public bool ShowCloseButton => !IsArchived && IsActive;
    public bool ShowSwitchButton => !IsArchived && !IsActive;
    public IconKey LeadingIconKey => IsArchived ? AllIconsKeys.Vcs.Shelve : AllIconsKeys.Nodes.Folder;
    public double LeadingIconOpacity => IsArchived ? 0.65 : 1.0;

    [ObservableProperty]
    public partial bool ShowTopDivider { get; private set; }

    [ObservableProperty]
    public partial string MountCountLabel { get; private set; }

    [ObservableProperty]
    public partial ImmutableArray<WorkspaceMountItemViewModel> Mounts { get; private set; }

    [ObservableProperty]
    public partial bool HasMounts { get; private set; }

    public ObservableCollection<PathVariableFlyoutRowViewModel> LocalVariables { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUnresolvedVarDot))]
    public partial bool HasLocalVariables { get; private set; }

    [ObservableProperty]
    public partial string LocalVariableCountText { get; private set; }

    [ObservableProperty]
    public partial ImmutableArray<UndefinedVariableSuggestionItem> UndefinedVariables { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUnresolvedVarDot))]
    public partial bool HasUndefinedVariables { get; private set; }

    [ObservableProperty]
    public partial string UndefinedVarBadgeText { get; private set; } = string.Empty;

    public bool ShowUnresolvedVarDot => HasUndefinedVariables && !HasLocalVariables;

    public IconKey ChevronIconKey => IsExpanded ? AllIconsKeys.General.ChevronDown : AllIconsKeys.General.ChevronRight;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChevronIconKey))]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActiveNameDisplay))]
    public partial bool IsEditingName { get; set; }

    [ObservableProperty]
    public partial string EditNameText { get; set; }

    [ObservableProperty]
    public partial string NewLocalVarName { get; set; }

    [ObservableProperty]
    public partial string NewLocalVarUri { get; set; }

    [ObservableProperty]
    public partial int NewVarScopeIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveNewVarHint))]
    [NotifyPropertyChangedFor(nameof(NewLocalVarUriPlaceholder))]
    public partial string? ActiveNewVarHint { get; private set; }

    public bool HasActiveNewVarHint => !string.IsNullOrWhiteSpace(ActiveNewVarHint);
    public string NewLocalVarUriPlaceholder => HasActiveNewVarHint ? ActiveNewVarHint! : "file:/...";

    partial void OnNewLocalVarNameChanged(string value) => RefreshNewVarHint();

    private void RefreshNewVarHint()
    {
        var key = NewLocalVarName?.Trim() ?? string.Empty;
        ActiveNewVarHint = !string.IsNullOrEmpty(key) && _variableHints.TryGetValue(key, out var hint) && !string.IsNullOrWhiteSpace(hint)
            ? hint
            : null;
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (!_suppressExpandCallback)
            _onExpandedChanged(Id, value);
    }

    public void UpdateInPlace(
        string name,
        bool isActive,
        bool isArchived,
        bool showTopDivider,
        bool isExpanded,
        bool startEditingName,
        string mountCountLabel,
        string undefinedVarBadgeText,
        ImmutableDictionary<string, string> variableHints,
        ImmutableArray<WorkspaceMountItemViewModel> mounts,
        ImmutableArray<PathVariableFlyoutRowViewModel> localVariables,
        ImmutableArray<string> undefinedVariableNames)
    {
        Name = name;
        IsActive = isActive;
        IsArchived = isArchived;
        ShowTopDivider = showTopDivider;
        MountCountLabel = mountCountLabel;
        UndefinedVarBadgeText = undefinedVarBadgeText;
        _variableHints = variableHints;
        Mounts = mounts;
        HasMounts = mounts.Length > 0;

        _suppressExpandCallback = true;
        IsExpanded = isExpanded;
        _suppressExpandCallback = false;

        if (isArchived)
        {
            IsEditingName = false;
            EditNameText = name;
        }
        else if (startEditingName)
        {
            EditNameText = name;
            IsEditingName = true;
        }
        else if (!IsEditingName)
        {
            EditNameText = name;
        }

        SyncLocalVariablesInPlace(localVariables);
        UndefinedVariables = [.. undefinedVariableNames.Select(v =>
            new UndefinedVariableSuggestionItem(v, variableHints.GetValueOrDefault(v), PrefillLocalVariable))];
        HasUndefinedVariables = UndefinedVariables.Length > 0;

        if (string.IsNullOrWhiteSpace(NewLocalVarName) && undefinedVariableNames.Length > 0)
            NewLocalVarName = undefinedVariableNames[0];
        RefreshNewVarHint();
    }

    private void SyncLocalVariablesInPlace(ImmutableArray<PathVariableFlyoutRowViewModel> desired)
    {
        var desiredNames = new HashSet<string>(desired.Select(static r => r.Name), StringComparer.OrdinalIgnoreCase);
        for (var i = LocalVariables.Count - 1; i >= 0; i--)
        {
            if (!desiredNames.Contains(LocalVariables[i].Name))
                LocalVariables.RemoveAt(i);
        }

        for (var targetIndex = 0; targetIndex < desired.Length; targetIndex++)
        {
            var next = desired[targetIndex];
            var existingIndex = -1;
            for (var i = 0; i < LocalVariables.Count; i++)
            {
                if (string.Equals(LocalVariables[i].Name, next.Name, StringComparison.OrdinalIgnoreCase))
                {
                    existingIndex = i;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                LocalVariables[existingIndex].UpdateInPlace(next.EditUriText, next.IsInUse);
                if (existingIndex != targetIndex)
                    LocalVariables.Move(existingIndex, targetIndex);
            }
            else
            {
                LocalVariables.Insert(targetIndex, next);
            }
        }

        HasLocalVariables = LocalVariables.Count > 0;
        LocalVariableCountText = LocalVariables.Count.ToString();
    }

    public void PrefillLocalVariable(string varName) => NewLocalVarName = varName;

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    [RelayCommand]
    public void BeginRename()
    {
        if (IsArchived)
            return;

        EditNameText = Name;
        IsEditingName = true;
    }

    public async Task CommitRenameAsync()
    {
        if (!IsEditingName)
            return;

        IsEditingName = false;
        var next = EditNameText.Trim();
        if (string.IsNullOrEmpty(next) || string.Equals(next, Name, StringComparison.Ordinal))
        {
            EditNameText = Name;
            return;
        }

        await _commitRenameAsync(next);
    }

    public void CancelRename()
    {
        EditNameText = Name;
        IsEditingName = false;
    }

    private async Task BrowseNewLocalVarAsync()
    {
        var picked = await _pickLocalVarDirectoryAsync();
        if (picked is { } uri)
            NewLocalVarUri = uri.ToString();
    }

    private async Task AddLocalVariableAsync()
    {
        var saveAsGlobal = NewVarScopeIndex == 1;
        if (await _addWorkspaceVarAsync(NewLocalVarName, NewLocalVarUri, saveAsGlobal))
        {
            NewLocalVarName = string.Empty;
            NewLocalVarUri = string.Empty;
            NewVarScopeIndex = 0;
        }
    }

    public IAsyncRelayCommand BrowseNewLocalVarCommand { get; }
    public IAsyncRelayCommand AddLocalVariableCommand { get; }
    public IAsyncRelayCommand AddMountCommand { get; }
    public IAsyncRelayCommand ExportCommand { get; }
    public IAsyncRelayCommand SwitchCommand { get; }
    public IAsyncRelayCommand CloseCommand { get; }
    public IAsyncRelayCommand ArchiveCommand { get; }
    public IAsyncRelayCommand RestoreCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }
}

internal sealed partial class WorkspacesViewModel : ViewModelBase, IViewTab
{
    private readonly WorkspaceService _workspace;
    private readonly PathVariableService _pathVariables;
    private readonly WorkspaceManifestTransferService _transfer;
    private readonly WorkspaceMountDialogService _mountDialogs;
    private readonly IPathPickerService _pathPicker;
    private readonly IWorkbenchPrompts _prompts;
    private readonly INotifications _notifications;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly HashSet<WorkspaceId> _expandedIds = [];
    private readonly HashSet<WorkspaceId> _collapsedByUser = [];
    private readonly HashSet<WorkspaceId> _knownWorkspaceIds = [];
    private WorkspaceId? _pendingInlineRenameWorkspaceId;
    private int _refreshScheduled;
    private DisposableBag _subscriptions;

    public WorkspacesViewModel(
        WorkspaceService workspace,
        PathVariableService pathVariables,
        WorkspaceManifestTransferService transfer,
        WorkspaceMountDialogService mountDialogs,
        IPathPickerService pathPicker,
        IWorkbenchPrompts prompts,
        INotifications notifications,
        ILocalization localization,
        IUiDispatcher ui)
        : base(localization, ui)
    {
        _workspace = workspace;
        _pathVariables = pathVariables;
        _transfer = transfer;
        _mountDialogs = mountDialogs;
        _pathPicker = pathPicker;
        _prompts = prompts;
        _notifications = notifications;
        _localization = localization;
        _ui = ui;

        foreach (var item in workspace.Catalog.CurrentValue)
            _knownWorkspaceIds.Add(item.Id);

        if (workspace.Current.Id is { } activeId)
            _expandedIds.Add(activeId);

        _subscriptions.Add(workspace.Catalog.Subscribe(_ => ScheduleRefresh()));
        _subscriptions.Add(workspace.HostState.Subscribe(state =>
        {
            if (state.Id is { } id && !_collapsedByUser.Contains(id))
                _expandedIds.Add(id);
            ScheduleRefresh();
        }));
        _subscriptions.Add(pathVariables.GlobalEntries.Subscribe(_ => ScheduleRefresh()));

        Refresh();
    }

    public ObservableCollection<WorkspaceGroupItemViewModel> Workspaces { get; } = [];
    public ObservableCollection<PathVariableFlyoutRowViewModel> GlobalVariables { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int SelectedSegmentIndex { get; set; }

    public bool IsArchivedSegment => SelectedSegmentIndex == 1;

    [ObservableProperty]
    public partial string ActiveSegmentLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ArchivedSegmentLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowArchivedBanner { get; private set; }

    [ObservableProperty]
    public partial bool HasWorkspaces { get; private set; }

    [ObservableProperty]
    public partial string EmptyStateTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string EmptyStateDescription { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string EmptyStateActionText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial System.Windows.Input.ICommand? EmptyStateActionCommand { get; private set; }

    [ObservableProperty]
    public partial bool HasGlobalVariables { get; private set; }

    [ObservableProperty]
    public partial string GlobalVariableCountText { get; private set; } = "0";

    [ObservableProperty]
    public partial string NewGlobalVarName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewGlobalVarUri { get; set; } = string.Empty;

    partial void OnSearchTextChanged(string value) => ScheduleRefresh();

    partial void OnSelectedSegmentIndexChanged(int value) => ScheduleRefresh();

    protected override void OnLocaleChanged() => ScheduleRefresh();

    [RelayCommand]
    private void ViewArchived() => SelectedSegmentIndex = 1;

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private async Task NewWorkspaceAsync()
    {
        var defaultName = _localization[L10n.WorkspacesDefaultNewName];
        var created = await _workspace.CreateWorkspaceAsync(defaultName, activate: false);
        _collapsedByUser.Remove(created.Id);
        _expandedIds.Add(created.Id);
        _pendingInlineRenameWorkspaceId = created.Id;
        SelectedSegmentIndex = 0;
        SearchText = string.Empty;
        ScheduleRefresh();
    }

    [RelayCommand]
    private async Task ImportManifestAsync()
    {
        var imported = await _transfer.ImportFromPickerAsync();
        if (imported is not null)
        {
            _collapsedByUser.Remove(imported.Id);
            _expandedIds.Add(imported.Id);
            SelectedSegmentIndex = 0;
            ScheduleRefresh();
        }
    }

    [RelayCommand]
    private async Task BrowseNewGlobalVarAsync()
    {
        var picked = await _pathPicker.PickAsync(new PathPickerRequest(
            _localization[L10n.WorkspacesAddGlobalVarTitle],
            new PickDirectory(),
            ConfirmText: _localization[L10n.PathPickerConfirmSelectFolder]));

        if (picked is { } uri)
            NewGlobalVarUri = uri.ToString();
    }

    [RelayCommand]
    private async Task AddGlobalVariableAsync()
    {
        var name = NewGlobalVarName.Trim();
        var rawValue = NewGlobalVarUri.Trim();
        if (!TemplateVariableName.IsValid(name) || string.IsNullOrEmpty(rawValue))
        {
            _notifications.Post(_localization[L10n.PathVarErrorTitle], _localization[L10n.PathVarInvalidInput], NotificationSeverity.Warning);
            return;
        }

        if (HandleMutationResult(await _pathVariables.SetGlobalAsync(name, rawValue)))
        {
            NewGlobalVarName = string.Empty;
            NewGlobalVarUri = string.Empty;
        }
    }

    private void OnGroupExpandedChanged(WorkspaceId id, bool expanded)
    {
        if (expanded)
        {
            _expandedIds.Add(id);
            _collapsedByUser.Remove(id);
        }
        else
        {
            _expandedIds.Remove(id);
            _collapsedByUser.Add(id);
        }
    }

    private void ScheduleRefresh()
    {
        if (Interlocked.Exchange(ref _refreshScheduled, 1) != 0)
            return;

        _ui.Post(() =>
        {
            Interlocked.Exchange(ref _refreshScheduled, 0);
            Refresh();
        });
    }

    private static bool MatchesQuery(ManagedWorkspaceRecord w, string query) =>
        string.IsNullOrEmpty(query) ||
        w.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        w.Mounts.Any(m => m.MountPath.FullName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          m.Source.ToString().Contains(query, StringComparison.OrdinalIgnoreCase));

    private void Refresh()
    {
        var query = SearchText.Trim();
        var activeId = _workspace.Current.Id;
        var catalog = _workspace.Catalog.CurrentValue;
        var globalEntries = _pathVariables.GlobalEntries.CurrentValue;

        foreach (var item in catalog)
        {
            if (_knownWorkspaceIds.Add(item.Id) && !item.IsArchived)
            {
                _collapsedByUser.Remove(item.Id);
                _expandedIds.Add(item.Id);
            }
        }
        _knownWorkspaceIds.IntersectWith(catalog.Select(static c => c.Id));

        SyncGlobalFlyoutRowsInPlace(globalEntries);

        var activeAll = catalog
            .Where(static w => !w.IsArchived)
            .OrderByDescending(w => w.Id == activeId)
            .ThenByDescending(static w => w.LastOpenedUtc)
            .ToList();

        var archivedAll = catalog
            .Where(static w => w.IsArchived)
            .OrderByDescending(static w => w.ArchivedAtUtc ?? w.LastOpenedUtc)
            .ThenBy(static w => w.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        ActiveSegmentLabel = _localization.Format(L10n.WorkspacesSegmentActive, ("count", activeAll.Count));
        ArchivedSegmentLabel = _localization.Format(L10n.WorkspacesSegmentArchived, ("count", archivedAll.Count));

        var activeMatched = activeAll.Where(w => MatchesQuery(w, query)).ToList();
        var archivedMatched = archivedAll.Where(w => MatchesQuery(w, query)).ToList();
        var showingArchived = IsArchivedSegment;
        var filtered = showingArchived ? archivedMatched : activeMatched;

        ShowArchivedBanner = showingArchived && archivedAll.Count > 0;

        if (!showingArchived && _expandedIds.Count == 0 && filtered.Count > 0 && !_collapsedByUser.Contains(filtered[0].Id))
            _expandedIds.Add(filtered[0].Id);

        var pendingRenameId = _pendingInlineRenameWorkspaceId;
        _pendingInlineRenameWorkspaceId = null;

        var desiredIds = new HashSet<WorkspaceId>(filtered.Select(static r => r.Id));
        for (var i = Workspaces.Count - 1; i >= 0; i--)
        {
            if (!desiredIds.Contains(Workspaces[i].Id))
                Workspaces.RemoveAt(i);
        }

        for (var targetIndex = 0; targetIndex < filtered.Count; targetIndex++)
        {
            var record = filtered[targetIndex];
            var workspaceId = record.Id;
            var isActive = !record.IsArchived && workspaceId == activeId;
            var isExpanded = _expandedIds.Contains(workspaceId) || !string.IsNullOrEmpty(query);
            var startRename = !record.IsArchived && pendingRenameId == workspaceId;
            var showTopDivider = targetIndex > 0;
            var mountRows = BuildMountRows(record, isActive, globalEntries);
            var localVarRows = record.IsArchived ? [] : BuildLocalFlyoutRows(record, isActive);
            var undefinedVars = record.IsArchived ? [] : CollectUndefinedVariables(record, globalEntries);
            var undefinedBadgeText = undefinedVars.Length > 0
                ? _localization.Format(L10n.WorkspacesUnboundVarsBadge, ("count", undefinedVars.Length))
                : string.Empty;
            var countLabel = record.ArchivedAtUtc is { } archivedAt
                ? _localization.Format(
                    L10n.WorkspacesArchivedMeta,
                    ("count", record.Mounts.Length),
                    ("date", archivedAt.ToLocalTime().ToString("d", _localization.Culture.CurrentValue)))
                : _localization.Format(L10n.WorkspacesMountCount, ("count", record.Mounts.Length));

            var existingIndex = -1;
            for (var i = 0; i < Workspaces.Count; i++)
            {
                if (Workspaces[i].Id == workspaceId)
                {
                    existingIndex = i;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                Workspaces[existingIndex].UpdateInPlace(
                    record.Name,
                    isActive,
                    record.IsArchived,
                    showTopDivider,
                    isExpanded,
                    startRename,
                    countLabel,
                    undefinedBadgeText,
                    record.VariableHints,
                    mountRows,
                    localVarRows,
                    undefinedVars);
                if (existingIndex != targetIndex)
                    Workspaces.Move(existingIndex, targetIndex);
            }
            else
            {
                Workspaces.Insert(
                    targetIndex,
                    new WorkspaceGroupItemViewModel(
                        workspaceId,
                        record.Name,
                        isActive,
                        record.IsArchived,
                        showTopDivider,
                        isExpanded,
                        startRename,
                        countLabel,
                        undefinedBadgeText,
                        record.VariableHints,
                        mountRows,
                        localVarRows,
                        undefinedVars,
                        OnGroupExpandedChanged,
                        commitRenameAsync: nextName => _workspace.RenameWorkspaceAsync(workspaceId, nextName),
                        pickLocalVarDirectoryAsync: () => _pathPicker.PickAsync(new PathPickerRequest(
                            _localization[L10n.WorkspacesAddLocalVarTitle],
                            new PickDirectory(),
                            ConfirmText: _localization[L10n.PathPickerConfirmSelectFolder])),
                        addWorkspaceVarAsync: (rawName, rawVal, saveAsGlobal) =>
                            AddWorkspaceVariableAsync(workspaceId, rawName, rawVal, saveAsGlobal),
                        addMountAsync: () => AddMountWithDialogAsync(workspaceId),
                        exportAsync: () => _transfer.ExportWorkspaceAsync(workspaceId),
                        switchAsync: () => SwitchWorkspaceWithConfirmAsync(workspaceId),
                        closeAsync: CloseWorkspaceWithConfirmAsync,
                        archiveAsync: () => ArchiveWorkspaceWithConfirmAsync(workspaceId),
                        restoreAsync: () => RestoreWorkspaceAsync(workspaceId),
                        deleteAsync: () => DeleteWorkspaceAsync(workspaceId)));
            }
        }

        HasWorkspaces = Workspaces.Count > 0;
        if (!HasWorkspaces)
            UpdateEmptyState(showingArchived, query, archivedMatched.Count);
    }

    private void UpdateEmptyState(bool showingArchived, string query, int archivedMatchCount)
    {
        if (!showingArchived && !string.IsNullOrEmpty(query) && archivedMatchCount > 0)
        {
            EmptyStateTitle = _localization[L10n.WorkspacesSearchInArchivedTitle];
            EmptyStateDescription = _localization.Format(L10n.WorkspacesSearchInArchivedDescription, ("count", archivedMatchCount));
            EmptyStateActionText = _localization.Format(L10n.WorkspacesSearchViewArchived, ("count", archivedMatchCount));
            EmptyStateActionCommand = ViewArchivedCommand;
        }
        else if (!string.IsNullOrEmpty(query))
        {
            EmptyStateTitle = _localization[L10n.WorkspacesSearchEmptyTitle];
            EmptyStateDescription = _localization[L10n.WorkspacesSearchEmptyDescription];
            EmptyStateActionText = _localization[L10n.WorkspacesSearchClear];
            EmptyStateActionCommand = ClearSearchCommand;
        }
        else if (showingArchived)
        {
            EmptyStateTitle = _localization[L10n.WorkspacesArchivedEmptyTitle];
            EmptyStateDescription = _localization[L10n.WorkspacesArchivedEmptyDescription];
            EmptyStateActionText = string.Empty;
            EmptyStateActionCommand = null;
        }
        else
        {
            EmptyStateTitle = _localization[L10n.WorkspacesEmptyTitle];
            EmptyStateDescription = _localization[L10n.WorkspacesEmptyDescription];
            EmptyStateActionText = _localization[L10n.WorkspacesImportButton];
            EmptyStateActionCommand = ImportManifestCommand;
        }
    }

    private void SyncGlobalFlyoutRowsInPlace(ImmutableDictionary<string, string> globalEntries)
    {
        var ordered = globalEntries
            .OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var desiredNames = new HashSet<string>(ordered.Select(static kv => kv.Key), StringComparer.OrdinalIgnoreCase);

        for (var i = GlobalVariables.Count - 1; i >= 0; i--)
        {
            if (!desiredNames.Contains(GlobalVariables[i].Name))
                GlobalVariables.RemoveAt(i);
        }

        for (var targetIndex = 0; targetIndex < ordered.Count; targetIndex++)
        {
            var (name, val) = ordered[targetIndex];
            var inUse = _pathVariables.IsGlobalVariableInUse(name);

            var existingIndex = -1;
            for (var i = 0; i < GlobalVariables.Count; i++)
            {
                if (string.Equals(GlobalVariables[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    existingIndex = i;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                GlobalVariables[existingIndex].UpdateInPlace(val, inUse);
                if (existingIndex != targetIndex)
                    GlobalVariables.Move(existingIndex, targetIndex);
            }
            else
            {
                GlobalVariables.Insert(
                    targetIndex,
                    new PathVariableFlyoutRowViewModel(
                        name,
                        val,
                        inUse,
                        commitValueAsync: async (n, raw) => HandleMutationResult(await _pathVariables.SetGlobalAsync(n, raw)),
                        browseAsync: async (n, cur) =>
                        {
                            ResourceUri? initial = ResourceUri.TryParse(cur, out var parsed) ? parsed : null;
                            var picked = await _pathPicker.PickAsync(new PathPickerRequest(
                                _localization.Format(L10n.WorkspaceImportBindTitle, ("name", n)),
                                new PickDirectory(),
                                InitialScheme: initial?.Scheme,
                                InitialDirectory: initial?.Path,
                                ConfirmText: _localization[L10n.PathPickerConfirmSelectFolder]));
                            if (picked is { } next)
                                HandleMutationResult(await _pathVariables.SetGlobalAsync(n, next.ToString()));
                        },
                        removeAsync: async n => HandleMutationResult(await _pathVariables.RemoveGlobalAsync(n))));
            }
        }

        HasGlobalVariables = GlobalVariables.Count > 0;
        GlobalVariableCountText = GlobalVariables.Count.ToString();
    }

    private ImmutableArray<PathVariableFlyoutRowViewModel> BuildLocalFlyoutRows(
        ManagedWorkspaceRecord record,
        bool isActive)
    {
        var builder = ImmutableArray.CreateBuilder<PathVariableFlyoutRowViewModel>(record.LocalVariables.Count);
        foreach (var (name, val) in record.LocalVariables.OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var inUse = isActive && _pathVariables.IsVariableInUse(name);
            builder.Add(new PathVariableFlyoutRowViewModel(
                name,
                val,
                inUse,
                commitValueAsync: async (n, raw) => HandleMutationResult(await _workspace.SetLocalVariableAsync(record.Id, n, raw)),
                browseAsync: async (n, cur) =>
                {
                    ResourceUri? initial = ResourceUri.TryParse(cur, out var parsed) ? parsed : null;
                    var picked = await _pathPicker.PickAsync(new PathPickerRequest(
                        _localization.Format(L10n.WorkspaceImportBindTitle, ("name", n)),
                        new PickDirectory(),
                        InitialScheme: initial?.Scheme,
                        InitialDirectory: initial?.Path,
                        ConfirmText: _localization[L10n.PathPickerConfirmSelectFolder]));
                    if (picked is { } next)
                        HandleMutationResult(await _workspace.SetLocalVariableAsync(record.Id, n, next.ToString()));
                },
                removeAsync: async n => HandleMutationResult(await _workspace.RemoveLocalVariableAsync(record.Id, n))));
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<string> CollectUndefinedVariables(
        ManagedWorkspaceRecord record,
        ImmutableDictionary<string, string> globalEntries)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var builder = ImmutableArray.CreateBuilder<string>();

        foreach (var mount in record.Mounts)
        {
            foreach (var varName in mount.Source.Variables)
            {
                if (!record.LocalVariables.ContainsKey(varName) &&
                    !globalEntries.ContainsKey(varName) &&
                    seen.Add(varName))
                {
                    builder.Add(varName);
                }
            }
        }

        return builder.ToImmutable();
    }

    private ImmutableArray<WorkspaceMountItemViewModel> BuildMountRows(
        ManagedWorkspaceRecord record,
        bool isActive,
        ImmutableDictionary<string, string> globalEntries)
    {
        _ = isActive;
        var isEditable = !record.IsArchived;
        var builder = ImmutableArray.CreateBuilder<WorkspaceMountItemViewModel>(record.Mounts.Length);

        foreach (var mount in record.Mounts)
        {
            var isReadOnly = mount.Mode == MountMode.ReadOnly;
            var sourceText = mount.Source.ToString();

            if (!mount.Source.HasVariables)
            {
                builder.Add(new WorkspaceMountItemViewModel(
                    mount.MountPath,
                    sourceText: sourceText,
                    isVariableExpression: false,
                    firstMissingVariableName: null,
                    missingVariableHint: null,
                    isResolved: true,
                    resolvedUriText: string.Empty,
                    undefinedVarLinkText: string.Empty,
                    isGlobalVariable: false,
                    isReadOnly: isReadOnly,
                    isEditable: isEditable,
                    editAsync: () => _mountDialogs.ShowEditMountAsync(record.Id, mount.MountPath),
                    unmountAsync: () => UnmountWithConfirmAsync(record.Id, mount.MountPath)));
                continue;
            }

            var expanded = _pathVariables.Expand(mount.Source, record.LocalVariables);
            var allResolvedFromGlobal = mount.Source.Variables.All(v =>
                !record.LocalVariables.ContainsKey(v) && globalEntries.ContainsKey(v));

            var (isResolved, resolvedText, firstMissing, undefinedLink) = expanded.Value switch
            {
                PathVariableResolved r => (true, r.Uri.ToString(), (string?)null, string.Empty),
                PathVariableMissing m => (
                    false,
                    string.Empty,
                    m.VariableNames.Length > 0 ? m.VariableNames[0] : null,
                    _localization.Format(
                        L10n.WorkspacesUndefinedVarLink,
                        ("token", string.Join(", ", m.VariableNames.Select(static v => $"${{{v}}}"))))),
                PathVariableInvalidResult inv => (true, inv.Reason, (string?)null, string.Empty),
                _ => (false, string.Empty, (string?)null, string.Empty)
            };

            var missingHint = firstMissing is not null && record.VariableHints.TryGetValue(firstMissing, out var rawHint)
                ? rawHint
                : null;

            builder.Add(new WorkspaceMountItemViewModel(
                mount.MountPath,
                sourceText: sourceText,
                isVariableExpression: true,
                firstMissingVariableName: firstMissing,
                missingVariableHint: missingHint,
                isResolved: isResolved,
                resolvedUriText: resolvedText,
                undefinedVarLinkText: undefinedLink,
                isGlobalVariable: allResolvedFromGlobal,
                isReadOnly: isReadOnly,
                isEditable: isEditable,
                editAsync: () => _mountDialogs.ShowEditMountAsync(record.Id, mount.MountPath),
                unmountAsync: () => UnmountWithConfirmAsync(record.Id, mount.MountPath)));
        }

        return builder.ToImmutable();
    }

    private async Task AddMountWithDialogAsync(WorkspaceId workspaceId)
    {
        if (await _mountDialogs.ShowAddMountAsync(workspaceId))
        {
            _collapsedByUser.Remove(workspaceId);
            _expandedIds.Add(workspaceId);
            ScheduleRefresh();
        }
    }

    private async Task SwitchWorkspaceWithConfirmAsync(WorkspaceId workspaceId)
    {
        if (_workspace.FindWorkspace(workspaceId) is not { IsArchived: false } record ||
            !await _mountDialogs.ConfirmSwitchWorkspaceAsync(record))
        {
            return;
        }

        _collapsedByUser.Remove(record.Id);
        _expandedIds.Add(record.Id);
        await _workspace.SwitchWorkspaceAsync(record.Id);
    }

    private async Task CloseWorkspaceWithConfirmAsync()
    {
        if (!await _mountDialogs.ConfirmCloseWorkspaceAsync())
            return;

        await _workspace.CloseAsync();
    }

    private async Task UnmountWithConfirmAsync(WorkspaceId workspaceId, UPath mountPath)
    {
        if (!await _mountDialogs.ConfirmUnmountAsync(workspaceId, mountPath))
            return;

        await _workspace.UnmountFromWorkspaceAsync(workspaceId, mountPath);
    }

    private async Task<bool> AddWorkspaceVariableAsync(WorkspaceId workspaceId, string rawName, string rawValue, bool saveAsGlobal)
    {
        var name = rawName.Trim();
        var value = rawValue.Trim();
        if (!TemplateVariableName.IsValid(name) || string.IsNullOrEmpty(value))
        {
            _notifications.Post(_localization[L10n.PathVarErrorTitle], _localization[L10n.PathVarInvalidInput], NotificationSeverity.Warning);
            return false;
        }

        var result = saveAsGlobal
            ? await _pathVariables.SetGlobalAsync(name, value)
            : await _workspace.SetLocalVariableAsync(workspaceId, name, value);
        return HandleMutationResult(result);
    }

    private async Task ArchiveWorkspaceWithConfirmAsync(WorkspaceId workspaceId)
    {
        if (_workspace.FindWorkspace(workspaceId) is not { IsArchived: false } record)
            return;

        if (record.Id == _workspace.Current.Id && !await _mountDialogs.ConfirmCloseWorkspaceAsync())
            return;

        if (await _workspace.ArchiveWorkspaceAsync(record.Id))
        {
            _expandedIds.Remove(record.Id);
            _collapsedByUser.Remove(record.Id);
            _notifications.Post(
                _localization[L10n.ViewWorkspacesTitle],
                _localization.Format(L10n.WorkspacesArchivedToast, ("name", record.Name)),
                NotificationSeverity.Information);
        }
    }

    private async Task RestoreWorkspaceAsync(WorkspaceId workspaceId)
    {
        if (_workspace.FindWorkspace(workspaceId) is not { IsArchived: true } record)
            return;

        if (await _workspace.RestoreWorkspaceAsync(record.Id))
        {
            _notifications.Post(
                _localization[L10n.ViewWorkspacesTitle],
                _localization.Format(L10n.WorkspacesRestoredToast, ("name", record.Name)),
                NotificationSeverity.Information);
        }
    }

    private async Task DeleteWorkspaceAsync(WorkspaceId workspaceId)
    {
        if (_workspace.FindWorkspace(workspaceId) is not { IsArchived: true } record)
            return;

        var confirmed = await _prompts.ConfirmAsync(
            _localization.Format(L10n.WorkspacesDeleteMessage, ("name", record.Name)),
            _localization[L10n.WorkspacesDeleteTitle],
            _localization[L10n.WorkspacesDeleteConfirmButton],
            _localization[L10n.CommonCancel]);

        if (confirmed && await _workspace.DeleteWorkspaceAsync(record.Id))
        {
            _expandedIds.Remove(record.Id);
            _collapsedByUser.Remove(record.Id);
            _notifications.Post(
                _localization[L10n.ViewWorkspacesTitle],
                _localization.Format(L10n.WorkspacesDeletedToast, ("name", record.Name)),
                NotificationSeverity.Information);
        }
    }

    private bool HandleMutationResult(PathVariableMutationResult result)
    {
        switch (result.Value)
        {
            case PathVariableUpdated:
                return true;
            case PathVariableInUse inUse:
                _notifications.Post(
                    _localization[L10n.PathVarLockedTitle],
                    _localization.Format(L10n.PathVarLockedMessage, ("name", inUse.Name)),
                    NotificationSeverity.Warning);
                return false;
            case PathVariableInvalid invalid:
                _notifications.Post(
                    _localization[L10n.PathVarErrorTitle],
                    invalid.Reason,
                    NotificationSeverity.Warning);
                return false;
            default:
                return false;
        }
    }

    public ValueTask DisposeAsync()
    {
        _subscriptions.Dispose();
        return ValueTask.CompletedTask;
    }
}
