using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Collections;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench.Features.FileAssociations;

internal sealed partial class FileAssociationsViewModel : ViewModelBase, IViewTab, IDisposable
{
    private const string ConflictGroupKey = "__conflicts__";
    private const string UnavailableGroupKey = "__unavailable__";

    private readonly EditorAssociations _associations;
    private readonly EditorResolver _resolver;
    private readonly ContributionRegistry _contributions;
    private readonly ILocalization _localization;
    private readonly IDialogs? _dialogs;
    private readonly Dictionary<string, PatternRowViewModel> _rowCache;
    private readonly Dictionary<string, AssociationTreeNodeViewModel> _groupCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AssociationTreeNodeViewModel> _leafCache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedGroupKeys = new(StringComparer.Ordinal);
    private DisposableBag _disposables;

    private ContributionSnapshot? _lastBuiltSnapshot;
    private EditorAssociationRule[]? _lastBuiltRulesArray;
    private CultureInfo? _lastBuiltCulture;
    private EditorCatalogItem[] _allEditors = [];
    private Dictionary<EditorId, EditorCatalogItem> _editorsById = [];
    private ImmutableArray<PatternAssociationEntry> _allEntries = [];
    private string? _selectedPatternKey;
    private bool _reconcilingViewState;
    private int _disposed;

    public FileAssociationsViewModel(
        EditorAssociations associations,
        EditorResolver resolver,
        ILocalization localization,
        ContributionRegistry contributions,
        IUiDispatcher? ui = null,
        IDialogs? dialogs = null)
        : base(localization, ui ?? ImmediateUiDispatcher.Instance)
    {
        _associations = associations;
        _resolver = resolver;
        _contributions = contributions;
        _localization = localization;
        _dialogs = dialogs;
        _rowCache = new Dictionary<string, PatternRowViewModel>(
            StringComparer.FromComparison(DocumentGlob.PathComparison));

        Inspector = new AssociationInspectorViewModel(
            associations,
            localization,
            FindEntry,
            IsDuplicateOfAnotherPattern,
            pattern => _selectedPatternKey = pattern,
            EnsurePatternVisible);

        PathTester = new AssociationPathTesterViewModel(
            resolver,
            localization,
            LocatePatternFromTester,
            QuickCreateFromTester);

        var dispatcher = ui ?? ImmediateUiDispatcher.Instance;
        void DispatchRebuild()
        {
            if (dispatcher.CheckAccess())
                RebuildIfInputsChanged();
            else
                dispatcher.Post(RebuildIfInputsChanged);
        }

        _associations.RulesProperty.Skip(1).Subscribe(_ => DispatchRebuild()).AddTo(ref _disposables);
        contributions.Subscribe(_ => DispatchRebuild(), emitCurrent: false).AddTo(ref _disposables);

        RebuildAll();
    }

    public AssociationInspectorViewModel Inspector { get; }
    public AssociationPathTesterViewModel PathTester { get; }

    public ObservableCollection<FilterOption<AssociationSourceFilter>> SourceFilterOptions { get; } = [];
    public ObservableCollection<FilterOption<EditorId?>> EditorFilterOptions { get; } = [];
    public ObservableCollection<PatternRowViewModel> FlatRows { get; } = [];
    public ObservableCollection<AssociationTreeNodeViewModel> GroupNodes { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFlatMode))]
    public partial bool IsGroupedByEditor { get; set; }

    public bool IsFlatMode => !IsGroupedByEditor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedStatusIndex), nameof(HasActiveFilters))]
    public partial AssociationStatusFilter SelectedStatusFilter { get; set; }

    public int SelectedStatusIndex
    {
        get => (int)SelectedStatusFilter;
        set
        {
            var next = Enum.IsDefined((AssociationStatusFilter)value)
                ? (AssociationStatusFilter)value
                : AssociationStatusFilter.All;
            SelectedStatusFilter = next;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial FilterOption<AssociationSourceFilter>? SelectedSourceFilter { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial FilterOption<EditorId?>? SelectedEditorFilter { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial string FilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AllSegmentLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string CustomSegmentLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ConflictsSegmentLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetAllCommand))]
    public partial bool HasCustomizations { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(ShowFilteredEmptyState), nameof(ShowTrulyEmptyState))]
    public partial bool HasVisibleRows { get; private set; }

    [ObservableProperty]
    public partial PatternRowViewModel? SelectedFlatRow { get; set; }

    [ObservableProperty]
    public partial AssociationTreeNodeViewModel? SelectedTreeNode { get; set; }

    public bool HasActiveFilters =>
        SelectedStatusFilter != AssociationStatusFilter.All ||
        (SelectedSourceFilter is { Value.IsAll: false }) ||
        SelectedEditorFilter?.Value is not null ||
        !string.IsNullOrWhiteSpace(FilterText);

    public bool IsEmpty => !HasVisibleRows;
    public bool ShowFilteredEmptyState => IsEmpty && !_allEntries.IsEmpty;
    public bool ShowTrulyEmptyState => IsEmpty && _allEntries.IsEmpty;

    protected override void OnLocaleChanged() => RebuildAll();

    partial void OnIsGroupedByEditorChanged(bool value)
    {
        SyncViewSelectionFromPatternKey();
        ExpandAllCommand.NotifyCanExecuteChanged();
        CollapseAllCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedStatusFilterChanged(AssociationStatusFilter value)
    {
        if (!_reconcilingViewState)
            RebuildVisibleRows();
    }

    partial void OnSelectedSourceFilterChanged(FilterOption<AssociationSourceFilter>? value)
    {
        if (!_reconcilingViewState)
            RebuildVisibleRows();
    }

    partial void OnSelectedEditorFilterChanged(FilterOption<EditorId?>? value)
    {
        if (!_reconcilingViewState)
            RebuildVisibleRows();
    }

    partial void OnFilterTextChanged(string value)
    {
        if (!_reconcilingViewState)
            RebuildVisibleRows();
    }

    partial void OnSelectedFlatRowChanged(PatternRowViewModel? value)
    {
        if (_reconcilingViewState || !IsFlatMode)
            return;

        if (value is not null)
        {
            _selectedPatternKey = value.Pattern;
            Inspector.ShowPattern(value);
        }
        else if (FlatRows.Count == 0)
        {
            Inspector.ShowPattern(null);
        }
    }

    partial void OnSelectedTreeNodeChanged(AssociationTreeNodeViewModel? value)
    {
        if (_reconcilingViewState || !IsGroupedByEditor)
            return;

        if (value is { Leaf: { } leaf })
        {
            _selectedPatternKey = leaf.Pattern;
            Inspector.ShowPattern(leaf);
        }
        else if (value is { IsGroup: true })
        {
            Inspector.ShowGroup(value);
        }
        else if (GroupNodes.Count == 0)
        {
            Inspector.ShowPattern(null);
        }
    }

    [RelayCommand]
    private void SetFlatMode() => IsGroupedByEditor = false;

    [RelayCommand]
    private void SetGroupedByEditor() => IsGroupedByEditor = true;

    [RelayCommand(CanExecute = nameof(IsGroupedByEditor))]
    private void ExpandAll()
    {
        _collapsedGroupKeys.Clear();
        foreach (var group in GroupNodes)
            group.IsExpanded = true;
    }

    [RelayCommand(CanExecute = nameof(IsGroupedByEditor))]
    private void CollapseAll()
    {
        foreach (var group in GroupNodes)
        {
            _collapsedGroupKeys.Add(group.GroupKey);
            group.IsExpanded = false;
        }
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _reconcilingViewState = true;
        try
        {
            SelectedStatusFilter = AssociationStatusFilter.All;
            SelectedSourceFilter = SourceFilterOptions.FirstOrDefault();
            SelectedEditorFilter = EditorFilterOptions.FirstOrDefault();
            FilterText = string.Empty;
        }
        finally
        {
            _reconcilingViewState = false;
        }

        OnPropertyChanged(nameof(HasActiveFilters));
        RebuildVisibleRows();
    }

    [RelayCommand]
    private void StartCreate() =>
        Inspector.BeginCreate(initialPattern: string.Empty, preferredEditorId: SelectedEditorFilter?.Value);

    [RelayCommand(CanExecute = nameof(HasCustomizations))]
    private async Task ResetAllAsync()
    {
        if (!HasCustomizations)
            return;

        if (_dialogs is not null)
        {
            var confirmed = await _dialogs.ConfirmAsync(
                _localization[L10n.FileAssocResetAllMessage],
                _localization[L10n.FileAssocResetAllTitle],
                confirmText: _localization[L10n.FileAssocResetAll],
                cancelText: _localization[L10n.CommonCancel]);
            if (!confirmed)
                return;
        }

        await _associations.ApplyAsync(ResetAllEditorAssociations.Instance);
    }

    private void LocatePatternFromTester(string pattern) => EnsurePatternVisible(pattern);

    private void QuickCreateFromTester(string suggestedPattern) =>
        Inspector.BeginCreate(initialPattern: suggestedPattern, preferredEditorId: SelectedEditorFilter?.Value);

    private void EnsurePatternVisible(string pattern)
    {
        _selectedPatternKey = pattern;
        RebuildIfInputsChanged();

        if (!FlatRows.Any(r => string.Equals(r.Pattern, pattern, DocumentGlob.PathComparison)) && HasActiveFilters)
            ClearFilters();
        else
            SyncViewSelectionFromPatternKey();
    }

    private void RebuildIfInputsChanged()
    {
        var snapshot = _contributions.Current;
        var rulesArray = ImmutableCollectionsMarshal.AsArray(_associations.Rules);
        var culture = _localization.Culture.CurrentValue;

        if (ReferenceEquals(_lastBuiltSnapshot, snapshot) &&
            ReferenceEquals(_lastBuiltRulesArray, rulesArray) &&
            Equals(_lastBuiltCulture, culture))
        {
            return;
        }

        RebuildAll();
    }

    private void RebuildAll()
    {
        _lastBuiltSnapshot = _contributions.Current;
        _lastBuiltRulesArray = ImmutableCollectionsMarshal.AsArray(_associations.Rules);
        _lastBuiltCulture = _localization.Culture.CurrentValue;

        BuildEditorCatalog();
        BuildDomainEntries();
        RebuildFilterDropdownOptions();
        RebuildVisibleRows();
        PathTester.Refresh();
    }

    private void BuildEditorCatalog()
    {
        var rawEditors = _resolver.GetEditors();

        var preliminary = rawEditors
            .Select(ed =>
            {
                var origin = ed.Origin;
                var displayName = _localization[ed.EditorName];
                var sourceFilter = origin.IsBuiltIn
                    ? AssociationSourceFilter.BuiltIn
                    : AssociationSourceFilter.Extension(origin.Owner);
                var sourceName = origin.FormatDisplayName(_localization, L10n.FileAssocSourceBuiltin);
                return (Descriptor: ed, DisplayName: displayName, SourceFilter: sourceFilter, SourceName: sourceName, IsBuiltIn: origin.IsBuiltIn);
            })
            .OrderBy(static x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static x => x.SourceName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        var nameCounts = preliminary
            .GroupBy(static x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToDictionary(static g => g.Key, static g => g.Count(), StringComparer.CurrentCultureIgnoreCase);

        _allEditors =
        [
            .. preliminary.Select(x =>
            {
                var filterLabel = nameCounts.GetValueOrDefault(x.DisplayName) > 1 && !x.IsBuiltIn
                    ? $"{x.DisplayName} · {x.SourceName}"
                    : x.DisplayName;
                return new EditorCatalogItem(
                    x.Descriptor,
                    x.DisplayName,
                    filterLabel,
                    x.SourceFilter,
                    x.SourceName,
                    x.IsBuiltIn,
                    ResourceIcons.OrDefaultFile(x.Descriptor.Icon));
            })
        ];

        _editorsById = _allEditors.ToDictionary(static e => e.EditorId);
        Inspector.UpdateCatalog(_allEditors);
    }

    private void BuildDomainEntries()
    {
        _allEntries = _resolver.GetPatternCatalog();
        HasCustomizations = !_associations.Rules.IsEmpty;

        var activeKeys = new HashSet<string>(
            _allEntries.Select(static e => e.Pattern),
            StringComparer.FromComparison(DocumentGlob.PathComparison));
        foreach (var staleKey in _rowCache.Keys.Where(k => !activeKeys.Contains(k)).ToArray())
            _rowCache.Remove(staleKey);

        var customCount = _allEntries.Count(static e => e.IsUserCustomized);
        var conflictCount = _allEntries.Count(static e => e.IsConflict);

        AllSegmentLabel = _localization.Format(L10n.FileAssocStatusAll, ("count", _allEntries.Length));
        CustomSegmentLabel = _localization.Format(L10n.FileAssocStatusCustom, ("count", customCount));
        ConflictsSegmentLabel = _localization.Format(L10n.FileAssocStatusConflicts, ("count", conflictCount));
    }

    private void RebuildFilterDropdownOptions()
    {
        var prevSource = SelectedSourceFilter?.Value ?? AssociationSourceFilter.All;
        var prevEditor = SelectedEditorFilter?.Value;

        var distinctSources = _allEditors
            .GroupBy(static e => e.SourceFilter)
            .Select(static g => (Filter: g.Key, Name: g.First().SourceDisplayName, IsBuiltIn: g.First().IsBuiltIn))
            .OrderByDescending(static s => s.IsBuiltIn)
            .ThenBy(static s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        var desiredSources = new List<FilterOption<AssociationSourceFilter>>(distinctSources.Length + 1)
        {
            new(AssociationSourceFilter.All, _localization.Format(L10n.FileAssocSourceAll, ("count", distinctSources.Length)))
        };
        foreach (var src in distinctSources)
            desiredSources.Add(new FilterOption<AssociationSourceFilter>(src.Filter, src.Name));

        var desiredEditors = new List<FilterOption<EditorId?>>(_allEditors.Length + 1)
        {
            new(null, _localization.Format(L10n.FileAssocEditorAll, ("count", _allEditors.Length)))
        };
        foreach (var ed in _allEditors)
            desiredEditors.Add(new FilterOption<EditorId?>(ed.EditorId, ed.FilterLabel));

        _reconcilingViewState = true;
        try
        {
            CollectionSync.Reconcile(SourceFilterOptions, desiredSources);
            SelectedSourceFilter = SourceFilterOptions.FirstOrDefault(o => o.Value == prevSource)
                ?? SourceFilterOptions[0];

            CollectionSync.Reconcile(EditorFilterOptions, desiredEditors);
            SelectedEditorFilter = EditorFilterOptions.FirstOrDefault(o => o.Value == prevEditor)
                ?? EditorFilterOptions[0];
        }
        finally
        {
            _reconcilingViewState = false;
        }
    }

    private void RebuildVisibleRows()
    {
        var statusFilter = SelectedStatusFilter;
        var sourceFilter = SelectedSourceFilter?.Value ?? AssociationSourceFilter.All;
        var editorId = SelectedEditorFilter?.Value;
        var queryTokens = FilterText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var filteredRows = new List<PatternRowViewModel>(_allEntries.Length);
        foreach (var entry in _allEntries)
        {
            if (statusFilter == AssociationStatusFilter.Customized && !entry.IsUserCustomized)
                continue;
            if (statusFilter == AssociationStatusFilter.Conflicts && !entry.IsConflict)
                continue;

            if (!sourceFilter.IsAll)
            {
                var matchesSource =
                    (entry.ResolvedEditor is { } res && sourceFilter.Matches(res.Origin)) ||
                    entry.DeclaredEditors.Any(e => sourceFilter.Matches(e.Origin));
                if (!matchesSource)
                    continue;
            }

            if (editorId is { } targetEditor)
            {
                var matchesEditor =
                    entry.ResolvedEditor?.EditorId == targetEditor ||
                    (entry.IsConflict && entry.WinningDefaultEditors.Any(e => e.EditorId == targetEditor));
                if (!matchesEditor)
                    continue;
            }

            var rowVm = GetOrUpdateRowViewModel(entry);
            if (queryTokens.Length > 0 && !MatchesQueryTokens(rowVm, queryTokens))
                continue;

            filteredRows.Add(rowVm);
        }

        _reconcilingViewState = true;
        try
        {
            CollectionSync.Reconcile(FlatRows, filteredRows);
            RebuildGroupedTree(filteredRows);
            HasVisibleRows = filteredRows.Count > 0;
            OnPropertyChanged(nameof(ShowFilteredEmptyState));
            OnPropertyChanged(nameof(ShowTrulyEmptyState));
        }
        finally
        {
            _reconcilingViewState = false;
        }

        SyncViewSelectionFromPatternKey();
    }

    private static bool MatchesQueryTokens(PatternRowViewModel row, string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (!row.Pattern.Contains(token, StringComparison.OrdinalIgnoreCase) &&
                !row.EditorSummary.Contains(token, StringComparison.OrdinalIgnoreCase) &&
                !row.SourceSummary.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private void RebuildGroupedTree(List<PatternRowViewModel> filteredRows)
    {
        var desiredGroups = new List<AssociationTreeNodeViewModel>();
        var activeLeafKeys = new HashSet<string>(StringComparer.Ordinal);

        void TrackExpansion(string groupKey, bool expanded)
        {
            if (expanded)
                _collapsedGroupKeys.Remove(groupKey);
            else
                _collapsedGroupKeys.Add(groupKey);
        }

        AssociationTreeNodeViewModel GetOrUpdateLeaf(string groupKey, PatternRowViewModel row, string detail)
        {
            var leafCacheKey = $"{groupKey}\0{row.Pattern}";
            activeLeafKeys.Add(leafCacheKey);
            if (_leafCache.TryGetValue(leafCacheKey, out var existing) && ReferenceEquals(existing.Leaf, row))
            {
                existing.UpdateLeaf(detail);
                return existing;
            }

            var created = new AssociationTreeNodeViewModel(row, detail);
            _leafCache[leafCacheKey] = created;
            return created;
        }

        AssociationTreeNodeViewModel GetOrUpdateGroup(
            string groupKey,
            EditorId? groupEditorId,
            string title,
            string subtitle,
            IconSource icon,
            bool isWarningTitle,
            IReadOnlyList<AssociationTreeNodeViewModel> children)
        {
            var isExpanded = !_collapsedGroupKeys.Contains(groupKey);
            if (_groupCache.TryGetValue(groupKey, out var existing))
            {
                existing.UpdateGroup(groupEditorId, title, subtitle, icon, isWarningTitle, isExpanded, children);
                return existing;
            }

            var created = AssociationTreeNodeViewModel.CreateGroup(
                groupKey,
                groupEditorId,
                title,
                subtitle,
                icon,
                isWarningTitle,
                isExpanded,
                children,
                TrackExpansion);
            _groupCache[groupKey] = created;
            return created;
        }

        var conflicts = filteredRows
            .Where(static r => r.Entry.IsConflict)
            .Select(r => GetOrUpdateLeaf(
                ConflictGroupKey,
                r,
                string.Join(" / ", r.Entry.WinningDefaultEditors.Select(e => _localization[e.EditorName]))))
            .ToArray();

        if (conflicts.Length > 0)
        {
            desiredGroups.Add(GetOrUpdateGroup(
                ConflictGroupKey,
                groupEditorId: null,
                title: _localization[L10n.FileAssocGroupConflicts],
                subtitle: string.Empty,
                icon: IntellijIcons.Status.Warning,
                isWarningTitle: true,
                children: conflicts));
        }

        var unavailable = filteredRows
            .Where(static r => r.Entry.IsUnavailable)
            .Select(r => GetOrUpdateLeaf(UnavailableGroupKey, r, _localization[L10n.FileAssocEditorUnavailable]))
            .ToArray();

        if (unavailable.Length > 0)
        {
            desiredGroups.Add(GetOrUpdateGroup(
                UnavailableGroupKey,
                groupEditorId: null,
                title: _localization[L10n.FileAssocGroupUnavailable],
                subtitle: string.Empty,
                icon: IntellijIcons.Status.Warning,
                isWarningTitle: true,
                children: unavailable));
        }

        var byEditor = filteredRows
            .Where(static r => r.Entry.ResolvedEditor is not null)
            .GroupBy(static r => r.Entry.ResolvedEditor!.EditorId)
            .Select(g => (CatalogItem: _editorsById.GetValueOrDefault(g.Key), Rows: g))
            .Where(static x => x.CatalogItem is not null)
            .OrderBy(static x => x.CatalogItem!.DisplayName, StringComparer.CurrentCultureIgnoreCase);

        foreach (var (ed, rows) in byEditor)
        {
            var groupKey = $"editor:{ed!.EditorId.Value}";
            var children = rows
                .OrderBy(static r => r.Pattern, StringComparer.OrdinalIgnoreCase)
                .Select(r => GetOrUpdateLeaf(groupKey, r, BuildLeafOriginDetail(r.Entry)))
                .ToArray();

            desiredGroups.Add(GetOrUpdateGroup(
                groupKey,
                ed.EditorId,
                ed.DisplayName,
                ed.ProviderSubtitle,
                ed.Icon,
                isWarningTitle: false,
                children: children));
        }

        foreach (var staleLeafKey in _leafCache.Keys.Where(k => !activeLeafKeys.Contains(k)).ToArray())
            _leafCache.Remove(staleLeafKey);

        CollectionSync.Reconcile(GroupNodes, desiredGroups);
    }

    private string BuildLeafOriginDetail(PatternAssociationEntry entry) =>
        entry.State.Value switch
        {
            CustomPatternAssociation => _localization[L10n.FileAssocDetailCustom],
            ModifiedPatternAssociation(_, _, _, var defaults) =>
                _localization.Format(
                    L10n.FileAssocDetailDefaultFrom,
                    ("editor", string.Join(" / ", defaults.Select(e => _localization[e.EditorName])))),
            _ => _localization[L10n.FileAssocDetailDefault]
        };

    private PatternRowViewModel GetOrUpdateRowViewModel(PatternAssociationEntry entry)
    {
        IconSource icon;
        string editorSummary;
        string sourceSummary;

        switch (entry.State.Value)
        {
            case ConflictingPatternAssociation(var conflicting, _):
                icon = IntellijIcons.Status.Warning;
                editorSummary = _localization.Format(L10n.FileAssocAskEveryTime, ("count", conflicting.Length));
                sourceSummary = string.Join(
                    " / ",
                    conflicting
                        .Select(e => e.Origin.FormatDisplayName(_localization, L10n.FileAssocSourceBuiltin))
                        .Distinct(StringComparer.CurrentCultureIgnoreCase));
                break;

            case UnavailablePatternAssociation:
                icon = IntellijIcons.Status.Warning;
                editorSummary = _localization[L10n.FileAssocEditorUnavailable];
                sourceSummary = "—";
                break;

            default:
                var resolved = entry.ResolvedEditor!;
                if (_editorsById.TryGetValue(resolved.EditorId, out var cat))
                {
                    icon = cat.Icon;
                    editorSummary = cat.DisplayName;
                    sourceSummary = cat.IsBuiltIn ? "—" : cat.SourceDisplayName;
                }
                else
                {
                    icon = ResourceIcons.OrDefaultFile(resolved.Icon);
                    editorSummary = _localization[resolved.EditorName];
                    sourceSummary = resolved.Origin.FormatProviderSubtitle(_localization) ?? "—";
                }
                break;
        }

        var badge = AssociationStatusBadge.FromState(entry.State, _localization);
        if (_rowCache.TryGetValue(entry.Pattern, out var existing))
        {
            existing.Update(entry, icon, editorSummary, sourceSummary, badge);
            return existing;
        }

        var created = new PatternRowViewModel(entry, icon, editorSummary, sourceSummary, badge);
        _rowCache[entry.Pattern] = created;
        return created;
    }

    private void SyncViewSelectionFromPatternKey()
    {
        var targetFlat = (_selectedPatternKey is not null
            ? FlatRows.FirstOrDefault(r => string.Equals(r.Pattern, _selectedPatternKey, DocumentGlob.PathComparison))
            : null) ?? FlatRows.FirstOrDefault();

        _reconcilingViewState = true;
        try
        {
            SelectedFlatRow = targetFlat;

            if (targetFlat is not null)
            {
                _selectedPatternKey = targetFlat.Pattern;
                AssociationTreeNodeViewModel? matchedTreeLeaf = null;
                foreach (var group in GroupNodes)
                {
                    var child = group.Children.FirstOrDefault(c =>
                        c.Leaf is not null &&
                        string.Equals(c.Leaf.Pattern, targetFlat.Pattern, DocumentGlob.PathComparison));
                    if (child is not null)
                    {
                        group.IsExpanded = true;
                        matchedTreeLeaf = child;
                        break;
                    }
                }

                SelectedTreeNode = matchedTreeLeaf;
            }
            else
            {
                SelectedTreeNode = null;
            }
        }
        finally
        {
            _reconcilingViewState = false;
        }

        if (!Inspector.IsCreatingNew)
            Inspector.ShowPattern(targetFlat);
        else
            Inspector.RefreshForCreatingMode();
    }

    private PatternAssociationEntry? FindEntry(string pattern) =>
        string.IsNullOrWhiteSpace(pattern)
            ? null
            : _allEntries.FirstOrDefault(e => string.Equals(e.Pattern, pattern.Trim(), DocumentGlob.PathComparison));

    private bool IsDuplicateOfAnotherPattern(string candidate, string currentPattern) =>
        _allEntries.Any(e =>
            string.Equals(e.Pattern, candidate, DocumentGlob.PathComparison) &&
            !string.Equals(e.Pattern, currentPattern, DocumentGlob.PathComparison));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _disposables.Dispose();
        Inspector.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
