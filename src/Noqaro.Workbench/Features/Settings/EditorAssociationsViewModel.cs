using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Runtime;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Threading;

namespace Noqaro.Workbench.Features.Settings;

internal sealed record EditorOptionViewModel(EditorDescriptor Descriptor, string DisplayName)
{
    public EditorId EditorId => Descriptor.EditorId;
    public string Source => Descriptor.Source;
    public IconSource Icon => ResourceIcons.OrDefaultFile(Descriptor.Icon);
    public override string ToString() => $"{DisplayName} ({Source})";
}

internal sealed record ConflictQuickFixViewModel(
    string Pattern,
    EditorDescriptor Editor,
    string ButtonLabel,
    Func<string, EditorId, Task> ResolveAsync)
{
    public IRelayCommand ResolveCommand { get; } = new AsyncRelayCommand(() => ResolveAsync(Pattern, Editor.EditorId));
}

internal sealed partial class AssociationRowViewModel : ViewModelBase
{
    private readonly Func<EditorAssociationRule, string, Task<bool>>? _onPatternCommitted;
    private readonly Func<EditorAssociationRule, EditorId, Task>? _onEditorChanged;
    private readonly Func<EditorAssociationRule, int, Task>? _onPriorityChanged;
    private readonly Func<EditorAssociationRule, Task>? _onRemoveRule;
    private readonly Func<string, EditorId, Task>? _onOverrideRule;
    private bool _suppressCallbacks;

    internal AssociationRowViewModel(
        EditorAssociationRule rule,
        IReadOnlyList<EditorOptionViewModel> allEditors,
        string userSourceLabel,
        Func<EditorAssociationRule, string, Task<bool>> onPatternCommitted,
        Func<EditorAssociationRule, EditorId, Task> onEditorChanged,
        Func<EditorAssociationRule, int, Task> onPriorityChanged,
        Func<EditorAssociationRule, Task> onRemoveRule)
    {
        _onPatternCommitted = onPatternCommitted;
        _onEditorChanged = onEditorChanged;
        _onPriorityChanged = onPriorityChanged;
        _onRemoveRule = onRemoveRule;

        UserRule = rule;
        IsUserRule = true;
        Pattern = rule.Pattern;
        SourceText = userSourceLabel;
        AvailableEditors = allEditors;

        var matched = allEditors.FirstOrDefault(e => e.EditorId == rule.EditorId);
        EditorName = matched?.DisplayName ?? rule.EditorId.Value;
        Icon = matched?.Icon ?? ResourceIcons.DefaultFile;

        _suppressCallbacks = true;
        EditablePattern = rule.Pattern;
        SelectedEditor = matched;
        EditablePriority = rule.Priority;
        _suppressCallbacks = false;
    }

    internal AssociationRowViewModel(
        EditorAssociationDescriptor association,
        EditorOptionViewModel editorOption,
        bool isConflict,
        string overrideLabel,
        Func<string, EditorId, Task> onOverrideRule)
    {
        _onOverrideRule = onOverrideRule;

        ExtensionAssociation = association;
        IsUserRule = false;
        Pattern = association.Pattern;
        EditorName = editorOption.DisplayName;
        Icon = editorOption.Icon;
        SourceText = association.Source;
        IsConflict = isConflict;
        OverrideLabel = overrideLabel;
        AvailableEditors = [];
    }

    public bool IsUserRule { get; }
    public bool IsExtensionRule => !IsUserRule;
    public EditorAssociationRule? UserRule { get; }
    public EditorAssociationDescriptor? ExtensionAssociation { get; }
    public string Pattern { get; }
    public string EditorName { get; }
    public IconSource Icon { get; }
    public string SourceText { get; }
    public bool IsConflict { get; }
    public string OverrideLabel { get; } = string.Empty;
    public IReadOnlyList<EditorOptionViewModel> AvailableEditors { get; }

    [ObservableProperty]
    public partial string EditablePattern { get; set; } = string.Empty;

    [ObservableProperty]
    public partial EditorOptionViewModel? SelectedEditor { get; set; }

    [ObservableProperty]
    public partial decimal? EditablePriority { get; set; }

    partial void OnSelectedEditorChanged(EditorOptionViewModel? value)
    {
        if (_suppressCallbacks || UserRule is null || value is null || value.EditorId == UserRule.EditorId)
            return;

        _onEditorChanged?.Invoke(UserRule, value.EditorId).ObserveBackground();
    }

    partial void OnEditablePriorityChanged(decimal? value)
    {
        if (_suppressCallbacks || UserRule is null || value is null)
            return;

        var priority = (int)decimal.Truncate(value.Value);
        if (priority != UserRule.Priority && _onPriorityChanged is not null)
            _onPriorityChanged(UserRule, priority).ObserveBackground();
    }

    internal async Task CommitPatternEditAsync()
    {
        if (UserRule is null || _onPatternCommitted is null)
            return;

        var trimmed = EditablePattern.Trim();
        if (string.Equals(trimmed, UserRule.Pattern, StringComparison.Ordinal))
            return;

        if (!await _onPatternCommitted(UserRule, trimmed))
            RevertPatternEdit();
    }

    internal void RevertPatternEdit()
    {
        if (UserRule is not null)
            EditablePattern = UserRule.Pattern;
    }

    [RelayCommand]
    private async Task RemoveRuleAsync()
    {
        if (UserRule is not null && _onRemoveRule is not null)
            await _onRemoveRule(UserRule);
    }

    [RelayCommand]
    private async Task OverrideRuleAsync()
    {
        if (ExtensionAssociation is not null && _onOverrideRule is not null)
            await _onOverrideRule(ExtensionAssociation.Pattern, ExtensionAssociation.EditorId);
    }
}

internal sealed partial class EditorAssociationsViewModel : ViewModelBase, ISettingsPage, IDisposable
{
    private readonly EditorAssociations _associations;
    private readonly EditorResolver _resolver;
    private readonly ILocalization _localization;
    private readonly IDisposable _associationsSub;
    private readonly IDisposable _contributionsSub;

    public EditorAssociationsViewModel(
        EditorAssociations associations,
        EditorResolver resolver,
        ILocalization localization,
        ContributionRegistry contributions,
        IUiDispatcher ui)
        : base(localization, ui)
    {
        _associations = associations;
        _resolver = resolver;
        _localization = localization;

        _associationsSub = _associations.Subscribe(() => ui.Post(Rebuild));
        _contributionsSub = contributions.Subscribe(_ => ui.Post(Rebuild), emitCurrent: false);
    }

    public ObservableCollection<AssociationRowViewModel> Rows { get; } = [];
    public ObservableCollection<EditorOptionViewModel> EditorOptions { get; } = [];
    public ObservableCollection<ConflictQuickFixViewModel> PreviewQuickFixes { get; } = [];

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int SelectedFilterIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMatchPreview))]
    [NotifyPropertyChangedFor(nameof(HasInfoPreview))]
    [NotifyPropertyChangedFor(nameof(HasConflictPreview))]
    public partial AssociationMatchPreview? MatchPreview { get; private set; }

    [ObservableProperty]
    public partial string NewPatternText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial EditorOptionViewModel? NewEditor { get; set; }

    [ObservableProperty]
    public partial decimal? NewPriority { get; set; } = 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; private set; }

    [ObservableProperty]
    public partial string AllTabLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string UserTabLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ExtensionTabLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ConflictsTabLabel { get; private set; } = string.Empty;

    public bool HasMatchPreview => MatchPreview is not null;
    public bool HasInfoPreview => MatchPreview is { IsConflict: false };
    public bool HasConflictPreview => MatchPreview is { IsConflict: true };
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    partial void OnFilterTextChanged(string value)
    {
        UpdateMatchPreview();
        RebuildRowsOnly();
    }

    partial void OnSelectedFilterIndexChanged(int value) => RebuildRowsOnly();

    protected override void OnLocaleChanged() => Rebuild();

    [RelayCommand]
    private async Task AddRuleAsync()
    {
        ErrorMessage = null;
        var pattern = NewPatternText.Trim();
        if (string.IsNullOrWhiteSpace(pattern) || !DocumentGlob.IsValid(pattern))
        {
            ErrorMessage = _localization[L10n.FileTypesErrorInvalidPattern];
            return;
        }

        if (NewEditor is null)
        {
            ErrorMessage = _localization[L10n.FileTypesErrorSelectEditor];
            return;
        }

        var priority = (int)decimal.Truncate(NewPriority ?? 0m);
        var rule = new EditorAssociationRule(pattern, NewEditor.EditorId, priority);
        await _associations.ApplyAsync(new AddEditorAssociation(rule));
        NewPatternText = string.Empty;
        NewPriority = 0;
    }

    private async Task CreateOverrideRuleAsync(string pattern, EditorId editorId)
    {
        ErrorMessage = null;
        var existing = _associations.Rules.FirstOrDefault(r =>
            string.Equals(r.Pattern, pattern, DocumentGlob.PathComparison));
        var rule = new EditorAssociationRule(pattern, editorId, existing?.Priority ?? 10);

        if (existing is not null)
            await _associations.ApplyAsync(new ReplaceEditorAssociation(existing, rule));
        else
            await _associations.ApplyAsync(new AddEditorAssociation(rule));
    }

    private async Task<bool> CommitPatternEditAsync(EditorAssociationRule original, string newPattern)
    {
        if (!DocumentGlob.IsValid(newPattern))
        {
            ErrorMessage = _localization[L10n.FileTypesErrorInvalidPattern];
            return false;
        }

        ErrorMessage = null;
        await _associations.ApplyAsync(new ReplaceEditorAssociation(original, original with { Pattern = newPattern }));
        return true;
    }

    private async Task UpdateRuleEditorAsync(EditorAssociationRule original, EditorId editorId)
    {
        ErrorMessage = null;
        await _associations.ApplyAsync(new ReplaceEditorAssociation(original, original with { EditorId = editorId }));
    }

    private async Task UpdateRulePriorityAsync(EditorAssociationRule original, int priority)
    {
        ErrorMessage = null;
        await _associations.ApplyAsync(new ReplaceEditorAssociation(original, original with { Priority = priority }));
    }

    private async Task RemoveRuleAsync(EditorAssociationRule rule)
    {
        ErrorMessage = null;
        await _associations.ApplyAsync(new RemoveEditorAssociation(rule));
    }

    private void Rebuild()
    {
        var previousSelectedEditorId = NewEditor?.EditorId;
        EditorOptions.Clear();
        foreach (var ed in _resolver.GetEditors())
            EditorOptions.Add(new EditorOptionViewModel(ed, _localization[ed.EditorName]));

        NewEditor = previousSelectedEditorId is { } id
            ? EditorOptions.FirstOrDefault(o => o.EditorId == id) ?? EditorOptions.FirstOrDefault()
            : EditorOptions.FirstOrDefault();

        UpdateMatchPreview();
        RebuildRowsOnly();
    }

    private void UpdateMatchPreview()
    {
        PreviewQuickFixes.Clear();
        var trimmed = FilterText.Trim();
        if (string.IsNullOrEmpty(trimmed) || (!trimmed.Contains('.') && !trimmed.Contains('/')))
        {
            MatchPreview = null;
            return;
        }

        var preview = _resolver.ResolveSamplePath(trimmed);
        MatchPreview = preview;

        if (preview.IsConflict && !string.IsNullOrWhiteSpace(preview.MatchedPattern))
        {
            foreach (var ed in preview.ConflictingEditors)
            {
                PreviewQuickFixes.Add(new ConflictQuickFixViewModel(
                    preview.MatchedPattern,
                    ed,
                    _localization[ed.EditorName],
                    CreateOverrideRuleAsync));
            }
        }
    }

    private void RebuildRowsOnly()
    {
        var allEditors = EditorOptions.ToArray();
        var editorMap = allEditors.ToDictionary(e => e.EditorId);
        var userRules = _associations.Rules;
        var extAssocs = _resolver.GetExtensionAssociations();

        var pathComparer = StringComparer.FromComparison(DocumentGlob.PathComparison);
        var userPatterns = new HashSet<string>(
            userRules.Select(r => r.Pattern),
            pathComparer);

        var extPatternCounts = new Dictionary<string, int>(pathComparer);
        foreach (var assoc in extAssocs)
        {
            if (!editorMap.ContainsKey(assoc.EditorId))
                continue;

            extPatternCounts[assoc.Pattern] = extPatternCounts.GetValueOrDefault(assoc.Pattern) + 1;
        }

        var userLabel = _localization[L10n.FileTypesSourceUser];
        var preferLabel = _localization[L10n.FileTypesActionPrefer];
        var overrideLabel = _localization[L10n.FileTypesActionOverride];

        var allRows = new List<AssociationRowViewModel>(userRules.Length + extAssocs.Length);

        foreach (var rule in userRules
            .OrderByDescending(r => r.Priority)
            .ThenByDescending(r => DocumentGlob.GetSpecificity(r.Pattern))
            .ThenBy(r => r.Pattern, StringComparer.OrdinalIgnoreCase))
        {
            allRows.Add(new AssociationRowViewModel(
                rule,
                allEditors,
                userLabel,
                CommitPatternEditAsync,
                UpdateRuleEditorAsync,
                UpdateRulePriorityAsync,
                RemoveRuleAsync));
        }

        foreach (var assoc in extAssocs
            .OrderByDescending(a => DocumentGlob.GetSpecificity(a.Pattern))
            .ThenBy(a => a.Pattern, StringComparer.OrdinalIgnoreCase))
        {
            if (!editorMap.TryGetValue(assoc.EditorId, out var option))
                continue;

            var isConflict = !userPatterns.Contains(assoc.Pattern) &&
                             extPatternCounts.GetValueOrDefault(assoc.Pattern) > 1;
            allRows.Add(new AssociationRowViewModel(
                assoc,
                option,
                isConflict,
                isConflict ? preferLabel : overrideLabel,
                CreateOverrideRuleAsync));
        }

        var userCount = userRules.Length;
        var extCount = allRows.Count - userCount;
        var conflictCount = allRows.Count(r => r.IsConflict);

        AllTabLabel = $"{_localization[L10n.FileTypesFilterAll]} ({allRows.Count})";
        UserTabLabel = $"{_localization[L10n.FileTypesFilterUser]} ({userCount})";
        ExtensionTabLabel = $"{_localization[L10n.FileTypesFilterExtension]} ({extCount})";
        ConflictsTabLabel = $"{_localization[L10n.FileTypesFilterConflicts]} ({conflictCount})";

        var query = FilterText.Trim();
        Rows.Clear();
        foreach (var row in allRows)
        {
            if (SelectedFilterIndex == 1 && !row.IsUserRule) continue;
            if (SelectedFilterIndex == 2 && !row.IsExtensionRule) continue;
            if (SelectedFilterIndex == 3 && !row.IsConflict) continue;

            if (!string.IsNullOrEmpty(query))
            {
                var hit = row.Pattern.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          row.EditorName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          row.SourceText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          (DocumentGlob.IsValid(row.Pattern) && new DocumentGlob(row.Pattern).MatchesSamplePath(query));
                if (!hit)
                    continue;
            }

            Rows.Add(row);
        }
    }

    public void Dispose()
    {
        _associationsSub.Dispose();
        _contributionsSub.Dispose();
    }
}
