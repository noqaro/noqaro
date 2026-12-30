using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Localization;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Chrome;
using R3;

namespace Noqaro.Workbench.Shell.ToolWindows;

internal sealed partial class ToolWindowHost : ObservableObject, IToolWindows, IDisposable
{
    private readonly WorkbenchStore _store;
    private readonly ContributionRegistry _contributions;
    private readonly IUiDispatcher _ui;
    private readonly WorkbenchUiStateStore? _uiState;
    private readonly ILocalization? _localization;
    private readonly ILogger<ToolWindowHost>? _logger;
    private readonly ToolWindowContextRegistry _contexts;
    private readonly Dictionary<ToolWindowId, ToolWindowItemViewModel> _items = [];
    private readonly Dictionary<ContextualToolWindowId, MountedContextualTool> _contextualItems = [];
    private readonly Lock _openStateLock = new();
    private readonly Dictionary<ToolWindowId, ReactiveProperty<bool>> _openById = [];
    private readonly Dictionary<Type, ReactiveProperty<bool>> _openByVmType = [];
    private DisposableBag _subscriptions;
    private readonly Subject<Unit> _orderChanges = new();
    private int _persistOrderVersion;
    private bool _isPersistingOrder;
    private bool _visibilityReconcileScheduled;
    private bool _contextualActivated;
    private bool _shellInitialized;

    public ToolWindowHost(
        WorkbenchStore store,
        ContributionRegistry contributions,
        IUiDispatcher ui,
        WorkbenchUiStateStore? uiState = null,
        ILocalization? localization = null,
        ILogger<ToolWindowHost>? logger = null,
        ToolWindowContextRegistry? contexts = null)
    {
        _store = store;
        _contributions = contributions;
        _ui = ui;
        _uiState = uiState;
        _localization = localization;
        _logger = logger;
        _contexts = contexts ?? new ToolWindowContextRegistry();

        ShowToolCommand = new RelayCommand<ToolWindowId>(id =>
        {
            if (id.IsInitialized)
                Show(id);
        });

        ReconcileToolWindows(_contributions.Current);

        _subscriptions.Add(_contexts.Requests.Subscribe(
            _ui.OnUi<ToolWindowVisibilityRequest>(req =>
            {
                if (req.Show)
                    _ = Show(req.Id);
                else
                    Hide(req.Id);
            })));
        _subscriptions.Add(_store.State.Subscribe(ProjectFromState));
        _subscriptions.Add(_contributions.Subscribe(
            _ui.OnUi<ContributionSnapshot>(ReconcileToolWindows),
            emitCurrent: false));
        if (_uiState is not null)
        {
            _subscriptions.Add(_uiState.ToolWindowOrder
                .Subscribe(_ui.OnUi<ImmutableDictionary<string, ImmutableArray<string>>>(_ =>
                {
                    if (!_isPersistingOrder)
                        ApplySavedOrderAll();
                })));
            _subscriptions.Add(_uiState.ToolWindowSizes
                .Subscribe(_ui.OnUi<ImmutableDictionary<string, double>>(ApplySavedSizes)));
        }
        if (_localization is not null)
            _subscriptions.Add(_localization.Culture.Skip(1).Subscribe(_ => _ui.Post(RefreshLocalizedTitles)));
    }

    internal IUiDispatcher Ui => _ui;
    internal bool IsPersistingOrder => _isPersistingOrder;

    public Observable<Unit> OrderChanges => _orderChanges;

    public ObservableCollection<ToolWindowItemViewModel> Items { get; } = [];

    public bool HasLeftStripe => Items.Any(static i => !i.IsContextual && i.Location is ToolWindowLocation.Left or ToolWindowLocation.Bottom);
    public bool HasRightStripe => Items.Any(static i => i.Location == ToolWindowLocation.Right && i.IsAvailable);

    public IReadOnlyList<ToolWindowItemViewModel> GetItems(ToolWindowLocation location) =>
        Items.Where(i => !i.IsContextual && i.Location == location).ToArray();

    private IReadOnlyList<ToolWindowItemViewModel> GetContextualItems() =>
        _contextualItems.Values
            .Select(static m => m.Item)
            .OrderBy(static i => i.Order)
            .ThenBy(static i => i.ContextualId!.Value.Value, StringComparer.Ordinal)
            .ToArray();

    private ImmutableArray<ContextualToolWindowId> GetVisibleContextualIds() =>
        [.. GetContextualItems()
            .Select(static i => i.ContextualId!.Value)
            .Where(IsContextualAvailable)];

    private bool IsContextualAvailable(ContextualToolWindowId id) =>
        _contextualItems.TryGetValue(id, out var mounted) && mounted.Instance.IsAvailable.CurrentValue;

    [ObservableProperty]
    public partial bool IsLeftPaneVisible { get; private set; }

    [ObservableProperty]
    public partial bool IsRightPaneVisible { get; private set; }

    [ObservableProperty]
    public partial bool IsBottomPaneVisible { get; private set; }

    public IRelayCommand<ToolWindowId> ShowToolCommand { get; }

    public bool Show(ToolWindowId id)
    {
        _ui.VerifyAccess();
        if (!_items.ContainsKey(id) && _contributions.Current.ToolWindowsById.ContainsKey(id))
            ReconcileToolWindows(_contributions.Current);

        if (!_items.TryGetValue(id, out var item) ||
            !_contributions.Current.TryGetToolWindow(id, out var contributionItem))
        {
            return false;
        }

        if (item.View is null)
            item.EnsureView(() => _contributions.Activate(contributionItem.ViewFactory));

        _store.ShowToolWindow(item.Location, item.Id);
        ApplyProjection(_store.Current);
        return true;
    }

    public bool Show<TViewModel>() where TViewModel : class, IToolWindow =>
        _contributions.Current.TryGetToolWindowByViewModel(typeof(TViewModel), out var item) &&
        Show(item.Entry.Id);

    internal bool TryGetActiveToolWindowViewModel(ToolWindowId id, [NotNullWhen(true)] out object? viewModel)
    {
        if (_items.TryGetValue(id, out var item) && item.IsActive && item.ViewModel is { } vm)
        {
            viewModel = vm;
            return true;
        }

        viewModel = null;
        return false;
    }

    internal bool TryGetActiveContextualToolWindowViewModel(ContextualToolWindowId id, [NotNullWhen(true)] out object? viewModel)
    {
        if (_contextualItems.TryGetValue(id, out var mounted) && mounted.Item.IsActive)
        {
            viewModel = mounted.Instance;
            return true;
        }

        viewModel = null;
        return false;
    }

    public void Hide(ToolWindowId id)
    {
        _ui.VerifyAccess();
        if (!_items.TryGetValue(id, out var item))
            return;

        _store.HideToolWindow(item.Location, item.Id);
        ApplyProjection(_store.Current);
    }

    public void Hide<TViewModel>() where TViewModel : class, IToolWindow
    {
        if (_contributions.Current.TryGetToolWindowByViewModel(typeof(TViewModel), out var item))
            Hide(item.Entry.Id);
    }

    public ReadOnlyReactiveProperty<bool> ObserveOpen(ToolWindowId id)
    {
        lock (_openStateLock)
        {
            if (!_openById.TryGetValue(id, out var prop))
            {
                prop = new ReactiveProperty<bool>(IsRegularToolOpenInState(_store.Current, id));
                _openById[id] = prop;
            }
            return prop;
        }
    }

    public ReadOnlyReactiveProperty<bool> ObserveOpen<TViewModel>() where TViewModel : class, IToolWindow
    {
        var vmType = typeof(TViewModel);
        lock (_openStateLock)
        {
            if (!_openByVmType.TryGetValue(vmType, out var prop))
            {
                var initial = _contributions.Current.TryGetToolWindowByViewModel(vmType, out var item) &&
                              IsRegularToolOpenInState(_store.Current, item.Entry.Id);
                prop = new ReactiveProperty<bool>(initial);
                _openByVmType[vmType] = prop;
            }
            return prop;
        }
    }

    internal void Toggle(ToolWindowId id)
    {
        _ui.VerifyAccess();
        if (_items.TryGetValue(id, out var item) && item.IsActive)
        {
            Hide(id);
            return;
        }

        _ = Show(id);
    }

    internal void ShowContextual(ContextualToolWindowId id)
    {
        _ui.VerifyAccess();
        EnsureContextualToolsActivated();
        if (!_contextualItems.TryGetValue(id, out var mounted) || !IsContextualAvailable(id))
            return;

        mounted.EnsureView();
        _store.ShowContextualToolWindow(id, GetVisibleContextualIds());
        ApplyProjection(_store.Current);
    }

    internal void ToggleContextual(ContextualToolWindowId id)
    {
        _ui.VerifyAccess();
        EnsureContextualToolsActivated();
        if (_store.Current.RightPane is { IsVisible: true, ActiveContextualTool: { } activeCtx } && activeCtx == id)
        {
            _store.HideContextualToolWindow(id);
            ApplyProjection(_store.Current);
            return;
        }

        ShowContextual(id);
    }

    internal void InitializeDefaults()
    {
        EnsureContextualToolsActivated();
        if (_uiState?.DockLayout.CurrentValue is { } saved)
        {
            RestoreSavedSlot(ToolWindowLocation.Left, saved.Left);
            RestoreSavedSlot(ToolWindowLocation.Right, saved.Right);
            RestoreSavedSlot(ToolWindowLocation.Bottom, saved.Bottom);
        }
        else
        {
            foreach (var group in _items.Values.Where(item => item.IsVisibleByDefault).GroupBy(item => item.Location))
            {
                if (group.FirstOrDefault() is { } first)
                    _ = Show(first.Id);
            }
        }

        _shellInitialized = true;
        PersistDockLayoutIfNeeded(_store.Current);
    }

    private void RestoreSavedSlot(ToolWindowLocation location, SavedDockPaneSlot? slot)
    {
        if (slot is null ||
            string.IsNullOrWhiteSpace(slot.ActiveToolId) ||
            !ToolWindowId.TryParse(slot.ActiveToolId, null, out var id) ||
            !_items.TryGetValue(id, out var item) ||
            item.Location != location)
        {
            return;
        }

        if (slot.IsVisible)
            _ = Show(id);
        else
            _store.RememberToolWindow(location, id);
    }

    internal void OnPaneResized(ToolWindowItemViewModel item, double size)
    {
        if (!double.IsFinite(size) || size <= 0)
            return;

        var rounded = Math.Round(size);
        if (double.IsFinite(item.PreferredSize) && Math.Abs(item.PreferredSize - rounded) < 0.5)
            return;

        item.PreferredSize = rounded;
        _uiState?.SetToolWindowSizeAsync(item.PersistenceKey, rounded).ObserveBackground();
    }

    internal void TogglePane(ToolWindowLocation location)
    {
        _ui.VerifyAccess();
        var state = _store.Current;

        if (location == ToolWindowLocation.Right)
        {
            EnsureContextualToolsActivated();
            if (state.RightPane.IsVisible)
            {
                if (state.RightPane.ActiveContextualTool is not null)
                    _store.HideContextualToolWindow();
                else
                    _store.ClosePane(ToolWindowLocation.Right);
                ApplyProjection(_store.Current);
                return;
            }

            if (state.RightPane.ActiveContextualTool is { } activeCtx && IsContextualAvailable(activeCtx))
            {
                ShowContextual(activeCtx);
                return;
            }

            if (state.ContextualTools.LastSelected is { } lastCtx && IsContextualAvailable(lastCtx))
            {
                ShowContextual(lastCtx);
                return;
            }

            if ((state.RightPane.ActiveRegularTool ?? state.RightPane.LastRegularTool) is { } lastReg &&
                _items.ContainsKey(lastReg))
            {
                _ = Show(lastReg);
                return;
            }

            if (GetVisibleContextualIds() is [var firstCtx, ..])
            {
                ShowContextual(firstCtx);
                return;
            }

            if (GetItems(ToolWindowLocation.Right).FirstOrDefault() is { } firstReg)
                _ = Show(firstReg.Id);
            return;
        }

        var paneState = location switch
        {
            ToolWindowLocation.Left => state.LeftPane,
            ToolWindowLocation.Bottom => state.BottomPane,
            _ => throw new ArgumentOutOfRangeException(nameof(location))
        };

        if (paneState.IsVisible)
        {
            _store.ClosePane(location);
            ApplyProjection(_store.Current);
            return;
        }

        var target = paneState.ActiveTool is { } remembered && _items.ContainsKey(remembered)
            ? remembered
            : GetItems(location).FirstOrDefault()?.Id;
        if (target is { } id)
            _ = Show(id);
    }

    private void ReconcileToolWindows(ContributionSnapshot snapshot)
    {
        var hadLeft = HasLeftStripe;
        var hadRight = HasRightStripe;
        var changed = false;
        var savedSizes = _uiState?.ToolWindowSizes.CurrentValue;

        foreach (var id in _items.Keys.ToArray())
        {
            if (snapshot.ToolWindowsById.ContainsKey(id))
                continue;

            var removed = _items[id];
            _store.RemoveToolWindow(removed.Location, id);

            _items.Remove(id);
            Items.Remove(removed);
            removed.Dispose();
            changed = true;
        }

        foreach (var tw in snapshot.ToolWindows)
        {
            if (_items.ContainsKey(tw.Entry.Id))
                continue;

            var slotContext = _contexts.GetOrCreateToolWindow(tw.Entry.Id, tw.Entry.Location);
            var item = new ToolWindowItemViewModel(tw.Entry, _localization, Toggle, _ui, _logger, slotContext);
            if (savedSizes is not null && savedSizes.TryGetValue(item.PersistenceKey, out var savedSize))
                item.PreferredSize = savedSize;

            _items[item.Id] = item;
            Items.Add(item);
            changed = true;
        }

        foreach (var id in _contextualItems.Keys.ToArray())
        {
            if (snapshot.ContextualToolWindowsById.ContainsKey(id))
                continue;

            var removed = _contextualItems[id];
            _store.RemoveContextualToolWindow(id);
            _contextualItems.Remove(id);
            Items.Remove(removed.Item);
            removed.Dispose();
            changed = true;
        }

        if (_contextualActivated)
        {
            foreach (var ctw in snapshot.ContextualToolWindows)
            {
                if (_contextualItems.ContainsKey(ctw.Entry.Id))
                    continue;

                var slotContext = _contexts.GetOrCreateContextualToolWindow(ctw.Entry.Id);
                var instance = _contributions.Activate(ctw.ViewModelFactory);
                var item = new ToolWindowItemViewModel(ctw.Entry, _localization, ToggleContextual, _ui, _logger, slotContext)
                {
                    IsAvailable = instance.IsAvailable.CurrentValue
                };
                if (savedSizes is not null && savedSizes.TryGetValue(item.PersistenceKey, out var savedSize))
                    item.PreferredSize = savedSize;

                var id = ctw.Entry.Id;
                var visibilitySub = instance.IsAvailable
                    .Skip(1)
                    .Subscribe(_ui.OnUi<bool>(available => OnContextualVisibilityChanged(id, available)));

                var mounted = new MountedContextualTool(
                    ctw,
                    instance,
                    item,
                    () => _contributions.Activate(sp => ctw.ViewFactory(sp, instance)),
                    visibilitySub);
                _contextualItems[id] = mounted;
                Items.Add(item);
                changed = true;
            }
        }

        if (changed)
            ApplySavedOrderAll(notify: false);

        ReconcileContextualSelection();
        ApplyProjection(_store.Current);

        if (hadLeft != HasLeftStripe)
            OnPropertyChanged(nameof(HasLeftStripe));
        if (hadRight != HasRightStripe)
            OnPropertyChanged(nameof(HasRightStripe));
    }

    private void EnsureContextualToolsActivated()
    {
        if (_contextualActivated)
            return;

        _contextualActivated = true;
        ReconcileToolWindows(_contributions.Current);
    }

    private void OnContextualVisibilityChanged(ContextualToolWindowId id, bool isAvailable)
    {
        if (!_contextualItems.TryGetValue(id, out var mounted))
            return;

        var hadRight = HasRightStripe;
        mounted.Item.IsAvailable = isAvailable;
        if (hadRight != HasRightStripe)
            OnPropertyChanged(nameof(HasRightStripe));

        if (_visibilityReconcileScheduled)
            return;

        _visibilityReconcileScheduled = true;
        _ui.Post(ReconcileContextualVisibility);
    }

    private void ReconcileContextualVisibility()
    {
        _visibilityReconcileScheduled = false;
        ReconcileContextualSelection();
        ApplyProjection(_store.Current);
    }

    private void ReconcileContextualSelection()
    {
        var state = _store.ReconcileContextualToolWindows(GetVisibleContextualIds());
        if (state.RightPane is { IsVisible: true, ActiveContextualTool: { } active } &&
            _contextualItems.TryGetValue(active, out var mounted))
        {
            mounted.EnsureView();
        }
    }

    internal void Reorder(ToolWindowLocation location, IReadOnlyList<ToolWindowId> orderedIds)
    {
        _ui.VerifyAccess();
        var locationItems = GetItems(location);
        if (locationItems.Count <= 1)
            return;

        var seen = new HashSet<ToolWindowId>();
        var reorderedLocation = new List<ToolWindowItemViewModel>(locationItems.Count);
        foreach (var id in orderedIds)
        {
            if (seen.Add(id) && _items.TryGetValue(id, out var item) && item.Location == location)
                reorderedLocation.Add(item);
        }

        foreach (var item in locationItems)
        {
            if (seen.Add(item.Id))
                reorderedLocation.Add(item);
        }

        var desired = BuildOrderedItems(
            location == ToolWindowLocation.Left ? reorderedLocation : GetItems(ToolWindowLocation.Left),
            location == ToolWindowLocation.Bottom ? reorderedLocation : GetItems(ToolWindowLocation.Bottom),
            GetContextualItems(),
            location == ToolWindowLocation.Right ? reorderedLocation : GetItems(ToolWindowLocation.Right));

        if (!Items.SequenceEqual(desired))
        {
            Collections.CollectionSync.Reconcile(Items, desired, ReferenceEqualityComparer.Instance);
            _orderChanges.OnNext(Unit.Default);
        }

        if (_uiState is not null)
        {
            _persistOrderVersion++;
            if (!_isPersistingOrder)
                PersistOrderAsync().ObserveBackground();
        }
    }

    private async Task PersistOrderAsync()
    {
        _isPersistingOrder = true;
        try
        {
            while (_uiState is not null)
            {
                var version = _persistOrderVersion;
                var current = _uiState.ToolWindowOrder.CurrentValue;
                var next = current
                    .SetItem(nameof(ToolWindowLocation.Left), GetItems(ToolWindowLocation.Left).Select(static i => i.Id.Value).ToImmutableArray())
                    .SetItem(nameof(ToolWindowLocation.Bottom), GetItems(ToolWindowLocation.Bottom).Select(static i => i.Id.Value).ToImmutableArray())
                    .SetItem(nameof(ToolWindowLocation.Right), GetItems(ToolWindowLocation.Right).Select(static i => i.Id.Value).ToImmutableArray());

                var changed = false;
                foreach (var kvp in next)
                {
                    if (!current.TryGetValue(kvp.Key, out var existing) || !existing.SequenceEqual(kvp.Value))
                    {
                        changed = true;
                        break;
                    }
                }

                if (changed)
                    await _uiState.SetToolWindowOrderAsync(next).ConfigureAwait(true);

                if (_persistOrderVersion == version)
                    break;
            }
        }
        finally
        {
            _isPersistingOrder = false;
        }
    }

    private void ApplySavedOrderAll(bool notify = true)
    {
        var desired = BuildOrderedItems(
            OrderBySaved(ToolWindowLocation.Left),
            OrderBySaved(ToolWindowLocation.Bottom),
            GetContextualItems(),
            OrderBySaved(ToolWindowLocation.Right));

        if (Items.SequenceEqual(desired))
            return;

        Collections.CollectionSync.Reconcile(Items, desired, ReferenceEqualityComparer.Instance);
        if (notify)
            _orderChanges.OnNext(Unit.Default);
    }

    private void ApplySavedSizes(ImmutableDictionary<string, double> sizes)
    {
        if (sizes.IsEmpty)
            return;

        foreach (var item in Items)
        {
            if (sizes.TryGetValue(item.PersistenceKey, out var size))
                item.PreferredSize = size;
        }
    }

    private ToolWindowItemViewModel[] OrderBySaved(ToolWindowLocation location)
    {
        var collection = GetItems(location);
        if (collection.Count <= 1)
            return [.. collection];

        var savedMap = _uiState?.ToolWindowOrder.CurrentValue;
        var savedIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        if (savedMap is not null && savedMap.TryGetValue(location.ToString(), out var savedIds) && !savedIds.IsDefaultOrEmpty)
        {
            for (var i = 0; i < savedIds.Length; i++)
                savedIndices.TryAdd(savedIds[i], i);
        }

        return
        [
            .. collection
                .OrderBy(item => savedIndices.TryGetValue(item.Id.Value, out var idx) ? idx : int.MaxValue)
                .ThenBy(item => item.Order)
                .ThenBy(item => item.Id.Value, StringComparer.Ordinal)
        ];
    }

    private static ToolWindowItemViewModel[] BuildOrderedItems(
        IReadOnlyList<ToolWindowItemViewModel> left,
        IReadOnlyList<ToolWindowItemViewModel> bottom,
        IReadOnlyList<ToolWindowItemViewModel> contextual,
        IReadOnlyList<ToolWindowItemViewModel> right) =>
        [.. left, .. bottom, .. contextual, .. right];

    private void ProjectFromState(WorkbenchState _) =>
        _ui.Post(() => ApplyProjection(_store.Current));

    private bool IsRegularToolOpenInState(WorkbenchState state, ToolWindowId id)
    {
        if (!_items.TryGetValue(id, out var item))
            return false;

        return item.Location switch
        {
            ToolWindowLocation.Left => state.LeftPane.IsVisible && state.LeftPane.ActiveTool == id,
            ToolWindowLocation.Bottom => state.BottomPane.IsVisible && state.BottomPane.ActiveTool == id,
            ToolWindowLocation.Right => state.RightPane.IsVisible && state.RightPane.ActiveRegularTool == id,
            _ => false
        };
    }

    private void ApplyProjection(WorkbenchState state)
    {
        IsLeftPaneVisible = state.LeftPane.IsVisible;
        IsRightPaneVisible = state.RightPane.IsVisible;
        IsBottomPaneVisible = state.BottomPane.IsVisible;

        foreach (var item in Items)
        {
            if (item.IsContextual)
            {
                item.IsActive = state.RightPane.IsVisible &&
                                state.RightPane.ActiveContextualTool == item.ContextualId &&
                                item.IsAvailable;
                continue;
            }

            item.IsActive = IsRegularToolOpenInState(state, item.Id);
        }

        SyncObservedOpenStates(state);
        PersistDockLayoutIfNeeded(state);
    }

    private void PersistDockLayoutIfNeeded(WorkbenchState state)
    {
        if (!_shellInitialized || _uiState is null)
            return;

        // Contextual right panes are transient to active editor context; persist regular right tool slots only.
        var rightRegularId = state.RightPane.ActiveRegularTool ?? state.RightPane.LastRegularTool;
        var rightRegularVisible = state.RightPane.IsVisible && state.RightPane.ActiveRegularTool is not null;

        var snapshot = new SavedDockLayoutState(
            new SavedDockPaneSlot(state.LeftPane.ActiveTool?.Value, state.LeftPane.IsVisible),
            new SavedDockPaneSlot(rightRegularId?.Value, rightRegularVisible),
            new SavedDockPaneSlot(state.BottomPane.ActiveTool?.Value, state.BottomPane.IsVisible));

        _uiState.SetDockLayoutAsync(snapshot).ObserveBackground();
    }

    private void SyncObservedOpenStates(WorkbenchState state)
    {
        var snapshot = _contributions.Current;
        lock (_openStateLock)
        {
            foreach (var (id, prop) in _openById)
                prop.Value = IsRegularToolOpenInState(state, id);

            foreach (var (vmType, prop) in _openByVmType)
            {
                var isOpen = snapshot.TryGetToolWindowByViewModel(vmType, out var item) &&
                             IsRegularToolOpenInState(state, item.Entry.Id);
                prop.Value = isOpen;
            }
        }
    }

    private void RefreshLocalizedTitles()
    {
        if (_localization is null)
            return;

        foreach (var item in _items.Values)
            item.RefreshTitle(_localization);
        foreach (var mounted in _contextualItems.Values)
            mounted.Item.RefreshTitle(_localization);
    }

    internal async Task<bool> CanShutdownAsync()
    {
        foreach (var item in _items.Values)
        {
            if (!await item.CanCloseAsync())
                return false;
        }

        foreach (var mounted in _contextualItems.Values)
        {
            if (!await mounted.CanCloseAsync())
                return false;
        }

        return true;
    }

    public void Dispose()
    {
        _subscriptions.Dispose();
        _orderChanges.OnCompleted();
        _orderChanges.Dispose();
        foreach (var item in _items.Values)
            item.Dispose();
        _items.Clear();
        foreach (var mounted in _contextualItems.Values)
            mounted.Dispose();
        _contextualItems.Clear();
        Items.Clear();
        _contexts.Dispose();

        lock (_openStateLock)
        {
            foreach (var prop in _openById.Values)
                prop.Dispose();
            _openById.Clear();
            foreach (var prop in _openByVmType.Values)
                prop.Dispose();
            _openByVmType.Clear();
        }
    }

    private sealed class MountedContextualTool(
        ContextualToolWindowContributionItem contribution,
        IContextualToolWindow instance,
        ToolWindowItemViewModel item,
        Func<ViewActivation> activateView,
        IDisposable visibilitySubscription) : IDisposable
    {
        public ContextualToolWindowEntry Entry => contribution.Entry;
        public IContextualToolWindow Instance => instance;
        public ToolWindowItemViewModel Item { get; } = item;

        public void EnsureView() => Item.EnsureView(activateView);

        public Task<bool> CanCloseAsync() =>
            instance is IGuardClose guard ? guard.CanCloseAsync() : Task.FromResult(true);

        public void Dispose()
        {
            visibilitySubscription.Dispose();
            Item.Dispose();
            if (instance is Control && instance is IDisposable disposable)
                disposable.Dispose();
        }
    }
}

public sealed partial class ToolWindowItemViewModel : ObservableObject, IDisposable
{
    private readonly IUiDispatcher _ui;
    private readonly ILogger? _logger;
    private readonly ToolWindowSlotContextBase? _slotContext;
    private readonly CancellationTokenSource? _fallbackCts;
    private ViewLifecycleSlot? _lifecycleSlot;
    private ILocalization? _localization;
    private ILocalization? _scopedLocalization;

    internal ToolWindowItemViewModel(
        ToolWindowEntry registration,
        ILocalization? localization,
        Action<ToolWindowId> toggle,
        IUiDispatcher? ui = null,
        ILogger? logger = null,
        ToolWindowSlotContext? slotContext = null)
    {
        _ui = ui ?? ImmediateUiDispatcher.Instance;
        _logger = logger;
        _slotContext = slotContext;
        _fallbackCts = slotContext is null ? new CancellationTokenSource() : null;
        _localization = localization;
        _scopedLocalization = CreateOwnerLocalization(localization, registration.Id.Owner);
        Id = registration.Id;
        PaneKey = registration.Id;
        PersistenceKey = registration.Id.Value;
        TitleKey = registration.Title;
        Title = localization is null ? TitleKey.Key.Value : localization[TitleKey];
        Location = registration.Location;
        Icon = registration.Icon.Or(IntellijIcons.General.Layout);
        Order = registration.Order;
        IsVisibleByDefault = registration.IsVisibleByDefault;
        Chrome = slotContext?.Chrome ?? new ToolWindowChrome();
        ToggleCommand = new RelayCommand(() => toggle(Id));
    }

    internal ToolWindowItemViewModel(
        ContextualToolWindowEntry registration,
        ILocalization? localization,
        Action<ContextualToolWindowId> toggle,
        IUiDispatcher? ui = null,
        ILogger? logger = null,
        ContextualToolWindowSlotContext? slotContext = null)
    {
        _ui = ui ?? ImmediateUiDispatcher.Instance;
        _logger = logger;
        _slotContext = slotContext;
        _fallbackCts = slotContext is null ? new CancellationTokenSource() : null;
        _localization = localization;
        _scopedLocalization = CreateOwnerLocalization(localization, registration.Id.Owner);
        ContextualId = registration.Id;
        PaneKey = registration.Id;
        PersistenceKey = registration.Id.Value;
        IsContextual = true;
        TitleKey = registration.Title;
        Title = localization is null ? TitleKey.Key.Value : localization[TitleKey];
        Location = ToolWindowLocation.Right;
        Icon = registration.Icon.Or(IntellijIcons.General.Layout);
        Order = registration.Order;
        Chrome = slotContext?.Chrome ?? new ToolWindowChrome();
        ToggleCommand = new RelayCommand(() => toggle(registration.Id));
    }

    public ToolWindowId Id { get; }
    public ContextualToolWindowId? ContextualId { get; }
    internal object PaneKey { get; }
    internal string PersistenceKey { get; }
    public bool IsContextual { get; }
    public ScopedLocalizationKey TitleKey { get; }
    internal ExtensionId OwnerId => IsContextual ? ContextualId!.Value.Owner : Id.Owner;

    [ObservableProperty]
    public partial string Title { get; private set; }

    [ObservableProperty]
    public partial int LocalizationVersion { get; private set; }

    internal void RefreshTitle(ILocalization localization)
    {
        _localization = localization;
        _scopedLocalization = CreateOwnerLocalization(localization, OwnerId);
        Title = localization[TitleKey];
        LocalizationVersion++;
    }

    internal string ResolveText(LocalizedText text) => text.Value switch
    {
        LocalizationKey key when key.IsInitialized => LocalizeKey(key),
        string literal => literal,
        _ => string.Empty
    };

    private string LocalizeKey(LocalizationKey key)
    {
        if (_scopedLocalization is not null)
            return _scopedLocalization[key];
        if (_localization is not null)
            return _localization[new ScopedLocalizationKey(OwnerId, key)];
        return key.Value;
    }

    private static ILocalization? CreateOwnerLocalization(ILocalization? localization, ExtensionId owner) =>
        localization is LocalizationService svc ? svc.CreateScoped(owner) : localization;

    internal CancellationToken LifetimeToken =>
        _slotContext?.Closed ?? _fallbackCts!.Token;

    internal void LogChromeError(Exception ex) =>
        _logger?.LogError(ex, "Tool window '{ToolWindowKey}' chrome action failed.", PersistenceKey);

    public ToolWindowLocation Location { get; }
    public IconSource Icon { get; }
    public int Order { get; }
    public bool IsVisibleByDefault { get; }

    [ObservableProperty]
    public partial bool IsAvailable { get; internal set; } = true;

    [ObservableProperty]
    public partial bool IsActive { get; internal set; }

    partial void OnIsActiveChanged(bool value) =>
        _slotContext?.SetOpen(value);

    [ObservableProperty]
    public partial double PreferredSize { get; internal set; } = double.NaN;

    [ObservableProperty]
    public partial Control? View { get; internal set; }

    internal object? ViewModel => _lifecycleSlot?.ViewModel;

    [ObservableProperty]
    public partial ToolWindowChrome? Chrome { get; private set; }

    public IRelayCommand ToggleCommand { get; }

    internal void EnsureView(Func<ViewActivation> create)
    {
        if (_lifecycleSlot is not null)
            return;

        var activation = create();
        _lifecycleSlot = new ViewLifecycleSlot(
            activation,
            ownedCts: null,
            closedToken: LifetimeToken,
            ui: _ui,
            onViewChanged: nextView => View = nextView,
            slotId: PersistenceKey,
            logger: _logger);
        View = _lifecycleSlot.CurrentView;
    }

    internal Task<bool> CanCloseAsync() =>
        _lifecycleSlot is not null ? _lifecycleSlot.CanCloseAsync() : Task.FromResult(true);

    public void Dispose()
    {
        _slotContext?.Dispose();
        if (_fallbackCts is not null)
        {
            _fallbackCts.Cancel();
            _fallbackCts.Dispose();
        }
        if (_lifecycleSlot is { } slot)
        {
            _lifecycleSlot = null;
            var task = slot.DisposeAsync();
            if (!task.IsCompleted)
                task.AsTask().ObserveBackground();
        }
        View = null;
        Chrome = null;
    }
}
