using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Features.Terminal;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Storage;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Features.CommandPalette;
using Noqaro.Workbench.Features.Keyboard;
using Noqaro.Workbench.Shell.Chrome;
using Noqaro.Workbench.Shell.Docking;
using Noqaro.Workbench.Shell.Notifications;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;
using R3;

namespace Noqaro.Workbench.Shell;

public partial class MainWindow : DecoratedWindow
{
    private readonly MainViewModel _model = null!;
    private readonly CommandPaletteViewModel _commandPalette = null!;
    private readonly WorkbenchStore _store = null!;
    private readonly DocumentCloseCoordinator _editorWorkbench = null!;
    private readonly KeyboardShortcutRouter _shortcutRouter = null!;
    private readonly KeyBindingService _keyBindings = null!;
    private readonly ICommandTargetProvider _commandTargets = null!;
    private readonly WindowFocusService _focusService = null!;
    private readonly WorkbenchDropHandler _dropHandler = null!;
    private readonly WorkbenchRestartSignal _restartSignal = null!;
    private readonly ILogger<MainWindow> _logger = null!;

    private const string OverlayWindowGroupKey = "noqaro.workbench.overlay";
    private const string NotificationsWindowGroupKey = "noqaro.workbench.notifications";

    private static bool IsWaylandSession =>
        OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    private IInputElement? _paletteReturnFocus;
    private PopupWindow? _overlayWindow;
    private PopupWindow? _notificationsWindow;
    private NotificationDrawerView? _activeNotificationDrawer;
    private long _notificationsDeactivateClosedTick;
    private bool _promotingNotificationsPopup;
    private Action? _detachWaylandNotificationsPopup;
    private CommandPalette? _activeCommandPalette;
    private EditorSwitcher? _activeEditorSwitcher;
    private readonly CancellationTokenSource _windowCts = new();
    private DisposableBag _subscriptions;

    internal CommandPalette? ActiveCommandPalette => _activeCommandPalette;
    internal EditorSwitcher? ActiveEditorSwitcher => _activeEditorSwitcher;
    internal NotificationDrawerView? ActiveNotificationDrawer => _activeNotificationDrawer;
    internal PopupWindow? ActiveNotificationsWindow => _notificationsWindow;

    public MainWindow()
    {
        InitializeComponent();
    }

    internal MainWindow(
        MainViewModel viewModel,
        CommandPaletteViewModel commandPalette,
        MainWindowServices services)
    {
        _model = viewModel;
        _commandPalette = commandPalette;
        _store = services.Store;
        _editorWorkbench = services.CloseCoordinator;
        _shortcutRouter = services.ShortcutRouter;
        _keyBindings = services.KeyBindings;
        _commandTargets = services.CommandTargets;
        _focusService = services.FocusService;
        _dropHandler = services.DropHandler;
        _restartSignal = services.RestartSignal;
        _logger = services.Logger;

        var ui = services.Ui;
        _subscriptions.Add(services.WindowHost.Attach(this));

        InitializeComponent();
        Title = services.Product.DisplayName;

        DataContext = _model;

        NotifyCollectionChangedEventHandler panesChanged = (_, _) => RefreshFocusRing();
        Dock.Panes.CollectionChanged += panesChanged;
        _subscriptions.Add(Disposable.Create(() => Dock.Panes.CollectionChanged -= panesChanged));

        RefreshFocusRing();

        _subscriptions.Add(_commandPalette.Closed.Subscribe(OnCommandPaletteClosed));
        _subscriptions.Add(ui.SubscribeState(_store.State, ProjectWorkbenchState));

        PropertyChangedEventHandler statusBarChanged = OnStatusBarPropertyChanged;
        _model.StatusBar.PropertyChanged += statusBarChanged;
        _subscriptions.Add(Disposable.Create(() => _model.StatusBar.PropertyChanged -= statusBarChanged));

        PropertyChangedEventHandler notificationsChanged = OnNotificationsPropertyChanged;
        _model.Notifications.PropertyChanged += notificationsChanged;
        _subscriptions.Add(Disposable.Create(() => _model.Notifications.PropertyChanged -= notificationsChanged));

        AddHandler(KeyDownEvent, OnSwitcherKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, OnSwitcherKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnWindowShortcutKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(MenuBase.OpenedEvent, OnMenuOpened, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(MenuItem.SubmenuOpenedEvent, OnMenuSubmenuOpened, RoutingStrategies.Bubble, handledEventsToo: true);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver, RoutingStrategies.Bubble);
        AddHandler(DragDrop.DropEvent, OnWindowDrop, RoutingStrategies.Bubble);

        Activated += (_, _) =>
        {
            if (!_windowCts.IsCancellationRequested)
                _model.OnWindowActivated(_windowCts.Token);
        };

        _model.InitializeShell();
    }

    protected override async Task<bool> CanCloseAsync()
    {
        var allowed = await _model.ToolWindows.CanShutdownAsync() &&
                      await _editorWorkbench.ShutdownAsync();
        if (!allowed)
            _restartSignal.Cancel();
        return allowed;
    }

    protected override void OnClosed(EventArgs e)
    {
        _windowCts.Cancel();
        CloseOverlayWindow();
        CloseNotificationsWindow();
        DataContext = null;
        _subscriptions.Dispose();
        _windowCts.Dispose();
        base.OnClosed(e);
    }

    private void RefreshFocusRing() =>
        _focusService.Attach(
            this,
            [
                .. Dock.Panes.Where(static p => p.Location == DockLocation.Left),
                DocumentTabs,
                .. Dock.Panes.Where(static p => p.Location == DockLocation.Right),
                .. Dock.Panes.Where(static p => p.Location == DockLocation.Bottom)
            ]);

    private void ProjectWorkbenchState(WorkbenchState state)
    {
        switch (state.Overlay)
        {
            case CommandPaletteOverlay:
                if (_paletteReturnFocus is null)
                    _paletteReturnFocus = GetTopLevel(this)?.FocusManager.GetFocusedElement();
                _shortcutRouter.Reset();
                if (_activeCommandPalette is null)
                    ShowCommandPaletteWindow();
                break;

            case EditorSwitcherOverlay:
                _shortcutRouter.Reset();
                if (_activeEditorSwitcher is null)
                    ShowEditorSwitcherWindow();
                break;

            case NoOverlay:
                CloseOverlayWindow();
                break;
        }
    }

    private void ShowCommandPaletteWindow()
    {
        CloseOverlayWindow();
        var content = new CommandPalette { DataContext = _commandPalette };
        var popup = new PopupWindow { Content = content };
        _overlayWindow = popup;
        _activeCommandPalette = content;
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_overlayWindow, popup))
            {
                _overlayWindow = null;
                _activeCommandPalette = null;
            }
            content.DataContext = null;
            if (_store.Current.Overlay.Value is CommandPaletteOverlay)
                _commandPalette.Dismiss();
        };
        popup.ShowOwned(this, OverlayWindowGroupKey);
    }

    private void ShowEditorSwitcherWindow()
    {
        CloseOverlayWindow();
        var content = new EditorSwitcher { DataContext = _model.EditorSwitcher };
        var popup = new PopupWindow
        {
            Content = content,
            CanDragMove = false,
            CloseOnEscape = false
        };
        popup.AddHandler(KeyDownEvent, OnSwitcherKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        popup.AddHandler(KeyUpEvent, OnSwitcherKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        _overlayWindow = popup;
        _activeEditorSwitcher = content;
        popup.Closed += (_, _) =>
        {
            popup.RemoveHandler(KeyDownEvent, OnSwitcherKeyDown);
            popup.RemoveHandler(KeyUpEvent, OnSwitcherKeyUp);
            if (ReferenceEquals(_overlayWindow, popup))
            {
                _overlayWindow = null;
                _activeEditorSwitcher = null;
            }
            content.DataContext = null;
            if (_store.Current.Overlay.Value is EditorSwitcherOverlay)
                _model.EditorSwitcher.Cancel();
        };
        popup.ShowOwned(this, OverlayWindowGroupKey);
    }

    private void CloseOverlayWindow()
    {
        if (_overlayWindow is not { } popup)
            return;

        _overlayWindow = null;
        _activeCommandPalette = null;
        _activeEditorSwitcher = null;
        popup.Dismiss();
    }

    private void OnNotificationsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NotificationCenterViewModel.IsPopoverOpen))
            return;

        if (_model.Notifications.IsPopoverOpen)
        {
            // Suppress immediate reopen when clicking the Bell button caused the unpinned window to deactivate-close.
            if (NotificationPillButton.IsPointerOver &&
                Environment.TickCount64 - _notificationsDeactivateClosedTick < 250)
            {
                _model.Notifications.IsPopoverOpen = false;
                return;
            }

            if (IsWaylandSession)
                ShowWaylandNotificationsPopup();
            else
                ShowNotificationsWindow(initialPinned: false);
        }
        else
        {
            CloseNotificationsWindow();
        }
    }

    private (JewelPopup Popup, NotificationDrawerView Drawer) CreateNotificationsContent(bool initialPinned)
    {
        var countText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontFeatures = FontFeatureCollection.Parse("+tnum")
        };
        countText.Classes.Add("small");
        countText.Classes.Add("info");
        countText.Bind(TextBlock.TextProperty, new Binding(nameof(NotificationCenterViewModel.DrawerCountText)) { Source = _model.Notifications });
        countText.Bind(IsVisibleProperty, new Binding(nameof(NotificationCenterViewModel.HasDrawerItems)) { Source = _model.Notifications });

        var drawer = new NotificationDrawerView { DataContext = _model.Notifications };
        var jewelPopup = new JewelPopup
        {
            Padding = new Thickness(0),
            CanPin = true,
            IsPinned = initialPinned,
            HeaderContent = countText,
            Content = drawer
        };
        jewelPopup.Bind(JewelPopup.TitleProperty, new Binding(nameof(NotificationCenterViewModel.DrawerTitle)) { Source = _model.Notifications });
        return (jewelPopup, drawer);
    }

    private void ShowWaylandNotificationsPopup()
    {
        if (_notificationsWindow is not null || WaylandNotificationsPopupHost.IsOpen)
            return;

        var (jewelPopup, drawer) = CreateNotificationsContent(initialPinned: false);
        jewelPopup.CloseOnOutsideClick = false;
        jewelPopup.IsOpen = true;
        _activeNotificationDrawer = drawer;

        void OnPopupPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property != JewelPopup.IsPinnedProperty || !jewelPopup.IsPinned)
                return;

            _promotingNotificationsPopup = true;
            CloseWaylandNotificationsPopup();
            _promotingNotificationsPopup = false;
            ShowNotificationsWindow(initialPinned: true);
        }

        void OnHostClosed(object? sender, EventArgs args)
        {
            CloseWaylandNotificationsPopup();
            if (!_promotingNotificationsPopup && _model.Notifications.IsPopoverOpen)
                _model.Notifications.IsPopoverOpen = false;
        }

        jewelPopup.PropertyChanged += OnPopupPropertyChanged;
        WaylandNotificationsPopupHost.Closed += OnHostClosed;
        _detachWaylandNotificationsPopup = () =>
        {
            jewelPopup.PropertyChanged -= OnPopupPropertyChanged;
            WaylandNotificationsPopupHost.Closed -= OnHostClosed;
            if (ReferenceEquals(_activeNotificationDrawer, drawer))
                _activeNotificationDrawer = null;
            drawer.DataContext = null;
            WaylandNotificationsPopupHost.Child = null;
        };

        WaylandNotificationsPopupHost.Child = jewelPopup;
        WaylandNotificationsPopupHost.IsOpen = true;
    }

    private void CloseWaylandNotificationsPopup()
    {
        var detach = _detachWaylandNotificationsPopup;
        _detachWaylandNotificationsPopup = null;
        if (WaylandNotificationsPopupHost.IsOpen)
            WaylandNotificationsPopupHost.IsOpen = false;
        detach?.Invoke();
    }

    private void ShowNotificationsWindow(bool initialPinned)
    {
        if (_notificationsWindow is not null)
            return;

        var (jewelPopup, drawer) = CreateNotificationsContent(initialPinned);
        var popup = new PopupWindow { Content = jewelPopup };
        _notificationsWindow = popup;
        _activeNotificationDrawer = drawer;
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_notificationsWindow, popup))
            {
                _notificationsWindow = null;
                _activeNotificationDrawer = null;
                if (popup.ClosedByDeactivation)
                    _notificationsDeactivateClosedTick = Environment.TickCount64;
            }

            drawer.DataContext = null;
            if (_model.Notifications.IsPopoverOpen)
                _model.Notifications.IsPopoverOpen = false;
        };

        popup.ShowOwnedAnchored(
            Dock,
            HorizontalAlignment.Right,
            horizontalOffset: -6,
            verticalOffset: 6,
            groupKey: NotificationsWindowGroupKey);
    }

    private void CloseNotificationsWindow()
    {
        CloseWaylandNotificationsPopup();

        if (_notificationsWindow is not { } popup)
            return;

        _notificationsWindow = null;
        _activeNotificationDrawer = null;
        popup.Dismiss();
    }

    private void OnCommandPaletteClosed(bool executed)
    {
        if (!executed && _paletteReturnFocus is Control control && control.IsEffectivelyVisible)
            control.Focus();

        _paletteReturnFocus = null;
    }

    private void OnWindowShortcutKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _store.Current.Overlay.Value is not NoOverlay)
        {
            _shortcutRouter.Reset();
            return;
        }

        if (!AvaloniaKeyMapper.TryToChord(e, out var chord))
            return;

        var focusedScope = ResolveFocusedScope(e.Source);
        var (handled, execution) = _shortcutRouter.ProcessKeyDown(_keyBindings.Current, chord, focusedScope);
        if (handled)
            e.Handled = true;

        execution?.ObserveBackground(error => _logger.LogError(error, "Shortcut command failed."));
    }

    private CommandScope ResolveFocusedScope(object? source)
    {
        if (source is Visual visual && visual.FindAncestorOfType<JewelDockPane>(includeSelf: true) is { } dockPane)
        {
            return dockPane.PaneKey switch
            {
                ToolWindowId twId => new ToolWindowCommandScope(twId),
                ContextualToolWindowId ctxId => new ContextualToolWindowCommandScope(ctxId),
                _ => CommandScope.Workbench
            };
        }

        return _commandTargets.ActiveScope;
    }

    private void OnSwitcherKeyDown(object? sender, KeyEventArgs e)
    {
        var switcher = _model.EditorSwitcher;
        var modifiers = e.KeyModifiers;
        if (e.Key == Key.Tab && (modifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift)))
        {
            if (_store.Current.Overlay.Value is CommandPaletteOverlay)
                return;

            e.Handled = switcher.Cycle(modifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            return;
        }

        if (_store.Current.Overlay.Value is NoOverlay && _shortcutRouter.HasPendingChord)
        {
            if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
                return;

            if (e.Key == Key.Escape && modifiers == KeyModifiers.None)
            {
                _shortcutRouter.Reset();
                e.Handled = true;
                return;
            }

            if (AvaloniaKeyMapper.TryToChord(e, out var chordFollowUp))
            {
                var (_, execution) = _shortcutRouter.ProcessKeyDown(
                    _keyBindings.Current,
                    chordFollowUp,
                    ResolveFocusedScope(e.Source));
                e.Handled = true;
                execution?.ObserveBackground(error => _logger.LogError(error, "Shortcut chord command failed."));
                return;
            }
        }

        if (_store.Current.Overlay.Value is NoOverlay &&
            IsInsideTerminal(e.Source) &&
            AvaloniaKeyMapper.TryToChord(e, out var terminalChord) &&
            TerminalShortcutPolicy.ShouldInterceptWorkbenchCommand(
                _keyBindings.Current,
                terminalChord,
                _model.InterceptTerminalShortcuts))
        {
            var (handled, execution) = _shortcutRouter.ProcessKeyDown(
                _keyBindings.Current,
                terminalChord,
                CommandScope.Workbench);
            if (handled)
                e.Handled = true;

            execution?.ObserveBackground(error => _logger.LogError(error, "Terminal reserved shortcut command failed."));
            return;
        }

        if (_store.Current.Overlay.Value is not EditorSwitcherOverlay)
            return;

        e.Handled = true;
        switch (e.Key)
        {
            case Key.Up:
                switcher.Cycle(-1);
                break;
            case Key.Down:
                switcher.Cycle(1);
                break;
            case Key.Enter:
                switcher.Commit();
                break;
            case Key.Escape:
                switcher.Cancel();
                break;
        }
    }

    private static bool IsInsideTerminal(object? source) =>
        source is Visual visual &&
        (visual is SvcSystems.UI.Terminal.TerminalControl ||
         visual.FindAncestorOfType<SvcSystems.UI.Terminal.TerminalControl>() is not null);

    private void OnSwitcherKeyUp(object? sender, KeyEventArgs e)
    {
        if (_store.Current.Overlay.Value is EditorSwitcherOverlay &&
            e.Key is Key.LeftCtrl or Key.RightCtrl &&
            !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            _model.EditorSwitcher.Commit();
        }
    }

    private void OnStatusBarPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StatusBarViewModel.BreadcrumbSegments))
        {
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (StatusBarBreadcrumbScroll is not null)
                    {
                        StatusBarBreadcrumbScroll.Offset = new Vector(
                            StatusBarBreadcrumbScroll.Extent.Width,
                            StatusBarBreadcrumbScroll.Offset.Y);
                    }
                },
                DispatcherPriority.Loaded);
        }
    }

    private void OnMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (e.Source is MenuBase menu)
            _model.Commands.RefreshMenuItems(menu.Items, _keyBindings.Current);
    }

    private void OnMenuSubmenuOpened(object? sender, RoutedEventArgs e)
    {
        if (e.Source is MenuItem menuItem)
            _model.Commands.RefreshMenuItems(menuItem.Items, _keyBindings.Current);
    }

    private void OnMenuFlyoutOpening(object? sender, EventArgs e)
    {
        if (sender is MenuFlyout flyout)
            _model.Commands.RefreshMenuItems(flyout.Items, _keyBindings.Current);
    }

    private void OnBreadcrumbWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (StatusBarBreadcrumbScroll is not null && Math.Abs(e.Delta.Y) > 0)
        {
            StatusBarBreadcrumbScroll.Offset = new Vector(
                Math.Max(0, StatusBarBreadcrumbScroll.Offset.X - e.Delta.Y * 48),
                StatusBarBreadcrumbScroll.Offset.Y);
            e.Handled = true;
        }
    }

    private void OnBreadcrumbSegmentClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: BreadcrumbSegment segment } anchor)
            return;

        e.Handled = true;
        HandleBreadcrumbSegmentClickAsync(anchor, segment).ObserveBackground(
            error => _logger.LogError(error, "Status bar breadcrumb navigation failed."));
    }

    private async Task HandleBreadcrumbSegmentClickAsync(Control anchor, BreadcrumbSegment segment)
    {
        if (!segment.IsDirectory || segment.WorkspacePath is not { } dirPath)
        {
            await _model.StatusBar.ActivateEntryAsync(segment.WorkspacePath, segment.SourceUri, segment.IsDirectory);
            return;
        }

        var entries = await _model.StatusBar.LoadDirectoryEntriesAsync(dirPath);
        if (entries.IsEmpty || GetTopLevel(anchor) is null)
        {
            await _model.StatusBar.ActivateEntryAsync(dirPath, segment.SourceUri, isDirectory: true);
            return;
        }

        var items = new MenuItem[entries.Length];
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            items[i] = new MenuItem
            {
                Icon = WorkbenchIcons.CreateIcon(entry.Icon, 14),
                Header = new TextBlock
                {
                    Text = entry.Name,
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                Command = new AsyncRelayCommand(() =>
                    _model.StatusBar.ActivateEntryAsync(entry.WorkspacePath, entry.SourceUri, entry.IsDirectory))
            };
        }

        var flyout = new MenuFlyout
        {
            Placement = PlacementMode.TopEdgeAlignedLeft,
            VerticalOffset = -4,
            ItemsSource = items
        };
        flyout.FlyoutPresenterClasses.Add("status-breadcrumb");
        flyout.ShowAt(anchor);
    }

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetFiles() is { Length: > 0 })
        {
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnWindowDrop(object? sender, DragEventArgs e)
    {
        var items = e.DataTransfer.TryGetFiles();
        if (items is null || items.Length == 0)
            return;

        e.Handled = true;
        _dropHandler.HandleDroppedItemsAsync(items).ObserveBackground(ex =>
            _logger.LogWarning(ex, "Failed to handle dropped files."));
    }
}
