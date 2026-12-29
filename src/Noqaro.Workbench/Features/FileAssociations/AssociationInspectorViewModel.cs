using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Jewel;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Collections;

namespace Noqaro.Workbench.Features.FileAssociations;

internal sealed partial class AssociationInspectorViewModel(
    EditorAssociations associations,
    ILocalization localization,
    Func<string, PatternAssociationEntry?> findEntry,
    Func<string, string, bool> isDuplicateOfAnotherPattern,
    Action<string> onRememberSelectedPattern,
    Action<string> onSelectAndRevealPattern) : ObservableObject, IDisposable
{
    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private EditorCatalogItem[] _catalog = [];
    private bool _syncingPickerSelection;
    private int _disposed;

    public ObservableCollection<EditorPickerItemViewModel> FilteredEditorPickerItems { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(ShowSelectedPatternInspector),
        nameof(ShowGroupOrEmptyInspector))]
    public partial bool IsCreatingNew { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HasSelectedPattern),
        nameof(ShowSelectedPatternInspector),
        nameof(ShowGroupOrEmptyInspector),
        nameof(SelectedPattern),
        nameof(SelectedPatternIcon),
        nameof(SelectedStatusBadge),
        nameof(SelectedIsCustomPattern),
        nameof(SelectedCanReset),
        nameof(SelectedCanRemove),
        nameof(SelectedResetButtonLabel))]
    [NotifyCanExecuteChangedFor(nameof(ResetSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveSelectedCommand))]
    public partial PatternRowViewModel? ActivePatternRow { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedEditorGroup))]
    public partial AssociationTreeNodeViewModel? ActiveGroupNode { get; private set; }

    [ObservableProperty]
    public partial string EditCustomPatternText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial OutlineKind EditPatternOutline { get; private set; }

    [ObservableProperty]
    public partial string? EditPatternValidationMessage { get; private set; }

    [ObservableProperty]
    public partial string NewPatternText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial OutlineKind NewPatternOutline { get; private set; }

    [ObservableProperty]
    public partial string? NewPatternValidationMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCommitCreate))]
    [NotifyCanExecuteChangedFor(nameof(CommitCreateCommand))]
    public partial EditorPickerItemViewModel? NewSelectedEditor { get; set; }

    [ObservableProperty]
    public partial string CommitCreateButtonLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string EditorPickerSearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditorPickerSearchPlaceholder { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial EditorPickerItemViewModel? SelectedAssignedEditor { get; set; }

    public bool HasSelectedPattern => ActivePatternRow is not null;
    public bool ShowSelectedPatternInspector => !IsCreatingNew && HasSelectedPattern;
    public bool ShowGroupOrEmptyInspector => !IsCreatingNew && !HasSelectedPattern;
    public bool HasSelectedEditorGroup => ActiveGroupNode is { GroupEditorId: not null };

    public string SelectedPattern => ActivePatternRow?.Pattern ?? string.Empty;
    public IconSource SelectedPatternIcon => ActivePatternRow?.Icon ?? ResourceIcons.DefaultFile;
    public AssociationStatusBadge SelectedStatusBadge => ActivePatternRow?.StatusBadge ?? default;
    public bool SelectedIsCustomPattern => ActivePatternRow?.Entry.IsCustomPattern ?? false;
    public bool SelectedCanReset => ActivePatternRow?.Entry.CanReset ?? false;
    public bool SelectedCanRemove => ActivePatternRow?.Entry.CanRemove ?? false;

    public string SelectedResetButtonLabel =>
        ActivePatternRow?.Entry is { WinningDefaultEditors.Length: > 1 }
            ? localization[L10n.FileAssocActionAskEveryTime]
            : localization[L10n.FileAssocActionReset];

    public bool CanCommitCreate
    {
        get
        {
            var trimmed = NewPatternText.Trim();
            return trimmed.Length > 0 && DocumentGlob.IsValid(trimmed) && NewSelectedEditor is not null;
        }
    }

    public void UpdateCatalog(EditorCatalogItem[] catalog)
    {
        _catalog = catalog;
        EditorPickerSearchPlaceholder = localization.Format(
            L10n.FileAssocEditorSearchPlaceholder,
            ("count", _catalog.Length));
    }

    public void ShowPattern(PatternRowViewModel? row)
    {
        ActiveGroupNode = null;
        ActivePatternRow = row;

        if (row is not null)
        {
            OnPropertyChanged(nameof(SelectedPattern));
            OnPropertyChanged(nameof(SelectedPatternIcon));
            OnPropertyChanged(nameof(SelectedStatusBadge));
            OnPropertyChanged(nameof(SelectedIsCustomPattern));
            OnPropertyChanged(nameof(SelectedCanReset));
            OnPropertyChanged(nameof(SelectedCanRemove));
            OnPropertyChanged(nameof(SelectedResetButtonLabel));
            ResetSelectedCommand.NotifyCanExecuteChanged();
            RemoveSelectedCommand.NotifyCanExecuteChanged();

            EditCustomPatternText = row.Pattern;
            EditPatternOutline = OutlineKind.None;
            EditPatternValidationMessage = null;
        }

        RebuildEditorPicker();
    }

    public void ShowGroup(AssociationTreeNodeViewModel group)
    {
        IsCreatingNew = false;
        ActivePatternRow = null;
        ActiveGroupNode = group;
    }

    public void RefreshForCreatingMode()
    {
        RebuildEditorPicker(NewSelectedEditor?.EditorId);
        UpdateNewPatternValidation();
    }

    public void BeginCreate(string initialPattern, EditorId? preferredEditorId)
    {
        EditorPickerSearchText = string.Empty;
        IsCreatingNew = true;
        NewPatternText = initialPattern;
        RebuildEditorPicker(preferredEditorId);
        UpdateNewPatternValidation();
        CommitCreateCommand.NotifyCanExecuteChanged();
    }

    partial void OnEditorPickerSearchTextChanged(string value) => RebuildEditorPicker();

    partial void OnSelectedAssignedEditorChanged(EditorPickerItemViewModel? value)
    {
        if (_syncingPickerSelection || IsCreatingNew || value is null || ActivePatternRow is not { } row)
            return;

        if (row.Entry.ResolvedEditor?.EditorId == value.EditorId)
            return;

        AssignEditorSerializedAsync(row.Pattern, value.EditorId).ObserveBackground();
    }

    partial void OnNewPatternTextChanged(string value)
    {
        UpdateNewPatternValidation();
        CommitCreateCommand.NotifyCanExecuteChanged();
    }

    partial void OnEditCustomPatternTextChanged(string value) => UpdateEditPatternValidation();

    [RelayCommand]
    private void StartCreateForSelectedGroup()
    {
        if (ActiveGroupNode?.GroupEditorId is { } editorId)
            BeginCreate(initialPattern: string.Empty, preferredEditorId: editorId);
    }

    [RelayCommand]
    private void CancelCreate()
    {
        IsCreatingNew = false;
        NewPatternText = string.Empty;
        NewPatternOutline = OutlineKind.None;
        NewPatternValidationMessage = null;
        RebuildEditorPicker();
    }

    [RelayCommand(CanExecute = nameof(CanCommitCreate))]
    private async Task CommitCreateAsync()
    {
        var pattern = NewPatternText.Trim();
        if (!DocumentGlob.IsValid(pattern) || NewSelectedEditor is not { } chosen)
            return;

        await _mutationGate.WaitAsync();
        try
        {
            IsCreatingNew = false;
            NewPatternText = string.Empty;
            NewPatternOutline = OutlineKind.None;
            NewPatternValidationMessage = null;

            await ApplyPatternEditorCoreAsync(pattern, chosen.EditorId);
            onSelectAndRevealPattern(pattern);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    [RelayCommand(CanExecute = nameof(SelectedCanReset))]
    private async Task ResetSelectedAsync()
    {
        if (ActivePatternRow is not { Entry.CanReset: true } row)
            return;

        await _mutationGate.WaitAsync();
        try
        {
            var pattern = row.Pattern;
            onRememberSelectedPattern(pattern);
            await associations.ApplyAsync(new RemoveEditorAssociation(pattern));
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    [RelayCommand(CanExecute = nameof(SelectedCanRemove))]
    private async Task RemoveSelectedAsync()
    {
        if (ActivePatternRow is not { Entry.CanRemove: true } row)
            return;

        await _mutationGate.WaitAsync();
        try
        {
            await associations.ApplyAsync(new RemoveEditorAssociation(row.Pattern));
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    [RelayCommand]
    private async Task CommitCustomPatternEditAsync() => await CommitCustomPatternRenameAsync();

    [RelayCommand]
    private void CancelCustomPatternEdit() => RevertCustomPatternRename();

    [RelayCommand]
    private async Task CommitOrRevertCustomPatternOnFocusLostAsync()
    {
        if (!await CommitCustomPatternRenameAsync())
            RevertCustomPatternRename();
    }

    internal async Task<bool> CommitCustomPatternRenameAsync()
    {
        await _mutationGate.WaitAsync();
        try
        {
            if (ActivePatternRow is not { Entry: { IsCustomPattern: true, UserRule: { } rule } } row)
                return false;

            var trimmed = EditCustomPatternText.Trim();
            if (string.Equals(trimmed, row.Pattern, StringComparison.Ordinal))
                return true;

            if (!DocumentGlob.IsValid(trimmed) || isDuplicateOfAnotherPattern(trimmed, row.Pattern))
                return false;

            await associations.ApplyAsync(new RenameEditorAssociation(
                row.Pattern,
                new EditorAssociationRule(trimmed, rule.EditorId)));
            onSelectAndRevealPattern(trimmed);
            return true;
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    internal void RevertCustomPatternRename()
    {
        if (ActivePatternRow is { } row)
        {
            EditCustomPatternText = row.Pattern;
            EditPatternOutline = OutlineKind.None;
            EditPatternValidationMessage = null;
        }
    }

    private async Task AssignEditorSerializedAsync(string pattern, EditorId editorId)
    {
        await _mutationGate.WaitAsync();
        try
        {
            onRememberSelectedPattern(pattern);
            await ApplyPatternEditorCoreAsync(pattern, editorId);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private Task ApplyPatternEditorCoreAsync(string pattern, EditorId editorId)
    {
        var existingEntry = findEntry(pattern);
        return existingEntry is { WinningDefaultEditors: [var soleDefault] } && soleDefault.EditorId == editorId
            ? associations.ApplyAsync(new RemoveEditorAssociation(pattern))
            : associations.ApplyAsync(new SetEditorAssociation(new EditorAssociationRule(pattern, editorId)));
    }

    private void RebuildEditorPicker(EditorId? preferredNewEditorId = null)
    {
        var query = EditorPickerSearchText.Trim();
        var activeEntry = !IsCreatingNew ? ActivePatternRow?.Entry : findEntry(NewPatternText.Trim());

        var declaredIds = activeEntry is not null
            ? activeEntry.DeclaredEditors.Select(static e => e.EditorId).ToHashSet()
            : [];
        var soleDefaultId = activeEntry is { WinningDefaultEditors: [var sole] } ? sole.EditorId : (EditorId?)null;

        var defaultBadge = localization[L10n.FileAssocEditorDefault];
        var supportedBadge = localization[L10n.FileAssocEditorSupported];

        var desired = _catalog
            .Where(ed => string.IsNullOrEmpty(query) ||
                         ed.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                         ed.ProviderSubtitle.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(ed => soleDefaultId == ed.EditorId)
            .ThenByDescending(ed => declaredIds.Contains(ed.EditorId))
            .ThenBy(static ed => ed.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(ed =>
            {
                var isNative = declaredIds.Contains(ed.EditorId);
                var isSoleDefault = soleDefaultId == ed.EditorId;
                return new EditorPickerItemViewModel(
                    ed,
                    isNative,
                    isSoleDefault,
                    isSoleDefault ? defaultBadge : (isNative ? supportedBadge : string.Empty));
            })
            .ToArray();

        _syncingPickerSelection = true;
        try
        {
            CollectionSync.Reconcile(FilteredEditorPickerItems, desired);

            if (IsCreatingNew)
            {
                var targetId = preferredNewEditorId ?? NewSelectedEditor?.EditorId;
                NewSelectedEditor = (targetId is { } id
                    ? FilteredEditorPickerItems.FirstOrDefault(i => i.EditorId == id)
                    : null) ?? FilteredEditorPickerItems.FirstOrDefault();
            }
            else if (ActivePatternRow?.Entry.ResolvedEditor is { } resolved)
            {
                SelectedAssignedEditor = FilteredEditorPickerItems.FirstOrDefault(i => i.EditorId == resolved.EditorId);
            }
            else
            {
                SelectedAssignedEditor = null;
            }
        }
        finally
        {
            _syncingPickerSelection = false;
        }
    }

    private void UpdateNewPatternValidation()
    {
        var trimmed = NewPatternText.Trim();
        if (trimmed.Length == 0)
        {
            NewPatternOutline = OutlineKind.None;
            NewPatternValidationMessage = null;
            CommitCreateButtonLabel = localization[L10n.FileAssocCommitAdd];
            return;
        }

        if (!DocumentGlob.IsValid(trimmed))
        {
            NewPatternOutline = OutlineKind.Error;
            NewPatternValidationMessage = localization[L10n.FileAssocValidationInvalidPattern];
            CommitCreateButtonLabel = localization[L10n.FileAssocCommitAdd];
            return;
        }

        if (findEntry(trimmed) is not null)
        {
            NewPatternOutline = OutlineKind.Warning;
            NewPatternValidationMessage = localization[L10n.FileAssocValidationWillUpdate];
            CommitCreateButtonLabel = localization[L10n.FileAssocCommitUpdate];
        }
        else
        {
            NewPatternOutline = OutlineKind.None;
            NewPatternValidationMessage = null;
            CommitCreateButtonLabel = localization[L10n.FileAssocCommitAdd];
        }

        RebuildEditorPicker(NewSelectedEditor?.EditorId);
    }

    private void UpdateEditPatternValidation()
    {
        if (ActivePatternRow is not { Entry.IsCustomPattern: true } row)
        {
            EditPatternOutline = OutlineKind.None;
            EditPatternValidationMessage = null;
            return;
        }

        var trimmed = EditCustomPatternText.Trim();
        if (string.Equals(trimmed, row.Pattern, StringComparison.Ordinal))
        {
            EditPatternOutline = OutlineKind.None;
            EditPatternValidationMessage = null;
        }
        else if (!DocumentGlob.IsValid(trimmed))
        {
            EditPatternOutline = OutlineKind.Error;
            EditPatternValidationMessage = localization[L10n.FileAssocValidationInvalidPattern];
        }
        else if (isDuplicateOfAnotherPattern(trimmed, row.Pattern))
        {
            EditPatternOutline = OutlineKind.Error;
            EditPatternValidationMessage = localization[L10n.FileAssocValidationDuplicatePattern];
        }
        else
        {
            EditPatternOutline = OutlineKind.None;
            EditPatternValidationMessage = null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _mutationGate.Dispose();
    }
}
