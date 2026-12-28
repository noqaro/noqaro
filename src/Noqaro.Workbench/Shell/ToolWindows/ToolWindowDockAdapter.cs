using System.Collections.Immutable;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Docking;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench.Shell.ToolWindows;

internal static class ToolWindowDockAdapter
{
    public static readonly AttachedProperty<ToolWindowHost?> SourceProperty =
        AvaloniaProperty.RegisterAttached<JewelDock, ToolWindowHost?>("Source", typeof(ToolWindowDockAdapter));

    private static readonly AttachedProperty<BindingAttachment?> AttachmentProperty =
        AvaloniaProperty.RegisterAttached<JewelDock, BindingAttachment?>("Attachment", typeof(ToolWindowDockAdapter));

    static ToolWindowDockAdapter()
    {
        SourceProperty.Changed.AddClassHandler<JewelDock>((dock, args) =>
        {
            dock.GetValue(AttachmentProperty)?.Dispose();
            dock.SetValue(AttachmentProperty, null);

            if (args.NewValue is ToolWindowHost host)
                dock.SetValue(AttachmentProperty, new BindingAttachment(dock, host));
        });
    }

    public static void SetSource(JewelDock dock, ToolWindowHost? value) => dock.SetValue(SourceProperty, value);
    public static ToolWindowHost? GetSource(JewelDock dock) => dock.GetValue(SourceProperty);

    private sealed class BindingAttachment : IDisposable
    {
        private readonly JewelDock _dock;
        private readonly ToolWindowHost _host;
        private readonly IDisposable _orderSubscription;
        private readonly IDisposable _reorderSubscription;
        private readonly Dictionary<object, PaneEntry> _entries = [];
        private bool _disposed;
        private bool _syncingOrder;

        public BindingAttachment(JewelDock dock, ToolWindowHost host)
        {
            _dock = dock;
            _host = host;

            foreach (var item in host.Items)
                Attach(item);
            SyncPaneOrder();

            _host.Items.CollectionChanged += OnCollectionChanged;
            _orderSubscription = _host.OrderChanges.Subscribe(_ => OnHostOrderChanged());
            _reorderSubscription = _dock.LocationPanesReordered.Subscribe(e => OnDockLocationPanesReordered(e.Location, e.Panes));
            _dock.DetachedFromVisualTree += OnDockDetached;
        }

        private void OnDockDetached(object? sender, VisualTreeAttachmentEventArgs e) => Dispose();

        private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Move)
            {
                if (!_syncingOrder)
                {
                    if (_host.Ui.CheckAccess())
                        SyncPaneOrder();
                    else
                        _host.Ui.Post(SyncPaneOrder);
                }

                return;
            }

            var oldItems = e.OldItems?.Cast<ToolWindowItemViewModel>().ToArray();
            var newItems = e.NewItems?.Cast<ToolWindowItemViewModel>().ToArray();
            var action = e.Action;

            if (_host.Ui.CheckAccess())
                ApplyCollectionChanged(action, oldItems, newItems);
            else
                _host.Ui.Post(() => ApplyCollectionChanged(action, oldItems, newItems));
        }

        private void ApplyCollectionChanged(
            NotifyCollectionChangedAction action,
            ToolWindowItemViewModel[]? oldItems,
            ToolWindowItemViewModel[]? newItems)
        {
            if (_disposed)
                return;

            if (action == NotifyCollectionChangedAction.Reset)
            {
                var currentKeys = _host.Items.Select(static i => i.PaneKey).ToHashSet();
                foreach (var key in _entries.Keys.Where(key => !currentKeys.Contains(key)).ToArray())
                    Detach(key);
                foreach (var item in _host.Items)
                    Attach(item);
            }
            else
            {
                if (oldItems is not null)
                {
                    foreach (var item in oldItems)
                        Detach(item.PaneKey);
                }

                if (newItems is not null)
                {
                    foreach (var item in newItems)
                        Attach(item);
                }
            }

            SyncPaneOrder();
        }

        private void OnHostOrderChanged()
        {
            if (_host.Ui.CheckAccess())
                SyncPaneOrder();
            else
                _host.Ui.Post(SyncPaneOrder);
        }

        private void OnDockLocationPanesReordered(DockLocation location, IReadOnlyList<JewelDockPane> panes)
        {
            if (_disposed || _syncingOrder)
                return;

            var ids = panes
                .Select(static p => p.PaneKey is ToolWindowId id ? id : default)
                .Where(static id => id.IsInitialized)
                .ToArray();

            _syncingOrder = true;
            try
            {
                _host.Reorder(MapLocation(location), ids);
            }
            finally
            {
                _syncingOrder = false;
            }

            SyncPaneOrder();
        }

        private void SyncPaneOrder()
        {
            if (_disposed || _syncingOrder)
                return;

            var desired = _host.Items
                .Select(item => _entries.TryGetValue(item.PaneKey, out var entry) ? entry.Pane : null)
                .Where(static p => p is not null)
                .Cast<JewelDockPane>()
                .ToArray();

            _syncingOrder = true;
            try
            {
                _dock.ReorderPanes(desired);
            }
            finally
            {
                _syncingOrder = false;
            }
        }

        private void Attach(ToolWindowItemViewModel item)
        {
            if (_disposed || _entries.ContainsKey(item.PaneKey))
                return;

            DetachVisualParent(item.View);

            var pane = new JewelDockPane
            {
                PaneKey = item.PaneKey,
                Title = item.Title,
                Icon = WorkbenchIcons.ResolveIconKey(item.Icon, IntellijIcons.General.Layout),
                Location = MapLocation(item.Location),
                IsContextual = item.IsContextual,
                IsAvailable = item.IsAvailable,
                Size = item.PreferredSize,
                MinSize = item.Location switch
                {
                    ToolWindowLocation.Left => 160,
                    ToolWindowLocation.Right => 220,
                    _ => 120
                },
                ToggleCommand = item.ToggleCommand,
                IsExpanded = item.IsActive,
                Content = item.View
            };

            var entry = new PaneEntry(pane, item, _host, () => _disposed);
            _entries[item.PaneKey] = entry;
            _dock.Panes.Add(pane);
        }

        private static void DetachVisualParent(Avalonia.Controls.Control? control)
        {
            if (control?.GetVisualParent() is Avalonia.Controls.Presenters.ContentPresenter presenter)
            {
                presenter.Content = null;
                presenter.UpdateChild();
            }
            else if (control?.GetVisualParent() is Avalonia.Controls.Panel panel)
            {
                panel.Children.Remove(control);
            }
        }

        private void Detach(object key)
        {
            if (_entries.Remove(key, out var entry))
            {
                entry.Dispose();
                entry.Pane.ReleaseContentControls();
                _dock.Panes.Remove(entry.Pane);
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            _dock.DetachedFromVisualTree -= OnDockDetached;
            _reorderSubscription.Dispose();
            _orderSubscription.Dispose();
            _host.Items.CollectionChanged -= OnCollectionChanged;
            foreach (var id in _entries.Keys.ToArray())
            {
                if (_entries.Remove(id, out var entry))
                {
                    entry.Dispose();
                    if (_host.Ui.CheckAccess())
                    {
                        entry.Pane.ReleaseContentControls();
                        _dock.Panes.Remove(entry.Pane);
                    }
                }
            }
        }

        private static DockLocation MapLocation(ToolWindowLocation location) => location switch
        {
            ToolWindowLocation.Left => DockLocation.Left,
            ToolWindowLocation.Right => DockLocation.Right,
            ToolWindowLocation.Bottom => DockLocation.Bottom,
            _ => throw new ArgumentOutOfRangeException(nameof(location), location, null)
        };

        private static ToolWindowLocation MapLocation(DockLocation location) => location switch
        {
            DockLocation.Left => ToolWindowLocation.Left,
            DockLocation.Right => ToolWindowLocation.Right,
            DockLocation.Bottom => ToolWindowLocation.Bottom,
            _ => throw new ArgumentOutOfRangeException(nameof(location), location, null)
        };
    }

    private sealed class PaneEntry : IDisposable
    {
        private readonly ToolWindowHost _host;
        private readonly IUiDispatcher _ui;
        private readonly Func<bool> _isOwnerDisposed;
        private readonly PropertyChangedEventHandler _propertyHandler;
        private readonly EventHandler<AvaloniaPropertyChangedEventArgs> _panePropertyHandler;
        private DisposableBag _chromeSubscriptions;
        private bool _disposed;
        private bool _syncingSize;

        public PaneEntry(
            JewelDockPane pane,
            ToolWindowItemViewModel item,
            ToolWindowHost host,
            Func<bool> isOwnerDisposed)
        {
            Pane = pane;
            Item = item;
            _host = host;
            _ui = host.Ui;
            _isOwnerDisposed = isOwnerDisposed;

            _propertyHandler = (_, e) =>
            {
                if (_disposed || _isOwnerDisposed())
                    return;

                if (_ui.CheckAccess())
                    SyncProperty(e.PropertyName);
                else
                    _ui.Post(() => SyncProperty(e.PropertyName));
            };

            _panePropertyHandler = (_, e) =>
            {
                if (_disposed || _isOwnerDisposed() || _syncingSize)
                    return;

                if (e.Property == JewelDockPane.SizeProperty)
                    _host.OnPaneResized(Item, Pane.Size);
            };

            Item.PropertyChanged += _propertyHandler;
            Pane.PropertyChanged += _panePropertyHandler;
            BindChrome(Item.Chrome);
        }

        public JewelDockPane Pane { get; }
        public ToolWindowItemViewModel Item { get; }

        private void SyncProperty(string? propertyName)
        {
            if (_disposed || _isOwnerDisposed())
                return;

            switch (propertyName)
            {
                case nameof(ToolWindowItemViewModel.Title):
                    Pane.Title = Item.Title;
                    break;
                case nameof(ToolWindowItemViewModel.IsAvailable):
                    Pane.IsAvailable = Item.IsAvailable;
                    break;
                case nameof(ToolWindowItemViewModel.IsActive):
                    Pane.IsExpanded = Item.IsActive;
                    break;
                case nameof(ToolWindowItemViewModel.PreferredSize):
                    _syncingSize = true;
                    try
                    {
                        Pane.Size = Item.PreferredSize;
                    }
                    finally
                    {
                        _syncingSize = false;
                    }
                    break;
                case nameof(ToolWindowItemViewModel.View):
                    if (!ReferenceEquals(Pane.Content, Item.View))
                    {
                        if (Item.View?.GetVisualParent() is Avalonia.Controls.Presenters.ContentPresenter presenter)
                        {
                            presenter.Content = null;
                            presenter.UpdateChild();
                        }
                        else if (Item.View?.GetVisualParent() is Avalonia.Controls.Panel panel)
                        {
                            panel.Children.Remove(Item.View);
                        }
                        Pane.Content = Item.View;
                    }
                    break;
                case nameof(ToolWindowItemViewModel.Chrome):
                    BindChrome(Item.Chrome);
                    break;
                case nameof(ToolWindowItemViewModel.LocalizationVersion):
                    RefreshLocalizedChrome();
                    break;
            }
        }

        private void BindChrome(ToolWindowChrome? chrome)
        {
            _chromeSubscriptions.Dispose();
            _chromeSubscriptions = default;

            if (chrome is null)
            {
                Pane.PaneHeader = DockPaneHeader.Empty;
                Pane.ToolbarActions = [];
                Pane.OverflowActions = [];
                Pane.AlwaysShowActions = false;
                return;
            }

            _chromeSubscriptions.Add(chrome.Header.Subscribe(header =>
            {
                RunOnUi(() => Pane.PaneHeader = MapHeader(header, Item));
            }));
            _chromeSubscriptions.Add(chrome.Actions.Subscribe(actions =>
            {
                RunOnUi(() => Pane.ToolbarActions = MapToolbarActions(actions, Item));
            }));
            _chromeSubscriptions.Add(chrome.OverflowActions.Subscribe(overflow =>
            {
                RunOnUi(() => Pane.OverflowActions = MapMenuActions(overflow, Item));
            }));
            _chromeSubscriptions.Add(chrome.AlwaysShowActions.Subscribe(alwaysShow =>
            {
                RunOnUi(() => Pane.AlwaysShowActions = alwaysShow);
            }));
        }

        private void RefreshLocalizedChrome()
        {
            if (Item.Chrome is not { } chrome)
                return;

            Pane.PaneHeader = MapHeader(chrome.Header.CurrentValue, Item);
            Pane.ToolbarActions = MapToolbarActions(chrome.Actions.CurrentValue, Item);
            Pane.OverflowActions = MapMenuActions(chrome.OverflowActions.CurrentValue, Item);
        }

        private void RunOnUi(Action action)
        {
            if (_disposed || _isOwnerDisposed())
                return;

            if (_ui.CheckAccess())
                action();
            else
                _ui.Post(() =>
                {
                    if (!_disposed && !_isOwnerDisposed())
                        action();
                });
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Item.PropertyChanged -= _propertyHandler;
            Pane.PropertyChanged -= _panePropertyHandler;
            _chromeSubscriptions.Dispose();
            _chromeSubscriptions = default;
        }
    }

    private static DockPaneHeader MapHeader(ToolWindowHeader header, ToolWindowItemViewModel item) =>
        header.Value switch
        {
            ToolWindowTitleHeader title => new DockPaneTitleHeader(
                title.Subtitle is { } sub ? item.ResolveText(sub) : null),
            ToolWindowTabsHeader tabs => new DockPaneTabsHeader(
                tabs.Tabs.IsEmpty
                    ? []
                    : [.. tabs.Tabs.Select(t => new DockPaneTab(
                        t.Id,
                        item.ResolveText(t.Title),
                        t.IsClosable,
                        t.IsPinned,
                        t.IsDirty,
                        t.ToolTip is { } tip ? item.ResolveText(tip) : null))],
                tabs.ActiveTabId,
                tabs.OnSelect,
                tabs.OnClose,
                tabs.AddTabAction is { } add ? MapCommand(add, item) : null),
            _ => DockPaneHeader.Empty
        };

    private static ImmutableArray<DockPaneToolbarItem> MapToolbarActions(
        ImmutableArray<ToolWindowToolbarItem> items,
        ToolWindowItemViewModel owner)
    {
        if (items.IsDefaultOrEmpty)
            return [];

        var builder = ImmutableArray.CreateBuilder<DockPaneToolbarItem>(items.Length);
        foreach (var entry in items)
        {
            switch (entry.Value)
            {
                case ToolWindowCommandItem cmd:
                    builder.Add(MapCommand(cmd, owner));
                    break;
                case ToolWindowToggleItem toggle:
                    builder.Add(MapToggle(toggle, owner));
                    break;
            }
        }
        return builder.MoveToImmutable();
    }

    private static ImmutableArray<DockPaneMenuItem> MapMenuActions(
        ImmutableArray<ToolWindowMenuItem> items,
        ToolWindowItemViewModel owner)
    {
        if (items.IsDefaultOrEmpty)
            return [];

        var builder = ImmutableArray.CreateBuilder<DockPaneMenuItem>(items.Length);
        foreach (var entry in items)
        {
            switch (entry.Value)
            {
                case ToolWindowCommandItem cmd:
                    builder.Add(MapCommand(cmd, owner));
                    break;
                case ToolWindowToggleItem toggle:
                    builder.Add(MapToggle(toggle, owner));
                    break;
                case ToolWindowSeparatorItem:
                    builder.Add(DockPaneSeparatorItem.Instance);
                    break;
            }
        }
        return builder.MoveToImmutable();
    }

    private static DockPaneCommandItem MapCommand(ToolWindowCommandItem cmd, ToolWindowItemViewModel owner) => new(
        owner.ResolveText(cmd.Title),
        new LoggedPaneCommand(cmd, owner),
        cmd.Icon.IsSpecified ? WorkbenchIcons.ResolveIconKey(cmd.Icon, IntellijIcons.General.RunAnything) : null,
        cmd.GestureHint is { } hint ? Avalonia.Input.KeyGesture.Parse(hint.Value) : null);

    private static DockPaneToggleItem MapToggle(ToolWindowToggleItem toggle, ToolWindowItemViewModel owner) => new(
        owner.ResolveText(toggle.Title),
        toggle.IsChecked,
        toggle.IsEnabled,
        toggle.Icon.IsSpecified ? WorkbenchIcons.ResolveIconKey(toggle.Icon, IntellijIcons.General.RunAnything) : null,
        toggle.GestureHint is { } hint ? Avalonia.Input.KeyGesture.Parse(hint.Value) : null,
        next => ObserveAsync(toggle.ToggleAsync(next, owner.LifetimeToken), owner));

    private static void ObserveAsync(Task task, ToolWindowItemViewModel owner)
    {
        if (task.IsCompletedSuccessfully)
            return;

        _ = ObserveCoreAsync(task, owner);

        static async Task ObserveCoreAsync(Task pending, ToolWindowItemViewModel target)
        {
            try
            {
                await pending.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                target.LogChromeError(ex);
            }
        }
    }

    private sealed class LoggedPaneCommand(ToolWindowCommandItem source, ToolWindowItemViewModel owner) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add => source.Command.CanExecuteChanged += value;
            remove => source.Command.CanExecuteChanged -= value;
        }

        public bool CanExecute(object? parameter) => source.Command.CanExecute(parameter);

        public void Execute(object? parameter)
        {
            if (!CanExecute(parameter))
                return;

            Task task = source.Command is IAsyncRelayCommand asyncRelay
                ? asyncRelay.ExecuteAsync(parameter)
                : source.ExecuteAsync(owner.LifetimeToken);
            ObserveAsync(task, owner);
        }
    }
}
