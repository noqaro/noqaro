using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Chrome;
using Noqaro.Extensibility;
using Noqaro.Jewel.Icons;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench.Features.CommandPalette;

internal sealed partial class PaletteScopeChipViewModel : ObservableObject
{
    private readonly Action<CommandPaletteScope> _onSelected;
    private bool _updatingFromParent;

    public PaletteScopeChipViewModel(
        CommandPaletteScope scope,
        string label,
        IconKey iconKey,
        Action<CommandPaletteScope> onSelected)
    {
        Scope = scope;
        Label = label;
        IconKey = iconKey;
        _onSelected = onSelected;
    }

    public CommandPaletteScope Scope { get; }
    public IconKey IconKey { get; }

    [ObservableProperty]
    public partial string Label { get; set; }

    [ObservableProperty]
    public partial string CountText { get; set; } = "0";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    internal void SetSelectedFromParent(bool selected)
    {
        if (IsSelected == selected)
            return;

        _updatingFromParent = true;
        try
        {
            IsSelected = selected;
        }
        finally
        {
            _updatingFromParent = false;
        }
    }

    partial void OnIsSelectedChanged(bool value)
    {
        if (!_updatingFromParent && value)
            _onSelected(Scope);
    }
}

internal sealed partial class CommandPaletteViewModel : ViewModelBase, IDisposable
{
    private static readonly CommandPaletteScope[] AllScopes =
    [
        CommandPaletteScope.All,
        CommandPaletteScope.Commands,
        CommandPaletteScope.Files,
        CommandPaletteScope.Tools
    ];

    private readonly WorkbenchStore _store;
    private readonly IReadOnlyDictionary<CommandPaletteScope, IPaletteProvider> _providers;
    private readonly WorkbenchUiStateStore _uiState;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<CommandPaletteViewModel> _logger;
    private readonly Subject<bool> _closed = new();
    private readonly IDisposable _storeSubscription;
    private DisposableBag _subscriptions;

    private CommandPaletteOverlay? _activeOverlay;
    private CommandPaletteState _state = CommandPaletteState.Initial;

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial PaletteEntry? SelectedItem { get; set; }

    [ObservableProperty]
    public partial string EmptyText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? EmptyActionText { get; set; }

    [ObservableProperty]
    public partial ICommand? EmptyActionCommand { get; set; }

    [ObservableProperty]
    public partial bool ShowInlineNotice { get; set; }

    [ObservableProperty]
    public partial string? NoticeMessage { get; set; }

    [ObservableProperty]
    public partial string? NoticeTooltip { get; set; }

    [ObservableProperty]
    public partial string? NoticeActionLabel { get; set; }

    [ObservableProperty]
    public partial ICommand? NoticeActionCommand { get; set; }

    [ObservableProperty]
    public partial string PlaceholderText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLoadingFiles { get; set; }

    [ObservableProperty]
    public partial bool ShowDisabledCommands { get; set; }

    [ObservableProperty]
    public partial bool HasPrefixLock { get; set; }

    [ObservableProperty]
    public partial string PrefixChipText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ResultCountText { get; set; } = "0";

    [ObservableProperty]
    public partial bool CanToggleDisabled { get; set; }

    public CommandPaletteViewModel(
        WorkbenchStore store,
        IEnumerable<IPaletteProvider> providers,
        WorkbenchUiStateStore uiState,
        ILocalization localization,
        IUiDispatcher ui,
        ILogger<CommandPaletteViewModel> logger)
        : base(localization, ui)
    {
        _store = store;
        _uiState = uiState;
        _localization = localization;
        _ui = ui;
        _logger = logger;

        var providerList = providers.ToArray();
        _providers = providerList.ToDictionary(p => p.Scope);
        foreach (var provider in providerList)
        {
            var captured = provider;
            _subscriptions.Add(captured.EntriesChanged.Subscribe(_ => OnProviderEntriesChanged(captured)));
        }

        ResetFiltersCommand = new RelayCommand(ResetFilters);

        foreach (var scope in AllScopes)
        {
            if (scope == CommandPaletteScope.All || _providers.ContainsKey(scope))
            {
                ScopeChips.Add(new PaletteScopeChipViewModel(
                    scope,
                    GetScopeLabel(scope),
                    GetScopeIcon(scope),
                    SelectScope));
            }
        }

        _subscriptions.Add(_uiState.CommandPaletteHistory
            .Subscribe(_ui.OnUi<ImmutableArray<string>>(_ => SyncFromUiState())));
        _subscriptions.Add(_uiState.CommandPalettePinned
            .Subscribe(_ui.OnUi<ImmutableArray<string>>(_ => SyncFromUiState())));

        SyncFromUiState();
        ProjectState(rebuildItems: false);

        _storeSubscription = _ui.SubscribeState(_store.State, state => ApplyOverlayState(state.Overlay));
    }

    public ObservableCollection<PaletteScopeChipViewModel> ScopeChips { get; } = [];
    public ObservableCollection<PaletteEntry> Items { get; } = [];
    public bool HasItems => Items.Count > 0;
    public CommandPaletteScope EffectiveScope => _state.EffectiveScope;
    public ImmutableArray<string> RecentQueries => _state.RecentQueries;
    public Observable<bool> Closed => _closed;

    public ICommand ResetFiltersCommand { get; }

    public string ShowDisabledLabel => _localization[L10n.PaletteShowDisabled];
    public string HintNavigateLabel => _localization[L10n.PaletteHintNavigate];
    public string HintExecuteLabel => _localization[L10n.PaletteHintExecute];
    public string HintSwitchScopeLabel => _localization[L10n.PaletteHintSwitchScope];
    public string HintHistoryLabel => _localization[L10n.PaletteHintHistory];
    public string TipTooltipText => _localization[L10n.PaletteTipTooltip];
    public string GotItHeader => _localization[L10n.PaletteGotitHeader];
    public string GotItText => _localization[L10n.PaletteGotitText];
    public string GotItButtonText => _localization[L10n.PaletteGotitButton];
    public string HistoryEmptyText => _localization[L10n.PaletteHistoryEmpty];
    public string HistoryClearText => _localization[L10n.PaletteHistoryClear];

    protected override void OnLocaleChanged()
    {
        foreach (var chip in ScopeChips)
            chip.Label = GetScopeLabel(chip.Scope);

        ProjectState(rebuildItems: IsOpen);
    }

    partial void OnSearchTextChanged(string value)
    {
        if (!IsOpen || string.Equals(_state.Query, value, StringComparison.Ordinal))
            return;

        Dispatch(new CommandPaletteIntent.UpdateInput(value));
    }

    partial void OnShowDisabledCommandsChanged(bool value)
    {
        if (_state.ShowDisabledCommands == value)
            return;

        Dispatch(new CommandPaletteIntent.SetShowDisabled(value));
    }

    internal void SelectScope(CommandPaletteScope scope)
    {
        if (!IsOpen)
            return;

        Dispatch(new CommandPaletteIntent.SelectScope(scope));
    }

    internal void CycleScope(int direction)
    {
        if (!IsOpen)
            return;

        Dispatch(new CommandPaletteIntent.CycleScope(direction));
    }

    internal void ClearPrefixLock()
    {
        if (!IsOpen || !_state.HasPrefixLock)
            return;

        Dispatch(new CommandPaletteIntent.ClearPrefixLock());
    }

    internal void ApplyHistory(string rawEntry)
    {
        if (!IsOpen)
            return;

        Dispatch(new CommandPaletteIntent.ApplyHistory(rawEntry));
    }

    internal void ClearHistory() => Dispatch(new CommandPaletteIntent.ClearHistory());

    internal void ResetFilters()
    {
        if (!IsOpen)
            return;

        Dispatch(new CommandPaletteIntent.ResetFilters());
    }

    internal void TogglePin(string? entryKey)
    {
        if (!string.IsNullOrWhiteSpace(entryKey))
            Dispatch(new CommandPaletteIntent.TogglePin(entryKey));
    }

    internal void MoveSelection(int delta)
    {
        if (Items.Count == 0)
            return;

        var currentIndex = SelectedItem is null ? -1 : Items.IndexOf(SelectedItem);
        var nextIndex = currentIndex < 0
            ? (delta >= 0 ? 0 : Items.Count - 1)
            : (currentIndex + delta + Items.Count) % Items.Count;
        SelectedItem = Items[nextIndex];
    }

    internal async Task ExecuteSelectedAsync()
    {
        if (SelectedItem is { } entry)
            await ExecuteEntryAsync(entry);
    }

    internal async Task ExecuteEntryAsync(PaletteEntry entry)
    {
        if (!entry.IsEnabled)
            return;

        Dispatch(new CommandPaletteIntent.CommitExecution(), rebuildItems: false);
        CloseInternal(executed: true);
        try
        {
            await entry.ExecuteAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Command palette action '{Title}' failed.", entry.Title);
        }
    }

    internal void Dismiss()
    {
        if (IsOpen)
        {
            Dispatch(new CommandPaletteIntent.Close(), rebuildItems: false);
            CloseInternal(executed: false);
        }
    }

    private void SyncFromUiState()
    {
        var history = _uiState.CommandPaletteHistory.CurrentValue;
        var pinned = _uiState.CommandPalettePinned.CurrentValue;
        var transition = CommandPaletteReducer.Reduce(
            _state,
            new CommandPaletteIntent.SyncPersisted(history, pinned));
        if (!Equals(transition.State, _state))
        {
            _state = transition.State;
            ProjectState(rebuildItems: IsOpen);
        }
    }

    private void Dispatch(CommandPaletteIntent intent, bool rebuildItems = true)
    {
        var transition = CommandPaletteReducer.Reduce(_state, intent);
        _state = transition.State;

        foreach (var effect in transition.Effects)
        {
            switch (effect)
            {
                case CommandPaletteEffect.PersistHistory persistHistory:
                    _uiState.SetCommandPaletteHistoryAsync(persistHistory.RecentQueries)
                        .ObserveBackground(ex => _logger.LogWarning(ex, "Failed to persist command palette history."));
                    break;
                case CommandPaletteEffect.PersistPinned persistPinned:
                    _uiState.SetCommandPalettePinnedAsync(persistPinned.PinnedKeys)
                        .ObserveBackground(ex => _logger.LogWarning(ex, "Failed to persist pinned command palette items."));
                    break;
            }
        }

        ProjectState(rebuildItems: rebuildItems && _state.IsOpen);
    }

    private void OnProviderEntriesChanged(IPaletteProvider provider)
    {
        if (!IsOpen)
            return;

        if (_state.EffectiveScope == CommandPaletteScope.All || provider.Scope == _state.EffectiveScope)
        {
            RebuildItems();
        }
    }

    private void ApplyOverlayState(OverlayState overlay)
    {
        var paletteOverlay = overlay.Value as CommandPaletteOverlay;
        if (ReferenceEquals(_activeOverlay, paletteOverlay))
        {
            if (paletteOverlay is not null)
                RebuildItems();
            return;
        }

        _activeOverlay = paletteOverlay;
        if (paletteOverlay is not null)
        {
            Dispatch(new CommandPaletteIntent.Open(paletteOverlay.Scope));
        }
        else if (IsOpen)
        {
            foreach (var provider in _providers.Values)
                provider.UpdateQuery(string.Empty);

            Dispatch(new CommandPaletteIntent.Close(), rebuildItems: false);
            Items.Clear();
            SelectedItem = null;
            IsLoadingFiles = false;
            ResultCountText = "0";
            OnPropertyChanged(nameof(HasItems));
        }
    }

    private void ProjectState(bool rebuildItems)
    {
        IsOpen = _state.IsOpen;
        if (!string.Equals(SearchText, _state.Query, StringComparison.Ordinal))
            SearchText = _state.Query;

        if (ShowDisabledCommands != _state.ShowDisabledCommands)
            ShowDisabledCommands = _state.ShowDisabledCommands;

        HasPrefixLock = _state.HasPrefixLock;
        PrefixChipText = _state.PrefixLock is { } lockScope
            ? $"{CommandPaletteState.PrefixSymbol(lockScope)} {GetScopeLabel(lockScope)}"
            : string.Empty;

        CanToggleDisabled = _state.CanToggleDisabled;
        PlaceholderText = GetPlaceholder(_state.EffectiveScope);

        foreach (var chip in ScopeChips)
            chip.SetSelectedFromParent(chip.Scope == _state.EffectiveScope);

        OnPropertyChanged(nameof(EffectiveScope));
        OnPropertyChanged(nameof(RecentQueries));

        if (rebuildItems)
        {
            UpdateActiveProviderQueries();
            RebuildItems();
        }
    }

    private void UpdateActiveProviderQueries()
    {
        var query = _state.Query.Trim();
        if (_state.EffectiveScope == CommandPaletteScope.All)
        {
            foreach (var provider in _providers.Values)
                provider.UpdateQuery(query);
        }
        else if (_providers.TryGetValue(_state.EffectiveScope, out var provider))
        {
            provider.UpdateQuery(query);
        }
    }

    private void RebuildItems()
    {
        var query = _state.Query.Trim();
        var pinnedKeys = _state.PinnedKeys;
        var pinnedSet = pinnedKeys.IsDefaultOrEmpty
            ? null
            : new HashSet<string>(pinnedKeys, StringComparer.Ordinal);

        var disabledBadge = _localization[L10n.PaletteBadgeDisabled];
        var pinTip = _localization[L10n.PaletteActionPin];
        var unpinTip = _localization[L10n.PaletteActionUnpin];

        var commandsCount = 0;
        var filesCount = 0;
        var toolsCount = 0;

        var candidates = new List<PaletteEntry>();
        foreach (var (scope, provider) in _providers)
        {
            var raw = provider.GetEntries();
            if (scope == CommandPaletteScope.Commands && !_state.ShowDisabledCommands)
                raw = raw.Where(static e => e.IsEnabled);

            var scopeMatches = 0;
            foreach (var entry in raw)
            {
                var matchesQuery = scope == CommandPaletteScope.Files ||
                                   query.Length == 0 ||
                                   PaletteSearch.ScoreFields(entry.Title, entry.Subtitle, query, entry.KindLabel).HasValue;
                if (!matchesQuery)
                    continue;

                scopeMatches++;
                if (_state.EffectiveScope == CommandPaletteScope.All || _state.EffectiveScope == scope)
                {
                    var isPinned = pinnedSet?.Contains(entry.Key) == true;
                    candidates.Add(entry with
                    {
                        IsPinned = isPinned,
                        HighlightQuery = query,
                        DisabledBadgeText = entry.IsEnabled ? string.Empty : disabledBadge,
                        PinTooltip = isPinned ? unpinTip : pinTip
                    });
                }
            }

            switch (scope)
            {
                case CommandPaletteScope.Commands:
                    commandsCount = scopeMatches;
                    break;
                case CommandPaletteScope.Files:
                    filesCount = scopeMatches;
                    break;
                case CommandPaletteScope.Tools:
                    toolsCount = scopeMatches;
                    break;
            }
        }

        var totalCount = commandsCount + filesCount + toolsCount;
        foreach (var chip in ScopeChips)
        {
            chip.CountText = (chip.Scope switch
            {
                CommandPaletteScope.All => totalCount,
                CommandPaletteScope.Commands => commandsCount,
                CommandPaletteScope.Files => filesCount,
                CommandPaletteScope.Tools => toolsCount,
                _ => 0
            }).ToString();
        }

        IsLoadingFiles = (_state.EffectiveScope is CommandPaletteScope.All or CommandPaletteScope.Files) &&
                         _providers.TryGetValue(CommandPaletteScope.Files, out var fileProvider) &&
                         fileProvider.IsLoading;

        var ranked = PaletteSearch.RankEntries(
            candidates,
            query,
            static e => e.Title,
            static e => e.Subtitle,
            static e => e.Key,
            pinnedKeys,
            limit: 80,
            extraSelector: static e => e.KindLabel,
            emptyQueryPrioritySelector: static e =>
                (e.IsEnabled ? 10 : 0) + (e.IsActiveViewScoped ? 5 : 0));

        var previousKey = SelectedItem?.Key;
        Items.Clear();
        foreach (var entry in ranked)
            Items.Add(entry);

        SelectedItem = (previousKey is not null ? Items.FirstOrDefault(e => string.Equals(e.Key, previousKey, StringComparison.Ordinal)) : null)
                       ?? Items.FirstOrDefault();

        ResultCountText = Items.Count.ToString();
        var activeNotice = ResolveActiveNotice();
        NoticeMessage = activeNotice?.Message;
        NoticeTooltip = activeNotice?.Tooltip;
        NoticeActionLabel = activeNotice?.ActionLabel;
        NoticeActionCommand = activeNotice?.ActionCommand is { } noticeCmd
            ? new RelayCommand(() =>
            {
                CloseInternal(executed: true);
                noticeCmd.Execute(null);
            })
            : null;
        ShowInlineNotice = Items.Count > 0 && activeNotice is not null;

        EmptyText = ResolveEmptyText();
        if (Items.Count == 0 && activeNotice is not null && NoticeActionCommand is not null)
        {
            EmptyActionText = activeNotice.ActionLabel;
            EmptyActionCommand = NoticeActionCommand;
        }
        else
        {
            EmptyActionText = _state.HasActiveFilters ? _localization[L10n.PaletteResetFilters] : null;
            EmptyActionCommand = _state.HasActiveFilters ? ResetFiltersCommand : null;
        }

        OnPropertyChanged(nameof(HasItems));
    }

    private PaletteNotice? ResolveActiveNotice()
    {
        if (_state.EffectiveScope is CommandPaletteScope.All or CommandPaletteScope.Files &&
            _providers.TryGetValue(CommandPaletteScope.Files, out var fileProvider))
        {
            return fileProvider.Notice;
        }

        return null;
    }

    private string ResolveEmptyText()
    {
        if (_state.EffectiveScope == CommandPaletteScope.All)
            return IsLoadingFiles ? _localization[L10n.PaletteFilesScanning] : _localization[L10n.CommonNoMatchingResults];

        return _providers.TryGetValue(_state.EffectiveScope, out var provider)
            ? provider.GetEmptyText()
            : _localization[L10n.CommonNoMatchingResults];
    }

    private string GetScopeLabel(CommandPaletteScope scope) => scope switch
    {
        CommandPaletteScope.All => _localization[L10n.PaletteScopeAll],
        _ => _providers.TryGetValue(scope, out var provider) ? provider.ScopeLabel : scope.ToString()
    };

    private string GetPlaceholder(CommandPaletteScope scope) => scope switch
    {
        CommandPaletteScope.All => _localization[L10n.PalettePlaceholderAll],
        _ => _providers.TryGetValue(scope, out var provider) ? provider.PlaceholderText : _localization[L10n.PalettePlaceholderAll]
    };

    private static IconKey GetScopeIcon(CommandPaletteScope scope) => scope switch
    {
        CommandPaletteScope.All => AllIconsKeys.General.Search,
        CommandPaletteScope.Commands => AllIconsKeys.General.RunAnything,
        CommandPaletteScope.Files => AllIconsKeys.FileTypes.AnyType,
        CommandPaletteScope.Tools => AllIconsKeys.General.Layout,
        _ => AllIconsKeys.General.Search
    };

    private void CloseInternal(bool executed)
    {
        _store.CloseOverlay();
        _closed.OnNext(executed);
    }

    public void Dispose()
    {
        _storeSubscription.Dispose();
        _subscriptions.Dispose();
        _closed.OnCompleted();
        _closed.Dispose();
    }
}
