using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Shell.Collections;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;
using R3;

namespace Noqaro.Workbench.Features.Keymap;

internal enum KeyBindingStatusFilter
{
    All,
    Bound,
    Unbound,
    Modified,
    Shared
}

internal sealed record ShortcutScopeOption(
    string? ScopeKey,
    CommandScope? Scope,
    string Title,
    string? SourceDetail,
    string? GroupHeader,
    IconSource Icon,
    int CommandCount,
    bool IsSelected);

internal sealed partial class KeymapStatusFilterChoiceViewModel(
    KeyBindingStatusFilter value,
    string label,
    bool isSelected,
    Action<KeyBindingStatusFilter> onSelect) : ObservableObject
{
    public KeyBindingStatusFilter Value { get; } = value;
    public string Label { get; } = label;

    [ObservableProperty]
    public partial bool IsSelected { get; internal set; } = isSelected;

    [RelayCommand]
    private void Select() => onSelect(Value);
}

internal sealed partial class KeymapScopeFilterChoiceViewModel(
    string? scopeKey,
    string title,
    string detailText,
    string? groupHeader,
    bool showGroupHeader,
    IconSource icon,
    bool isSelected,
    Action<string?> onSelect) : ObservableObject
{
    public string? ScopeKey { get; } = scopeKey;
    public string Title { get; } = title;
    public string DetailText { get; } = detailText;
    public bool HasDetail => !string.IsNullOrWhiteSpace(DetailText);
    public string GroupHeader { get; } = groupHeader ?? string.Empty;
    public bool ShowGroupHeader { get; } = showGroupHeader;
    public IconSource Icon { get; } = icon;

    [ObservableProperty]
    public partial bool IsSelected { get; internal set; } = isSelected;

    [RelayCommand]
    private void Select() => onSelect(ScopeKey);
}

internal sealed partial class SameKeyPeerViewModel(
    CommandId commandId,
    string commandTitle,
    string scopeTitle,
    IconSource icon,
    string relationLabel,
    Action<CommandId> onNavigate)
{
    public CommandId CommandId { get; } = commandId;
    public string CommandTitle { get; } = commandTitle;
    public string ScopeTitle { get; } = scopeTitle;
    public IconSource Icon { get; } = icon;
    public string RelationLabel { get; } = relationLabel;

    [RelayCommand]
    private void Navigate() => onNavigate(CommandId);
}

internal sealed partial class KeyBindingRowViewModel : ObservableObject
{
    private readonly Action<KeyBindingRowViewModel>? _onRecord;
    private readonly Func<KeyBindingRowViewModel, Task>? _onClear;
    private readonly Func<KeyBindingRowViewModel, Task>? _onReset;
    private readonly Func<KeyBindingRowViewModel, Task>? _onCopyId;
    private readonly Action<string>? _onToggleScopeFocus;
    private readonly string _userSourceLabel = string.Empty;
    private readonly string _defaultSourceLabel = string.Empty;
    private readonly string _unboundSourceLabel = string.Empty;

    internal static KeyBindingRowViewModel CreateGroup(
        string scopeKey,
        CommandScope scope,
        string title,
        string? originSubtitle,
        IconSource icon,
        IEnumerable<KeyBindingRowViewModel> children,
        bool isExpanded,
        string focusActionLabel,
        Action<string> onToggleScopeFocus)
    {
        var list = children.ToArray();
        return new KeyBindingRowViewModel(
            scopeKey: scopeKey,
            scope: scope,
            title: title,
            originSubtitle: originSubtitle,
            icon: icon,
            children: list,
            isExpanded: isExpanded,
            focusActionLabel: focusActionLabel,
            onToggleScopeFocus: onToggleScopeFocus);
    }

    private KeyBindingRowViewModel(
        string scopeKey,
        CommandScope scope,
        string title,
        string? originSubtitle,
        IconSource icon,
        IReadOnlyList<KeyBindingRowViewModel> children,
        bool isExpanded,
        string focusActionLabel,
        Action<string> onToggleScopeFocus)
    {
        IsGroup = true;
        ScopeKey = scopeKey;
        Scope = scope;
        ScopeTitle = title;
        Title = title;
        OriginSubtitle = originSubtitle ?? string.Empty;
        Icon = icon;
        Children = new ObservableCollection<KeyBindingRowViewModel>(children);
        CountText = children.Count.ToString();
        IsExpanded = isExpanded;
        FocusActionLabel = focusActionLabel;
        _onToggleScopeFocus = onToggleScopeFocus;
        IdText = string.Empty;
        Description = string.Empty;
        TooltipText = title;
        RecordingPrompt = string.Empty;
        SharedBadgeText = string.Empty;
        SharedTooltipText = string.Empty;
    }

    internal KeyBindingRowViewModel(
        CommandDescriptor command,
        string scopeKey,
        string scopeTitle,
        string title,
        string? description,
        string? gesture,
        string? defaultGesture,
        string userSourceLabel,
        string defaultSourceLabel,
        string unboundSourceLabel,
        string initialRecordingPrompt,
        string? sharedBadgeText,
        string? sharedTooltipText,
        Action<KeyBindingRowViewModel> onRecord,
        Func<KeyBindingRowViewModel, Task> onClear,
        Func<KeyBindingRowViewModel, Task> onReset,
        Func<KeyBindingRowViewModel, Task> onCopyId)
    {
        IsGroup = false;
        ScopeKey = scopeKey;
        Scope = command.Scope;
        ScopeTitle = scopeTitle;
        _onRecord = onRecord;
        _onClear = onClear;
        _onReset = onReset;
        _onCopyId = onCopyId;
        _userSourceLabel = userSourceLabel;
        _defaultSourceLabel = defaultSourceLabel;
        _unboundSourceLabel = unboundSourceLabel;
        Id = command.Id;
        IdText = command.Id.Value;
        Title = title;
        Description = description ?? string.Empty;
        TooltipText = string.IsNullOrWhiteSpace(description)
            ? $"{title}\nID: {IdText}"
            : $"{title}\n{description}\nID: {IdText}";
        Icon = command.Icon.Or(IntellijIcons.General.RunAnything);
        Gesture = gesture;
        DefaultGesture = defaultGesture;
        RecordingPrompt = initialRecordingPrompt;
        SharedBadgeText = sharedBadgeText ?? string.Empty;
        SharedTooltipText = sharedTooltipText ?? string.Empty;
        Children = [];
        CountText = string.Empty;
        OriginSubtitle = string.Empty;
        FocusActionLabel = string.Empty;
    }

    public bool IsGroup { get; }
    public bool IsLeaf => !IsGroup;
    public string ScopeKey { get; }
    public CommandScope Scope { get; }
    public string ScopeTitle { get; }
    public CommandId Id { get; }
    public string IdText { get; }
    public string Title { get; }
    public string Description { get; }
    public bool HasDescription => IsLeaf && !string.IsNullOrWhiteSpace(Description);
    public string OriginSubtitle { get; }
    public bool HasOriginSubtitle => IsGroup && !string.IsNullOrWhiteSpace(OriginSubtitle);
    public string TooltipText { get; }
    public IconSource Icon { get; }
    public string? DefaultGesture { get; }
    public string CountText { get; }
    public string FocusActionLabel { get; }
    public string SharedBadgeText { get; }
    public string SharedTooltipText { get; }
    public bool IsSharedAcrossScopes => IsLeaf && !string.IsNullOrEmpty(SharedBadgeText);
    public ObservableCollection<KeyBindingRowViewModel> Children { get; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGesture), nameof(ShowUnbound), nameof(ShowBadge), nameof(IsModified), nameof(ShowPlainSource), nameof(SourceLabel))]
    public partial string? Gesture { get; internal set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUnbound), nameof(ShowBadge))]
    public partial bool IsRecording { get; internal set; }

    [ObservableProperty]
    public partial string RecordingPrompt { get; internal set; }

    public bool HasGesture => IsLeaf && !string.IsNullOrWhiteSpace(Gesture);
    public bool ShowBadge => IsLeaf && !IsRecording && HasGesture;
    public bool ShowUnbound => IsLeaf && !IsRecording && !HasGesture;
    public bool IsModified => IsLeaf && !string.Equals(Gesture, DefaultGesture, StringComparison.Ordinal);
    public bool ShowPlainSource => IsLeaf && !IsModified;
    public string SourceLabel => IsGroup
        ? string.Empty
        : IsModified ? _userSourceLabel : HasGesture ? _defaultSourceLabel : _unboundSourceLabel;

    [RelayCommand]
    private void Record()
    {
        if (IsLeaf)
            _onRecord?.Invoke(this);
    }

    [RelayCommand]
    private Task Clear() => IsLeaf && _onClear is not null ? _onClear(this) : Task.CompletedTask;

    [RelayCommand]
    private Task Reset() => IsLeaf && _onReset is not null ? _onReset(this) : Task.CompletedTask;

    [RelayCommand]
    private Task CopyId() => IsLeaf && _onCopyId is not null ? _onCopyId(this) : Task.CompletedTask;

    [RelayCommand]
    private void ToggleScopeFocus()
    {
        if (IsGroup)
            _onToggleScopeFocus?.Invoke(ScopeKey);
    }
}

internal sealed partial class KeymapViewModel : ViewModelBase, IViewTab, IDisposable
{
    internal const string WorkbenchScopeKey = "workbench";

    private readonly KeyBindingService _keyBindings;
    private readonly ContributionRegistry _contributions;
    private readonly ILocalization _localization;
    private readonly IClipboard? _clipboard;
    private readonly IDialogs? _dialogs;
    private readonly ICommandTargetProvider? _targetProvider;
    private readonly WorkbenchTabHost? _tabHost;
    private readonly ProductIdentity? _product;
    private readonly IUiDispatcher _ui;
    private readonly ExtensionStateStore? _extensions;
    private readonly IDisposable _bindingsSubscription;
    private readonly IDisposable _contributionSubscription;
    private readonly IDisposable? _targetSubscription;
    private readonly IDisposable? _tabSubscription;
    private readonly HashSet<string> _collapsedScopeKeys = new(StringComparer.Ordinal);

    private IReadOnlyList<CommandDescriptor> _commands = [];
    private CommandId? _recordingCommandId;
    private KeyChord? _firstChord;
    private bool _pendingSingleChordBlocked;
    private int _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilterText), nameof(HasActiveFilters))]
    public partial string FilterText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusFilter), nameof(StatusFilterChipText), nameof(HasActiveFilters), nameof(HasPopoverFilters), nameof(ActivePopoverFilterCountText))]
    public partial FilterOption<KeyBindingStatusFilter>? SelectedStatusFilter { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScopeFilter), nameof(ScopeFilterChipText), nameof(HasActiveFilters), nameof(HasPopoverFilters), nameof(ActivePopoverFilterCountText))]
    public partial string? SelectedScopeKey { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyFilterButtonLabel))]
    public partial bool IsRecordingFilterKeys { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeyFilter), nameof(KeyFilterChipText), nameof(KeyFilterModeLabel), nameof(KeyFilterButtonLabel), nameof(HasActiveFilters))]
    public partial KeyChord? FilterKeyFirstChord { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeyFilter), nameof(KeyFilterChipText), nameof(CanToggleFilterKeyPrefixMode), nameof(KeyFilterButtonLabel), nameof(HasActiveFilters))]
    public partial KeyChord? FilterKeySecondChord { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyFilterChipText), nameof(KeyFilterModeLabel), nameof(KeyFilterButtonLabel))]
    public partial bool IsFilterKeyPrefixMode { get; private set; }

    [ObservableProperty]
    public partial bool IsInspectorVisible { get; set; } = true;

    [ObservableProperty]
    public partial bool HasModifiedBindings { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(SelectedRow),
        nameof(SelectedGroup),
        nameof(HasSelection),
        nameof(HasGroupSelection),
        nameof(CanClearSelected),
        nameof(CanResetSelected),
        nameof(CanCopySelectedId),
        nameof(ChangeButtonLabel),
        nameof(SelectedIcon),
        nameof(SelectedTitle),
        nameof(SelectedScopeTitle),
        nameof(SelectedSourceLabel),
        nameof(SelectedIsModified),
        nameof(SelectedDefaultHint),
        nameof(ShowSelectedDefaultHint),
        nameof(SelectedDescription),
        nameof(HasSelectedDescription),
        nameof(SelectedIdText),
        nameof(SelectedGesture),
        nameof(SelectedHasGesture),
        nameof(SelectedGroupOrigin),
        nameof(HasSelectedGroupOrigin),
        nameof(SelectedGroupCountText))]
    public partial KeyBindingRowViewModel? SelectedNode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangeButtonLabel), nameof(ShowRecordingFocusOutline), nameof(ShowRecordingErrorOutline))]
    public partial bool IsRecordingBinding { get; private set; }

    [ObservableProperty]
    public partial string RecordingCommandTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingChord), nameof(CanSavePendingChord))]
    [NotifyCanExecuteChangedFor(nameof(SavePendingChordCommand))]
    public partial string? PendingChordGesture { get; private set; }

    [ObservableProperty]
    public partial string RecordingHint { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(CanSavePendingChord), nameof(ShowRecordingFocusOutline), nameof(ShowRecordingErrorOutline))]
    [NotifyCanExecuteChangedFor(nameof(SavePendingChordCommand))]
    public partial string? ErrorMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCoexistenceInfo))]
    public partial string? CoexistenceInfoMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasRows { get; private set; }

    [ObservableProperty]
    public partial string ScopeButtonLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ExpandToggleLabel { get; private set; } = string.Empty;

    public KeymapViewModel(
        KeyBindingService keyBindings,
        ContributionRegistry contributions,
        ILocalization localization,
        IUiDispatcher? ui = null,
        IClipboard? clipboard = null,
        IDialogs? dialogs = null,
        ICommandTargetProvider? targetProvider = null,
        WorkbenchTabHost? tabHost = null,
        ProductIdentity? product = null,
        ExtensionStateStore? extensions = null)
        : base(localization, ui ?? ImmediateUiDispatcher.Instance)
    {
        _keyBindings = keyBindings;
        _contributions = contributions;
        _localization = localization;
        _clipboard = clipboard;
        _dialogs = dialogs;
        _targetProvider = targetProvider;
        _tabHost = tabHost;
        _product = product;
        _extensions = extensions;
        _ui = ui ?? ImmediateUiDispatcher.Instance;

        RecordingHint = _localization[L10n.ShortcutsHintInitial];
        RebuildStatusFilters();
        RebuildCommands(_contributions.Current);

        _bindingsSubscription = _keyBindings.Subscribe(_ => _ui.Post(Refresh), emitCurrent: false);
        _contributionSubscription = _contributions.Subscribe(
            snapshot => _ui.Post(() =>
            {
                RebuildCommands(snapshot);
                Refresh();
            }),
            emitCurrent: false);

        if (_targetProvider is not null)
        {
            _targetSubscription = _targetProvider.ActiveTargetChanged
                .Subscribe(_ => _ui.Post(RebuildScopeChoices));
        }

        if (_tabHost is not null)
        {
            _tabSubscription = _tabHost.ActiveTab.Skip(1)
                .Subscribe(_ => _ui.Post(RebuildScopeChoices));
        }

        Refresh();
    }

    protected override void OnLocaleChanged()
    {
        RebuildStatusFilters();
        RebuildCommands(_contributions.Current);
        if (!IsRecordingBinding)
            RecordingHint = _localization[L10n.ShortcutsHintInitial];
        OnPropertyChanged(nameof(KeyFilterButtonLabel));
        OnPropertyChanged(nameof(KeyFilterModeLabel));
        OnPropertyChanged(nameof(ScopeFilterChipText));
        OnPropertyChanged(nameof(StatusFilterChipText));
        OnPropertyChanged(nameof(ScopePickerPlaceholder));
        Refresh();
    }

    public ObservableCollection<FilterOption<KeyBindingStatusFilter>> StatusFilterOptions { get; } = [];
    public ObservableCollection<KeymapStatusFilterChoiceViewModel> StatusFilterChoices { get; } = [];
    public ObservableCollection<KeymapScopeFilterChoiceViewModel> ScopeFilterChoices { get; } = [];
    public ObservableCollection<KeyBindingRowViewModel> RootNodes { get; } = [];
    public ObservableCollection<KeyBindingRowViewModel> Rows { get; } = [];
    public ObservableCollection<SameKeyPeerViewModel> SameKeyPeers { get; } = [];

    public KeyBindingRowViewModel? SelectedRow
    {
        get => SelectedNode is { IsLeaf: true } leaf ? leaf : null;
        set => SelectedNode = value;
    }

    public KeyBindingRowViewModel? SelectedGroup => SelectedNode is { IsGroup: true } group ? group : null;

    public bool HasFilterText => !string.IsNullOrWhiteSpace(FilterText);
    public bool HasScopeFilter => !string.IsNullOrEmpty(SelectedScopeKey);
    public bool HasKeyFilter => FilterKeyFirstChord.HasValue;
    public bool CanToggleFilterKeyPrefixMode => FilterKeyFirstChord.HasValue && !FilterKeySecondChord.HasValue;
    public bool HasStatusFilter => SelectedStatusFilter is { Value: not KeyBindingStatusFilter.All };
    public bool HasPopoverFilters => HasStatusFilter || HasScopeFilter;
    public string ActivePopoverFilterCountText => ((HasStatusFilter ? 1 : 0) + (HasScopeFilter ? 1 : 0)).ToString();
    public bool HasActiveFilters => HasFilterText || HasScopeFilter || HasKeyFilter || HasStatusFilter;

    public string ScopePickerPlaceholder => _localization[L10n.ShortcutsScopePickerPlaceholder];

    public string ScopeFilterChipText =>
        SelectedScopeKey is { } key
            ? _localization.Format(L10n.ShortcutsChipView, ("name", ResolveScopeMetadata(_contributions.Current, ParseScopeKey(key)).Title))
            : string.Empty;

    public string StatusFilterChipText =>
        SelectedStatusFilter is { Value: not KeyBindingStatusFilter.All } opt
            ? _localization.Format(L10n.ShortcutsChipStatus, ("name", opt.Label))
            : string.Empty;

    public string KeyFilterChipText
    {
        get
        {
            if (FilterKeyFirstChord is not { } first)
                return string.Empty;

            if (FilterKeySecondChord is { } second)
                return new KeySequence(first, second).Format();

            return IsFilterKeyPrefixMode ? $"{first.Format()}, *" : first.Format();
        }
    }

    public string KeyFilterModeLabel =>
        IsFilterKeyPrefixMode
            ? _localization[L10n.ShortcutsKeyModePrefix]
            : _localization[L10n.ShortcutsKeyModeExact];

    public string KeyFilterButtonLabel =>
        IsRecordingFilterKeys
            ? _localization[L10n.ShortcutsKeyFilterListening]
            : _localization[L10n.ShortcutsKeyFilterButton];

    public bool HasSelection => SelectedRow is not null;
    public bool HasGroupSelection => SelectedGroup is not null;
    public bool CanClearSelected => SelectedRow is { HasGesture: true } && !IsRecordingBinding;
    public bool CanResetSelected => SelectedRow is { IsModified: true } && !IsRecordingBinding;
    public bool CanCopySelectedId => SelectedRow is not null && !IsRecordingBinding;
    public string ChangeButtonLabel => IsRecordingBinding ? _localization[L10n.CommonCancel] : _localization[L10n.KeymapActionRecord];
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasCoexistenceInfo => !string.IsNullOrWhiteSpace(CoexistenceInfoMessage) && !HasError;
    public bool ShowRecordingFocusOutline => IsRecordingBinding && !HasError;
    public bool ShowRecordingErrorOutline => IsRecordingBinding && HasError;
    public bool HasPendingChord => !string.IsNullOrWhiteSpace(PendingChordGesture);
    public bool CanSavePendingChord => HasPendingChord && !HasError && !_pendingSingleChordBlocked;
    public bool IsEmpty => !HasRows;
    public bool HasSameKeyPeers => SameKeyPeers.Count > 0;

    public IconSource SelectedIcon => SelectedNode?.Icon ?? IntellijIcons.General.Keyboard;
    public string SelectedTitle => SelectedNode?.Title ?? string.Empty;
    public string SelectedScopeTitle => SelectedRow?.ScopeTitle ?? string.Empty;
    public string SelectedSourceLabel => SelectedRow?.SourceLabel ?? string.Empty;
    public bool SelectedIsModified => SelectedRow?.IsModified ?? false;
    public bool ShowSelectedDefaultHint => SelectedRow is { IsModified: true };
    public string SelectedDefaultHint =>
        SelectedRow is { IsModified: true } row
            ? _localization.Format(
                L10n.KeymapDefaultBindingHint,
                ("gesture", string.IsNullOrWhiteSpace(row.DefaultGesture) ? _localization[L10n.ShortcutsSourceUnbound] : row.DefaultGesture))
            : string.Empty;
    public string SelectedDescription => SelectedRow?.Description ?? string.Empty;
    public bool HasSelectedDescription => SelectedRow is { HasDescription: true };
    public string SelectedIdText => SelectedRow?.IdText ?? string.Empty;
    public string? SelectedGesture => SelectedRow?.Gesture;
    public bool SelectedHasGesture => SelectedRow is { HasGesture: true };
    public string SelectedGroupOrigin => SelectedGroup?.OriginSubtitle ?? string.Empty;
    public bool HasSelectedGroupOrigin => SelectedGroup is { HasOriginSubtitle: true };
    public string SelectedGroupCountText => SelectedGroup?.CountText ?? string.Empty;

    private void RebuildStatusFilters()
    {
        var previous = SelectedStatusFilter?.Value ?? KeyBindingStatusFilter.All;
        StatusFilterOptions.Clear();
        StatusFilterOptions.Add(new FilterOption<KeyBindingStatusFilter>(KeyBindingStatusFilter.All, _localization[L10n.ShortcutsFilterAllStatus]));
        StatusFilterOptions.Add(new FilterOption<KeyBindingStatusFilter>(KeyBindingStatusFilter.Bound, _localization[L10n.ShortcutsFilterBound]));
        StatusFilterOptions.Add(new FilterOption<KeyBindingStatusFilter>(KeyBindingStatusFilter.Unbound, _localization[L10n.ShortcutsFilterUnbound]));
        StatusFilterOptions.Add(new FilterOption<KeyBindingStatusFilter>(KeyBindingStatusFilter.Modified, _localization[L10n.ShortcutsFilterModified]));
        StatusFilterOptions.Add(new FilterOption<KeyBindingStatusFilter>(KeyBindingStatusFilter.Shared, _localization[L10n.ShortcutsFilterShared]));

        StatusFilterChoices.Clear();
        foreach (var opt in StatusFilterOptions)
        {
            StatusFilterChoices.Add(new KeymapStatusFilterChoiceViewModel(
                opt.Value,
                opt.Label,
                opt.Value == previous,
                SelectStatusFilter));
        }

        SelectedStatusFilter = StatusFilterOptions.FirstOrDefault(o => o.Value == previous) ?? StatusFilterOptions[0];
    }

    private void SelectStatusFilter(KeyBindingStatusFilter status)
    {
        SelectedStatusFilter = StatusFilterOptions.FirstOrDefault(o => o.Value == status) ?? StatusFilterOptions[0];
    }

    private void RebuildScopeChoices()
    {
        var raw = BuildScopePickerOptions();
        ScopeFilterChoices.Clear();
        string? lastGroup = null;
        foreach (var opt in raw)
        {
            var showGroup = !string.IsNullOrWhiteSpace(opt.GroupHeader) &&
                            !string.Equals(opt.GroupHeader, lastGroup, StringComparison.Ordinal);
            if (!string.IsNullOrWhiteSpace(opt.GroupHeader))
                lastGroup = opt.GroupHeader;

            var detail = string.IsNullOrWhiteSpace(opt.SourceDetail)
                ? opt.CommandCount.ToString()
                : $"{opt.SourceDetail} · {opt.CommandCount}";

            ScopeFilterChoices.Add(new KeymapScopeFilterChoiceViewModel(
                opt.ScopeKey,
                opt.Title,
                detail,
                opt.GroupHeader,
                showGroup,
                opt.Icon,
                opt.IsSelected,
                SelectScopeKey));
        }
    }

    private string ResolveText(ScopedLocalizationKey? key, string fallback) =>
        key is { IsInitialized: true } k ? _localization[k] : fallback;

    private string ResolveOwnerSubtitle(ExtensionId owner) =>
        owner == HostContract.WorkbenchOwner
            ? (_product?.DisplayName ?? "Noqaro")
            : (_extensions?.ResolveDisplayName(owner, _localization) ?? owner.Value);

    private void RebuildCommands(ContributionSnapshot snapshot)
    {
        _commands =
        [
            .. snapshot.Commands
                .OrderBy(c => c.Order)
                .ThenBy(c => ResolveText(c.Title, c.Id.Value), StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Id.Value, StringComparer.Ordinal)
        ];
    }

    partial void OnFilterTextChanged(string value) => Refresh();

    partial void OnSelectedStatusFilterChanged(FilterOption<KeyBindingStatusFilter>? value)
    {
        var selected = value?.Value ?? KeyBindingStatusFilter.All;
        foreach (var choice in StatusFilterChoices)
            choice.IsSelected = choice.Value == selected;
        Refresh();
    }

    partial void OnSelectedScopeKeyChanged(string? value)
    {
        if (!string.IsNullOrEmpty(value))
            _collapsedScopeKeys.Remove(value);
        Refresh();
    }

    partial void OnIsRecordingFilterKeysChanged(bool value)
    {
        if (value)
            CancelRecording();
    }

    partial void OnSelectedNodeChanged(KeyBindingRowViewModel? oldValue, KeyBindingRowViewModel? newValue)
    {
        if (IsRecordingBinding && newValue?.Id != _recordingCommandId)
            CancelRecording();

        RefreshInspectorContext();
    }

    private CommandScope ResolveContextActiveScope()
    {
        var active = _targetProvider?.ActiveScope ?? CommandScope.Workbench;
        if (active != CommandScope.Workbench &&
            active != new ViewTabCommandScope(KnownWorkbenchIds.ViewTabs.Keymap))
        {
            return active;
        }

        if (_tabHost is not null)
        {
            foreach (var tab in _tabHost.GetMruTabs())
            {
                var tabScope = tab switch
                {
                    DocumentTab docTab => new EditorCommandScope(docTab.EditorId),
                    ViewTabItem viewTab when viewTab.Id != KnownWorkbenchIds.ViewTabs.Keymap => new ViewTabCommandScope(viewTab.Id),
                    _ => CommandScope.Workbench
                };

                if (tabScope != CommandScope.Workbench)
                    return tabScope;
            }
        }

        return CommandScope.Workbench;
    }

    internal IReadOnlyList<ShortcutScopeOption> BuildScopePickerOptions()
    {
        var snapshot = _contributions.Current;
        var countsByScope = _commands
            .GroupBy(c => FormatScopeKey(c.Scope), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var options = new List<ShortcutScopeOption>
        {
            new(
                ScopeKey: null,
                Scope: null,
                Title: _localization[L10n.ShortcutsScopeAllOption],
                SourceDetail: null,
                GroupHeader: null,
                Icon: IntellijIcons.General.Groups,
                CommandCount: _commands.Count,
                IsSelected: string.IsNullOrEmpty(SelectedScopeKey))
        };

        var activeScope = ResolveContextActiveScope();
        var activeKey = activeScope != CommandScope.Workbench ? FormatScopeKey(activeScope) : null;
        if (activeKey is not null && countsByScope.TryGetValue(activeKey, out var activeCount))
        {
            var activeMeta = ResolveScopeMetadata(snapshot, activeScope);
            options.Add(new ShortcutScopeOption(
                ScopeKey: activeKey,
                Scope: activeScope,
                Title: activeMeta.Title,
                SourceDetail: activeMeta.OriginSubtitle,
                GroupHeader: _localization[L10n.ShortcutsScopeCurrent],
                Icon: activeMeta.Icon,
                CommandCount: activeCount,
                IsSelected: string.Equals(SelectedScopeKey, activeKey, StringComparison.Ordinal)));
        }

        var distinctScopes = EnumerateOrderedScopes(snapshot);
        foreach (var scope in distinctScopes)
        {
            var key = FormatScopeKey(scope);
            if (!countsByScope.TryGetValue(key, out var count) || count == 0)
                continue;

            var meta = ResolveScopeMetadata(snapshot, scope);
            var groupHeader = meta.IsBuiltIn
                ? _localization[L10n.ShortcutsScopeBuiltin]
                : _localization[L10n.ShortcutsScopeExtensions];

            options.Add(new ShortcutScopeOption(
                ScopeKey: key,
                Scope: scope,
                Title: meta.Title,
                SourceDetail: meta.IsBuiltIn ? null : meta.OriginSubtitle,
                GroupHeader: groupHeader,
                Icon: meta.Icon,
                CommandCount: count,
                IsSelected: string.Equals(SelectedScopeKey, key, StringComparison.Ordinal)));
        }

        return options;
    }

    internal void SelectScopeKey(string? scopeKey) =>
        SelectedScopeKey = string.IsNullOrWhiteSpace(scopeKey) ? null : scopeKey;

    internal void SelectCommandById(CommandId commandId)
    {
        var existing = Rows.FirstOrDefault(r => r.Id == commandId);
        if (existing is null && HasActiveFilters)
        {
            ClearFilters();
            existing = Rows.FirstOrDefault(r => r.Id == commandId);
        }

        if (existing is null)
            return;

        foreach (var group in RootNodes)
        {
            if (string.Equals(group.ScopeKey, existing.ScopeKey, StringComparison.Ordinal))
            {
                group.IsExpanded = true;
                _collapsedScopeKeys.Remove(group.ScopeKey);
                break;
            }
        }

        SelectedNode = existing;
    }

    [RelayCommand]
    private void ClearScopeFilter() => SelectedScopeKey = null;

    [RelayCommand]
    private void ClearStatusFilter() => SelectedStatusFilter = StatusFilterOptions.FirstOrDefault();

    [RelayCommand]
    private void ClearSearchText() => FilterText = string.Empty;

    [RelayCommand]
    private void ClearKeyFilter()
    {
        IsRecordingFilterKeys = false;
        FilterKeyFirstChord = null;
        FilterKeySecondChord = null;
        IsFilterKeyPrefixMode = false;
        Refresh();
    }

    [RelayCommand]
    private void ToggleFilterKeyPrefixMode()
    {
        if (!CanToggleFilterKeyPrefixMode)
            return;

        IsFilterKeyPrefixMode = !IsFilterKeyPrefixMode;
        Refresh();
    }

    [RelayCommand]
    private void StopFilterKeyRecording() => IsRecordingFilterKeys = false;

    [RelayCommand]
    private void ExpandAll()
    {
        _collapsedScopeKeys.Clear();
        foreach (var node in RootNodes)
            node.IsExpanded = true;
        UpdateExpandToggleLabel();
    }

    [RelayCommand]
    private void CollapseAll()
    {
        foreach (var node in RootNodes)
        {
            node.IsExpanded = false;
            _collapsedScopeKeys.Add(node.ScopeKey);
        }

        UpdateExpandToggleLabel();
    }

    [RelayCommand]
    private void ToggleExpandCollapseAll()
    {
        if (RootNodes.Any(static n => n.IsExpanded))
            CollapseAll();
        else
            ExpandAll();
    }

    [RelayCommand]
    private async Task ResetAllAsync()
    {
        if (!_keyBindings.HasOverrides)
            return;

        if (_dialogs is not null)
        {
            var confirmed = await _dialogs.ConfirmAsync(
                _localization[L10n.KeymapResetAllMessage],
                _localization[L10n.KeymapResetAllTitle],
                _localization[L10n.KeymapResetAllConfirm],
                _localization[L10n.CommonCancel]);
            if (!confirmed)
                return;
        }

        CancelRecording();
        await _keyBindings.ResetAllAsync();
    }

    [RelayCommand]
    private void ToggleChange()
    {
        if (IsRecordingBinding)
        {
            CancelRecording();
            return;
        }

        if (SelectedRow is { } row)
            BeginRecording(row);
    }

    internal void BeginRecording(KeyBindingRowViewModel row)
    {
        if (row.IsGroup)
            return;

        IsRecordingFilterKeys = false;
        IsInspectorVisible = true;
        CancelRecording();

        _recordingCommandId = row.Id;
        _firstChord = null;
        _pendingSingleChordBlocked = false;
        IsRecordingBinding = true;
        RecordingCommandTitle = $"{row.ScopeTitle} · {row.Title}";
        PendingChordGesture = null;
        RecordingHint = _localization[L10n.ShortcutsHintInitial];
        ErrorMessage = null;
        CoexistenceInfoMessage = null;
        row.RecordingPrompt = _localization[L10n.ShortcutsRecordingPrompt];
        row.IsRecording = true;
        SelectedNode = row;
        NotifyActionStates();
    }

    [RelayCommand]
    internal void CancelRecording()
    {
        if (_recordingCommandId is { } id && Rows.FirstOrDefault(r => r.Id == id) is { } row)
            row.IsRecording = false;

        _recordingCommandId = null;
        _firstChord = null;
        _pendingSingleChordBlocked = false;
        IsRecordingBinding = false;
        RecordingCommandTitle = string.Empty;
        PendingChordGesture = null;
        RecordingHint = _localization[L10n.ShortcutsHintInitial];
        ErrorMessage = null;
        RefreshInspectorContext();
        NotifyActionStates();
    }

    [RelayCommand(CanExecute = nameof(CanSavePendingChord))]
    private Task SavePendingChord() => CommitSingleChordIfPendingAsync();

    internal bool HandleFilterChord(KeyChord chord)
    {
        if (!IsRecordingFilterKeys || !chord.IsValid)
            return false;

        if (FilterKeyFirstChord is { } && IsFilterKeyPrefixMode && FilterKeySecondChord is null)
        {
            FilterKeySecondChord = chord;
            IsFilterKeyPrefixMode = false;
            IsRecordingFilterKeys = false;
            Refresh();
            return true;
        }

        var hasPrefixBindings = _keyBindings.Current.ByCommand.Values.Any(seq => seq.Second.HasValue && seq.First == chord);
        FilterKeyFirstChord = chord;
        FilterKeySecondChord = null;
        IsFilterKeyPrefixMode = hasPrefixBindings;
        if (!hasPrefixBindings)
            IsRecordingFilterKeys = false;

        Refresh();
        return true;
    }

    internal Task HandleRecordingChordAsync(KeyChord chord)
    {
        if (_recordingCommandId is not { } commandId)
            return Task.CompletedTask;

        if (TryGetSystemReservedReason(chord) is { } reservedReason)
        {
            ErrorMessage = reservedReason;
            CoexistenceInfoMessage = null;
            return Task.CompletedTask;
        }

        if (_firstChord is null)
        {
            if (TryGetInvalidFirstChordReason(chord) is { } invalidReason)
            {
                ErrorMessage = invalidReason;
                CoexistenceInfoMessage = null;
                return Task.CompletedTask;
            }

            _firstChord = chord;
            var formatted = chord.Format();

            var (singleConflict, prefixBlocked, coexistInfo) = InspectSingleOrPrefixRelation(commandId, chord);
            _pendingSingleChordBlocked = prefixBlocked;
            ErrorMessage = singleConflict;
            CoexistenceInfoMessage = singleConflict is null ? coexistInfo : null;
            PendingChordGesture = formatted;
            RecordingHint = _localization[L10n.ShortcutsHintChord];
            SavePendingChordCommand.NotifyCanExecuteChanged();

            if (Rows.FirstOrDefault(r => r.Id == commandId) is { } row)
                row.RecordingPrompt = $"{formatted}, ...";

            RebuildSameKeyPeers(commandId, new KeySequence(chord));
        }
        else
        {
            var twoChord = new KeySequence(_firstChord.Value, chord);
            var (twoChordConflict, coexistInfo) = InspectFullSequenceRelation(commandId, twoChord);
            if (twoChordConflict is not null)
            {
                ErrorMessage = twoChordConflict;
                CoexistenceInfoMessage = null;
                return Task.CompletedTask;
            }

            CoexistenceInfoMessage = coexistInfo;
            return CommitRecordingAsync(commandId, twoChord);
        }

        return Task.CompletedTask;
    }

    internal Task CommitSingleChordIfPendingAsync()
    {
        if (_recordingCommandId is not { } commandId || _firstChord is not { } singleChord)
            return Task.CompletedTask;

        var sequence = new KeySequence(singleChord);
        var (conflict, _) = InspectFullSequenceRelation(commandId, sequence);
        if (conflict is not null)
        {
            ErrorMessage = conflict;
            return Task.CompletedTask;
        }

        return CommitRecordingAsync(commandId, sequence);
    }

    private (string? HardConflict, bool SingleChordBlockedByPrefix, string? CoexistenceInfo) InspectSingleOrPrefixRelation(
        CommandId targetId,
        KeyChord firstChord)
    {
        var snapshot = _contributions.Current;
        if (!snapshot.TryGetCommand(targetId, out var targetItem))
            return (null, false, null);

        var scope = targetItem.Descriptor.Scope;
        var scopeMap = _keyBindings.Current.GetScope(scope);
        var singleSeq = new KeySequence(firstChord);

        if (scopeMap.BySequence.TryGetValue(singleSeq, out var existingSingle) && existingSingle != targetId)
            return (FormatSameScopeConflict(snapshot, scope, existingSingle, singleSeq.Format()), true, null);

        if (scopeMap.Prefixes.TryGetValue(firstChord, out var prefixUsers) &&
            prefixUsers.Any(id => id != targetId))
        {
            return (null, true, null);
        }

        return (null, false, InspectCrossScopeCoexistence(snapshot, scope, targetId, singleSeq));
    }

    private (string? HardConflict, string? CoexistenceInfo) InspectFullSequenceRelation(
        CommandId targetId,
        KeySequence candidate)
    {
        var snapshot = _contributions.Current;
        if (!snapshot.TryGetCommand(targetId, out var targetItem))
            return (null, null);

        var scope = targetItem.Descriptor.Scope;
        var scopeMap = _keyBindings.Current.GetScope(scope);

        if (scopeMap.BySequence.TryGetValue(candidate, out var exactOther) && exactOther != targetId)
            return (FormatSameScopeConflict(snapshot, scope, exactOther, candidate.Format()), null);

        if (!candidate.Second.HasValue)
        {
            if (scopeMap.Prefixes.TryGetValue(candidate.First, out var prefixOthers))
            {
                var otherId = prefixOthers.FirstOrDefault(id => id != targetId);
                if (otherId.IsInitialized)
                    return (FormatSameScopeConflict(snapshot, scope, otherId, candidate.Format()), null);
            }
        }
        else if (scopeMap.BySequence.TryGetValue(new KeySequence(candidate.First), out var singleOther) && singleOther != targetId)
        {
            return (FormatSameScopeConflict(snapshot, scope, singleOther, candidate.First.Format()), null);
        }

        return (null, InspectCrossScopeCoexistence(snapshot, scope, targetId, candidate));
    }

    private string FormatSameScopeConflict(ContributionSnapshot snapshot, CommandScope scope, CommandId conflictingId, string gesture)
    {
        var scopeMeta = ResolveScopeMetadata(snapshot, scope);
        var otherTitle = snapshot.TryGetCommand(conflictingId, out var other)
            ? ResolveText(other.Descriptor.Title, conflictingId.Value)
            : conflictingId.Value;
        return _localization.Format(
            L10n.ShortcutsConflictSameScope,
            ("scope", scopeMeta.Title),
            ("command", otherTitle),
            ("gesture", gesture));
    }

    private string? InspectCrossScopeCoexistence(
        ContributionSnapshot snapshot,
        CommandScope scope,
        CommandId targetId,
        KeySequence candidate)
    {
        var map = _keyBindings.Current;
        var scopeMeta = ResolveScopeMetadata(snapshot, scope);

        if (scope != CommandScope.Workbench &&
            map.Workbench.BySequence.TryGetValue(candidate, out var wbCmdId) &&
            wbCmdId != targetId &&
            snapshot.TryGetCommand(wbCmdId, out var wbCmd))
        {
            var wbTitle = ResolveText(wbCmd.Descriptor.Title, wbCmdId.Value);
            return _localization.Format(
                L10n.ShortcutsInfoOverridesWorkbench,
                ("scope", scopeMeta.Title),
                ("command", wbTitle));
        }

        var otherViewTitles = new List<string>();
        foreach (var (otherScope, otherScopeMap) in map.Scopes)
        {
            if (otherScope == scope || otherScope == CommandScope.Workbench)
                continue;

            if (otherScopeMap.BySequence.TryGetValue(candidate, out var siblingId) && siblingId != targetId)
                otherViewTitles.Add(ResolveScopeMetadata(snapshot, otherScope).Title);
        }

        if (otherViewTitles.Count > 0)
        {
            return _localization.Format(
                L10n.ShortcutsInfoCoexistsViews,
                ("views", string.Join("、", otherViewTitles)),
                ("gesture", candidate.Format()));
        }

        return null;
    }

    private void RefreshInspectorContext()
    {
        if (SelectedRow is not { } row)
        {
            if (!IsRecordingBinding)
                CoexistenceInfoMessage = null;
            SameKeyPeers.Clear();
            OnPropertyChanged(nameof(HasSameKeyPeers));
            return;
        }

        var map = _keyBindings.Current;
        if (!IsRecordingBinding)
        {
            if (map.ByCommand.TryGetValue(row.Id, out var activeSeq))
            {
                CoexistenceInfoMessage = InspectCrossScopeCoexistence(_contributions.Current, row.Scope, row.Id, activeSeq);
                RebuildSameKeyPeers(row.Id, activeSeq);
            }
            else
            {
                CoexistenceInfoMessage = null;
                SameKeyPeers.Clear();
                OnPropertyChanged(nameof(HasSameKeyPeers));
            }
        }
    }

    private void RebuildSameKeyPeers(CommandId currentId, KeySequence sequence)
    {
        SameKeyPeers.Clear();
        var snapshot = _contributions.Current;
        var map = _keyBindings.Current;
        var currentScope = snapshot.TryGetCommand(currentId, out var currentItem)
            ? currentItem.Descriptor.Scope
            : CommandScope.Workbench;

        foreach (var (scope, scopeMap) in map.Scopes)
        {
            if (scope == currentScope)
                continue;

            if (!scopeMap.BySequence.TryGetValue(sequence, out var peerId) || peerId == currentId)
                continue;

            if (!snapshot.TryGetCommand(peerId, out var peerItem))
                continue;

            var peerScopeMeta = ResolveScopeMetadata(snapshot, scope);
            var peerTitle = ResolveText(peerItem.Descriptor.Title, peerId.Value);
            var peerIcon = peerItem.Descriptor.Icon.Or(IntellijIcons.General.RunAnything);

            var relationLabel = (currentScope == CommandScope.Workbench, scope == CommandScope.Workbench) switch
            {
                (true, false) => _localization[L10n.KeymapPeerRelationTakesPriority],
                (false, true) => _localization[L10n.KeymapPeerRelationOverridesWorkbench],
                _ => _localization[L10n.KeymapPeerRelationCoexists]
            };

            SameKeyPeers.Add(new SameKeyPeerViewModel(
                peerId,
                peerTitle,
                peerScopeMeta.Title,
                peerIcon,
                relationLabel,
                SelectCommandById));
        }

        OnPropertyChanged(nameof(HasSameKeyPeers));
    }

    internal string? TryGetInvalidFirstChordReason(KeyChord chord)
    {
        if (!chord.IsValid)
            return _localization[L10n.ShortcutsErrorInvalid];

        if (chord.Key == InputKey.Escape && chord.Modifiers == InputModifiers.None)
            return _localization[L10n.ShortcutsErrorEscape];

        var isFunctionKey = chord.Key is >= InputKey.F1 and <= InputKey.F12;
        if (isFunctionKey)
            return null;

        var hasCommandModifier = (chord.Modifiers & (InputModifiers.Control | InputModifiers.Alt | InputModifiers.Meta)) != 0;
        if (!hasCommandModifier)
        {
            return chord.Modifiers == InputModifiers.Shift
                ? _localization[L10n.ShortcutsErrorShiftOnly]
                : _localization[L10n.ShortcutsErrorModifierRequired];
        }

        return null;
    }

    internal string? TryGetSystemReservedReason(KeyChord chord)
    {
        var isReserved = chord switch
        {
            { Modifiers: InputModifiers.Alt, Key: InputKey.F4 } => true,
            { Modifiers: InputModifiers.Alt, Key: InputKey.Tab } => true,
            { Modifiers: InputModifiers.Alt | InputModifiers.Shift, Key: InputKey.Tab } => true,
            { Modifiers: InputModifiers.Alt, Key: InputKey.Space } => true,
            { Modifiers: InputModifiers.Control | InputModifiers.Alt, Key: InputKey.Delete } => true,
            { Modifiers: InputModifiers.Control, Key: InputKey.Escape } => true,
            { Modifiers: InputModifiers.Meta, Key: InputKey.L or InputKey.D or InputKey.Tab } => true,
            _ => false
        };

        return isReserved ? _localization.ShortcutsErrorOsReserved(chord.Format()) : null;
    }

    [RelayCommand]
    private Task ClearSelected() => SelectedRow is { } row ? ClearRow(row) : Task.CompletedTask;

    [RelayCommand]
    private Task ResetSelected() => SelectedRow is { } row ? ResetRow(row) : Task.CompletedTask;

    [RelayCommand]
    private Task CopySelectedId() => SelectedRow is { } row ? CopyRowIdAsync(row) : Task.CompletedTask;

    internal async Task ClearRow(KeyBindingRowViewModel row)
    {
        if (!row.HasGesture)
            return;

        try
        {
            await _keyBindings.SetOverrideAsync(row.Id, null);
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    internal async Task ResetRow(KeyBindingRowViewModel row)
    {
        if (!row.IsModified)
            return;

        try
        {
            await _keyBindings.ResetAsync(row.Id);
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private Task CopyRowIdAsync(KeyBindingRowViewModel row) =>
        _clipboard is not null && !string.IsNullOrEmpty(row.IdText)
            ? _clipboard.WriteTextAsync(row.IdText)
            : Task.CompletedTask;

    [RelayCommand]
    private void ClearFilters()
    {
        IsRecordingFilterKeys = false;
        FilterKeyFirstChord = null;
        FilterKeySecondChord = null;
        IsFilterKeyPrefixMode = false;
        SelectedScopeKey = null;
        FilterText = string.Empty;
        SelectedStatusFilter = StatusFilterOptions.FirstOrDefault();
        Refresh();
    }

    private void ToggleSingleScopeFocus(string scopeKey)
    {
        SelectedScopeKey = string.Equals(SelectedScopeKey, scopeKey, StringComparison.Ordinal)
            ? null
            : scopeKey;
    }

    private async Task CommitRecordingAsync(CommandId commandId, KeySequence sequence)
    {
        try
        {
            await _keyBindings.SetOverrideAsync(commandId, sequence);
            _recordingCommandId = null;
            _firstChord = null;
            _pendingSingleChordBlocked = false;
            IsRecordingBinding = false;
            ErrorMessage = null;
            CoexistenceInfoMessage = null;
            Refresh();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private void Refresh()
    {
        var snapshot = _contributions.Current;
        var map = _keyBindings.Current;
        var selectedId = SelectedRow?.Id;
        var selectedGroupKey = SelectedGroup?.ScopeKey;
        var queryTokens = FilterText.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var statusFilter = SelectedStatusFilter?.Value ?? KeyBindingStatusFilter.All;
        var userLabel = _localization[L10n.ShortcutsSourceUser];
        var defaultLabel = _localization[L10n.ShortcutsSourceDefault];
        var unboundLabel = _localization[L10n.ShortcutsSourceUnbound];
        var recordingPrompt = _localization[L10n.ShortcutsRecordingPrompt];

        HasModifiedBindings = _keyBindings.HasOverrides;

        var sequenceScopes = new Dictionary<KeySequence, List<(CommandScope Scope, string Title)>>();
        foreach (var (cmdId, seq) in map.ByCommand)
        {
            var cmdScope = snapshot.TryGetCommand(cmdId, out var item) ? item.Descriptor.Scope : CommandScope.Workbench;
            if (!sequenceScopes.TryGetValue(seq, out var list))
            {
                list = [];
                sequenceScopes[seq] = list;
            }

            if (list.All(x => x.Scope != cmdScope))
                list.Add((cmdScope, ResolveScopeMetadata(snapshot, cmdScope).Title));
        }

        var orderedScopes = EnumerateOrderedScopes(snapshot);
        var commandsByScope = _commands
            .GroupBy(static c => c.Scope)
            .ToDictionary(static g => g.Key, static g => g.ToArray());

        RootNodes.Clear();
        Rows.Clear();

        var forceExpandAll = HasActiveFilters;
        foreach (var scope in orderedScopes)
        {
            var scopeKey = FormatScopeKey(scope);
            if (HasScopeFilter && !string.Equals(SelectedScopeKey, scopeKey, StringComparison.Ordinal))
                continue;

            if (!commandsByScope.TryGetValue(scope, out var scopeCommands) || scopeCommands.Length == 0)
                continue;

            var scopeMeta = ResolveScopeMetadata(snapshot, scope);
            var matchedLeaves = new List<KeyBindingRowViewModel>();

            foreach (var command in scopeCommands)
            {
                var commandTitle = ResolveText(command.Title, command.Id.Value);
                var commandDesc = command.Description is { } desc ? _localization[desc] : null;

                var hasSeq = map.ByCommand.TryGetValue(command.Id, out var activeSeq);
                var gesture = hasSeq ? activeSeq.Format() : null;
                var defaultGesture = _keyBindings.GetDefaultText(command.Id);
                var hasGesture = !string.IsNullOrWhiteSpace(gesture);
                var isModified = !string.Equals(gesture, defaultGesture, StringComparison.Ordinal);

                List<(CommandScope Scope, string Title)>? sharedScopes = null;
                var isShared = hasSeq &&
                               sequenceScopes.TryGetValue(activeSeq, out sharedScopes) &&
                               sharedScopes.Count > 1;

                if (!MatchesKeyFilter(hasSeq ? activeSeq : null))
                    continue;

                if (!MatchesStatusFilter(statusFilter, hasGesture, isModified, isShared))
                    continue;

                if (queryTokens.Length > 0 &&
                    !MatchesAllTokens(
                        queryTokens,
                        commandTitle,
                        commandDesc,
                        scopeMeta.Title,
                        scopeMeta.OriginSubtitle,
                        gesture,
                        command.Id.Value))
                {
                    continue;
                }

                string? sharedBadgeText = null;
                string? sharedTooltipText = null;
                if (isShared && sharedScopes is not null)
                {
                    sharedBadgeText = _localization.Format(L10n.ShortcutsSharedBadge, ("count", sharedScopes.Count));
                    var others = string.Join("、", sharedScopes.Where(s => s.Scope != scope).Select(static s => s.Title));
                    sharedTooltipText = _localization.Format(L10n.ShortcutsSharedTooltip, ("views", others));
                }

                var leaf = new KeyBindingRowViewModel(
                    command,
                    scopeKey,
                    scopeMeta.Title,
                    commandTitle,
                    commandDesc,
                    gesture,
                    defaultGesture,
                    userLabel,
                    defaultLabel,
                    unboundLabel,
                    recordingPrompt,
                    sharedBadgeText,
                    sharedTooltipText,
                    BeginRecording,
                    ClearRow,
                    ResetRow,
                    CopyRowIdAsync);

                if (_recordingCommandId == command.Id)
                {
                    leaf.IsRecording = true;
                    leaf.RecordingPrompt = _firstChord is { } c
                        ? $"{c.Format()}, ..."
                        : recordingPrompt;
                }

                matchedLeaves.Add(leaf);
                Rows.Add(leaf);
            }

            if (matchedLeaves.Count == 0)
                continue;

            var isExpanded = forceExpandAll || !_collapsedScopeKeys.Contains(scopeKey);
            var isFocusedScope = string.Equals(SelectedScopeKey, scopeKey, StringComparison.Ordinal);
            var focusLabel = isFocusedScope
                ? _localization[L10n.ShortcutsScopeShowAll]
                : _localization[L10n.ShortcutsScopeOnlyThis];

            var groupNode = KeyBindingRowViewModel.CreateGroup(
                scopeKey,
                scope,
                scopeMeta.Title,
                scopeMeta.IsBuiltIn ? null : scopeMeta.OriginSubtitle,
                scopeMeta.Icon,
                matchedLeaves,
                isExpanded,
                focusLabel,
                ToggleSingleScopeFocus);

            groupNode.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(KeyBindingRowViewModel.IsExpanded) && !HasActiveFilters)
                {
                    if (groupNode.IsExpanded)
                        _collapsedScopeKeys.Remove(groupNode.ScopeKey);
                    else
                        _collapsedScopeKeys.Add(groupNode.ScopeKey);
                    UpdateExpandToggleLabel();
                }
            };

            RootNodes.Add(groupNode);
        }

        HasRows = Rows.Count > 0;
        var totalScopeCount = orderedScopes.Count(s => commandsByScope.ContainsKey(s));
        ScopeButtonLabel = HasScopeFilter && SelectedScopeKey is { } activeKey
            ? ResolveScopeMetadata(snapshot, ParseScopeKey(activeKey)).Title
            : _localization.Format(L10n.ShortcutsScopeAll, ("count", Math.Max(1, totalScopeCount)));

        RebuildScopeChoices();
        UpdateExpandToggleLabel();

        if (selectedId is { } id && Rows.FirstOrDefault(r => r.Id == id) is { } restoredRow)
            SelectedNode = restoredRow;
        else if (selectedGroupKey is { } gk && RootNodes.FirstOrDefault(g => g.ScopeKey == gk) is { } restoredGroup)
            SelectedNode = restoredGroup;
        else
            SelectedNode = Rows.FirstOrDefault();

        RefreshInspectorContext();
        NotifyActionStates();
    }

    private void UpdateExpandToggleLabel()
    {
        var anyExpanded = RootNodes.Any(static n => n.IsExpanded);
        ExpandToggleLabel = anyExpanded
            ? _localization[L10n.ShortcutsCollapseAll]
            : _localization[L10n.ShortcutsExpandAll];
    }

    private bool MatchesKeyFilter(KeySequence? candidate)
    {
        if (FilterKeyFirstChord is not { } first)
            return true;

        if (candidate is not { } seq)
            return false;

        if (FilterKeySecondChord is { } second)
            return seq == new KeySequence(first, second);

        if (IsFilterKeyPrefixMode)
            return seq.First == first;

        return !seq.Second.HasValue && seq.First == first;
    }

    private static bool MatchesAllTokens(string[] tokens, params string?[] fields)
    {
        foreach (var token in tokens)
        {
            var matched = false;
            foreach (var field in fields)
            {
                if (!string.IsNullOrEmpty(field) && field.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    matched = true;
                    break;
                }
            }

            if (!matched)
                return false;
        }

        return true;
    }

    private static bool MatchesStatusFilter(
        KeyBindingStatusFilter filter,
        bool hasGesture,
        bool isModified,
        bool isShared) => filter switch
    {
        KeyBindingStatusFilter.All => true,
        KeyBindingStatusFilter.Bound => hasGesture,
        KeyBindingStatusFilter.Unbound => !hasGesture,
        KeyBindingStatusFilter.Modified => isModified,
        KeyBindingStatusFilter.Shared => isShared,
        _ => true
    };

    private IReadOnlyList<CommandScope> EnumerateOrderedScopes(ContributionSnapshot snapshot)
    {
        var distinct = _commands.Select(static c => c.Scope).Distinct().ToList();
        if (!distinct.Contains(CommandScope.Workbench))
            distinct.Insert(0, CommandScope.Workbench);

        return
        [
            .. distinct
                .OrderBy(s => s == CommandScope.Workbench ? 0 : 1)
                .ThenBy(s => ResolveScopeMetadata(snapshot, s).IsBuiltIn ? 0 : 1)
                .ThenBy(s => ResolveScopeMetadata(snapshot, s).Title, StringComparer.CurrentCultureIgnoreCase)
        ];
    }

    private (string Title, string OriginSubtitle, IconSource Icon, bool IsBuiltIn) ResolveScopeMetadata(
        ContributionSnapshot snapshot,
        CommandScope scope)
    {
        switch (scope.Value)
        {
            case EditorCommandScope(var editorId):
                if (snapshot.TryGetEditor(editorId, out var editor))
                {
                    var isBuiltIn = editor.Descriptor.Origin.IsBuiltIn;
                    var origin = isBuiltIn
                        ? (_product?.DisplayName ?? "Noqaro")
                        : ResolveText(editor.Descriptor.Origin.ProviderName, editorId.Owner.Value);
                    return (
                        ResolveText(editor.Descriptor.EditorName, editorId.LocalName),
                        origin,
                        editor.Descriptor.Icon.Or(IntellijIcons.FileTypes.Text),
                        isBuiltIn);
                }

                return (editorId.LocalName, editorId.Owner.Value, IntellijIcons.FileTypes.Text, editorId.Owner == HostContract.WorkbenchOwner);

            case ViewTabCommandScope(var viewTabId):
                if (snapshot.TryGetViewTab(viewTabId, out var viewTab))
                {
                    var isBuiltIn = viewTabId.Owner == HostContract.WorkbenchOwner;
                    return (
                        ResolveText(viewTab.Entry.Title, viewTabId.LocalName),
                        ResolveOwnerSubtitle(viewTabId.Owner),
                        viewTab.Entry.Icon.Or(IntellijIcons.General.Layout),
                        isBuiltIn);
                }

                return (viewTabId.LocalName, ResolveOwnerSubtitle(viewTabId.Owner), IntellijIcons.General.Layout, viewTabId.Owner == HostContract.WorkbenchOwner);

            case ToolWindowCommandScope(var twId):
                if (snapshot.TryGetToolWindow(twId, out var tw))
                {
                    var isBuiltIn = twId.Owner == HostContract.WorkbenchOwner;
                    return (
                        ResolveText(tw.Entry.Title, twId.LocalName),
                        ResolveOwnerSubtitle(twId.Owner),
                        tw.Entry.Icon.Or(IntellijIcons.General.Layout),
                        isBuiltIn);
                }

                return (twId.LocalName, ResolveOwnerSubtitle(twId.Owner), IntellijIcons.General.Layout, twId.Owner == HostContract.WorkbenchOwner);

            case ContextualToolWindowCommandScope(var ctxId):
                if (snapshot.TryGetContextualToolWindow(ctxId, out var ctx))
                {
                    var isBuiltIn = ctxId.Owner == HostContract.WorkbenchOwner;
                    return (
                        ResolveText(ctx.Entry.Title, ctxId.LocalName),
                        ResolveOwnerSubtitle(ctxId.Owner),
                        ctx.Entry.Icon.Or(IntellijIcons.General.Layout),
                        isBuiltIn);
                }

                return (ctxId.LocalName, ResolveOwnerSubtitle(ctxId.Owner), IntellijIcons.General.Layout, ctxId.Owner == HostContract.WorkbenchOwner);

            default:
                return (
                    _localization[L10n.ShortcutsScopeWorkbench],
                    _product?.DisplayName ?? "Noqaro",
                    IntellijIcons.General.Settings,
                    true);
        }
    }

    internal static string FormatScopeKey(CommandScope scope) => scope.Value switch
    {
        EditorCommandScope(var editorId) => $"editor:{editorId.Value}",
        ViewTabCommandScope(var viewTabId) => $"viewtab:{viewTabId.Value}",
        ToolWindowCommandScope(var twId) => $"toolwindow:{twId.Value}",
        ContextualToolWindowCommandScope(var ctxId) => $"contextual:{ctxId.Value}",
        _ => WorkbenchScopeKey
    };

    private static CommandScope ParseScopeKey(string scopeKey)
    {
        if (scopeKey.StartsWith("editor:", StringComparison.Ordinal))
            return new EditorCommandScope(new EditorId(scopeKey["editor:".Length..]));
        if (scopeKey.StartsWith("viewtab:", StringComparison.Ordinal))
            return new ViewTabCommandScope(new ViewTabId(scopeKey["viewtab:".Length..]));
        if (scopeKey.StartsWith("toolwindow:", StringComparison.Ordinal))
            return new ToolWindowCommandScope(new ToolWindowId(scopeKey["toolwindow:".Length..]));
        if (scopeKey.StartsWith("contextual:", StringComparison.Ordinal))
            return new ContextualToolWindowCommandScope(new ContextualToolWindowId(scopeKey["contextual:".Length..]));
        return CommandScope.Workbench;
    }

    private void NotifyActionStates()
    {
        OnPropertyChanged(nameof(SelectedRow));
        OnPropertyChanged(nameof(SelectedGroup));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasGroupSelection));
        OnPropertyChanged(nameof(CanClearSelected));
        OnPropertyChanged(nameof(CanResetSelected));
        OnPropertyChanged(nameof(CanCopySelectedId));
        OnPropertyChanged(nameof(ChangeButtonLabel));
        OnPropertyChanged(nameof(KeyFilterButtonLabel));
        OnPropertyChanged(nameof(KeyFilterChipText));
        OnPropertyChanged(nameof(KeyFilterModeLabel));
        OnPropertyChanged(nameof(ScopeFilterChipText));
        OnPropertyChanged(nameof(StatusFilterChipText));
        OnPropertyChanged(nameof(HasPopoverFilters));
        OnPropertyChanged(nameof(ActivePopoverFilterCountText));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(SelectedIcon));
        OnPropertyChanged(nameof(SelectedTitle));
        OnPropertyChanged(nameof(SelectedScopeTitle));
        OnPropertyChanged(nameof(SelectedSourceLabel));
        OnPropertyChanged(nameof(SelectedIsModified));
        OnPropertyChanged(nameof(SelectedDefaultHint));
        OnPropertyChanged(nameof(ShowSelectedDefaultHint));
        OnPropertyChanged(nameof(SelectedDescription));
        OnPropertyChanged(nameof(HasSelectedDescription));
        OnPropertyChanged(nameof(SelectedIdText));
        OnPropertyChanged(nameof(SelectedGesture));
        OnPropertyChanged(nameof(SelectedHasGesture));
        OnPropertyChanged(nameof(SelectedGroupOrigin));
        OnPropertyChanged(nameof(HasSelectedGroupOrigin));
        OnPropertyChanged(nameof(SelectedGroupCountText));
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _tabSubscription?.Dispose();
        _targetSubscription?.Dispose();
        _contributionSubscription.Dispose();
        _bindingsSubscription.Dispose();
    }
}
