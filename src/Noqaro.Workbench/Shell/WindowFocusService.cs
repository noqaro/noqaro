using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Noqaro.Workbench.Features.Documents;
using Noqaro.Workbench.Shell.Docking;
using R3;

namespace Noqaro.Workbench.Shell;

internal sealed class WindowFocusService : IDisposable
{
    private readonly ReactiveProperty<Control?> _focusedPaneProperty = new(null);
    private TopLevel? _topLevel;
    private Window? _window;
    private IReadOnlyList<Control> _panes = [];
    private Control? _focusedPane;
    private bool _isKeyboardFocus;
    private bool _isWindowActive = true;
    private bool _disposed;

    internal Control? FocusedPane => _focusedPane;
    internal ReadOnlyReactiveProperty<Control?> FocusedPaneProperty => _focusedPaneProperty;

    internal void Attach(TopLevel topLevel, params Control[] panes)
    {
        ArgumentNullException.ThrowIfNull(topLevel);
        ArgumentNullException.ThrowIfNull(panes);

        if (_disposed)
            return;

        if (ReferenceEquals(_topLevel, topLevel))
        {
            UpdatePanes(panes);
            return;
        }

        Detach();

        _topLevel = topLevel;
        _window = topLevel as Window;
        _panes = panes;
        _isWindowActive = _window?.IsActive ?? true;

        _topLevel.AddHandler(InputElement.GotFocusEvent, OnTopLevelGotFocus, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _topLevel.AddHandler(InputElement.PointerPressedEvent, OnTopLevelPointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);

        if (_window is not null)
        {
            _window.Activated += OnWindowActivated;
            _window.Deactivated += OnWindowDeactivated;
        }

        foreach (var pane in _panes)
            pane.PropertyChanged += OnPanePropertyChanged;

        var initial = SelectFallbackPane(_panes);
        SetFocusedPane(initial, isKeyboard: false);
    }

    internal void UpdatePanes(IReadOnlyList<Control> panes)
    {
        ArgumentNullException.ThrowIfNull(panes);
        if (_disposed || _topLevel is null)
            return;

        foreach (var oldPane in _panes)
            oldPane.PropertyChanged -= OnPanePropertyChanged;

        _panes = panes;
        foreach (var newPane in _panes)
            newPane.PropertyChanged += OnPanePropertyChanged;

        if (_focusedPane is not null && _panes.Contains(_focusedPane) && IsPaneAvailable(_focusedPane))
        {
            UpdatePaneClasses();
            return;
        }

        RescueFocusFromUnavailablePane(_focusedPane);
    }

    internal void CycleFocusedPane(bool backwards)
    {
        if (_topLevel is null || _panes.Count == 0)
            return;

        var visible = _panes.Where(IsPaneAvailable).ToArray();
        if (visible.Length == 0)
            return;

        var focused = _topLevel.FocusManager.GetFocusedElement() as Visual;
        var currentIndex = -1;
        for (var i = 0; i < visible.Length; i++)
        {
            if (focused is not null && (ReferenceEquals(focused, visible[i]) || visible[i].IsVisualAncestorOf(focused)))
            {
                currentIndex = i;
                break;
            }
        }

        if (currentIndex < 0 && _focusedPane is not null)
            currentIndex = Array.IndexOf(visible, _focusedPane);

        var nextIndex = currentIndex < 0
            ? 0
            : (currentIndex + (backwards ? -1 : 1) + visible.Length) % visible.Length;

        FocusPane(visible[nextIndex], isKeyboard: true);
    }

    internal void FocusPane(Control pane, bool isKeyboard)
    {
        if (!_panes.Contains(pane) || !IsPaneAvailable(pane))
            return;

        SetFocusedPane(pane, isKeyboard);

        var focusTarget = FindBestFocusTarget(pane);
        focusTarget?.Focus(isKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer);
    }

    private static bool IsPaneAvailable(Control pane) => pane switch
    {
        JewelDockPane dockPane => dockPane.IsAvailable && dockPane.IsExpanded,
        _ => pane.IsVisible
    };

    private static Control? SelectFallbackPane(IReadOnlyList<Control> panes) =>
        panes.FirstOrDefault(static p => p is not JewelDockPane && IsPaneAvailable(p))
        ?? panes.FirstOrDefault(IsPaneAvailable);

    private void OnTopLevelGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not Visual visual)
            return;

        if (FindOwningPane(visual) is { } pane)
        {
            var isKeyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
            SetFocusedPane(pane, isKeyboard);
        }
    }

    private void OnTopLevelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Visual visual)
            return;

        if (FindOwningPane(visual) is { } pane)
            SetFocusedPane(pane, isKeyboard: false);
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        _isWindowActive = true;
        UpdatePaneClasses();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _isWindowActive = false;
        UpdatePaneClasses();
    }

    private void OnPanePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if ((e.Property == Visual.IsVisibleProperty ||
             e.Property == JewelDockPane.IsAvailableProperty ||
             e.Property == JewelDockPane.IsExpandedProperty) &&
            sender is Control pane &&
            !IsPaneAvailable(pane))
        {
            var hadLogicalFocus = ReferenceEquals(pane, _focusedPane);
            var hadKeyboardFocus = _topLevel?.FocusManager.GetFocusedElement() is Visual focused &&
                                   (ReferenceEquals(focused, pane) || pane.IsVisualAncestorOf(focused));

            if (hadLogicalFocus || hadKeyboardFocus)
                RescueFocusFromUnavailablePane(pane, moveDomFocus: hadKeyboardFocus);
        }
    }

    private void RescueFocusFromUnavailablePane(Control? unavailablePane, bool moveDomFocus = false)
    {
        var fallback = SelectFallbackPane(_panes);
        SetFocusedPane(fallback, isKeyboard: false);

        if (!moveDomFocus || fallback is null)
            return;

        var target = FindBestFocusTarget(fallback);
        if (target is not null && (unavailablePane is null || !unavailablePane.IsVisualAncestorOf(target)))
            target.Focus(NavigationMethod.Pointer);
    }

    private Control? FindOwningPane(Visual visual)
    {
        foreach (var pane in _panes)
        {
            if (IsPaneAvailable(pane) && (ReferenceEquals(visual, pane) || pane.IsVisualAncestorOf(visual)))
                return pane;
        }

        return null;
    }

    private static InputElement? FindBestFocusTarget(Control pane)
    {
        if (pane is DocumentTabs docTabs &&
            (docTabs.DataContext as DocumentTabsViewModel)?.SelectedDocument?.View is { } activeDocView)
        {
            var editorTarget = activeDocView.GetVisualDescendants()
                .OfType<InputElement>()
                .FirstOrDefault(static el => el.Focusable && el.IsEffectivelyVisible);
            if (editorTarget is not null)
                return editorTarget;

            if (activeDocView is { Focusable: true, IsEffectivelyVisible: true })
                return activeDocView;
        }

        var searchRoot = pane is JewelDockPane dockPane && dockPane.ContentHost is { } contentHost
            ? (Visual)contentHost
            : pane;

        return searchRoot.GetVisualDescendants()
                   .OfType<InputElement>()
                   .FirstOrDefault(static element => element.Focusable && element.IsEffectivelyVisible)
               ?? pane.GetVisualDescendants()
                   .OfType<InputElement>()
                   .FirstOrDefault(static element => element.Focusable && element.IsEffectivelyVisible)
               ?? (pane is { Focusable: true, IsEffectivelyVisible: true } ? pane : null);
    }

    private void SetFocusedPane(Control? pane, bool isKeyboard)
    {
        _focusedPane = pane;
        _isKeyboardFocus = pane is not null && isKeyboard;
        if (!_disposed)
            _focusedPaneProperty.Value = pane;
        UpdatePaneClasses();
    }

    private void UpdatePaneClasses()
    {
        foreach (var pane in _panes)
        {
            var isFocused = ReferenceEquals(pane, _focusedPane);
            pane.Classes.Set("pane-focused", isFocused);
            pane.Classes.Set("pane-keyboard-focused", isFocused && _isKeyboardFocus);
            pane.Classes.Set("window-inactive", !_isWindowActive);
        }
    }

    private void Detach()
    {
        if (_topLevel is not null)
        {
            _topLevel.RemoveHandler(InputElement.GotFocusEvent, OnTopLevelGotFocus);
            _topLevel.RemoveHandler(InputElement.PointerPressedEvent, OnTopLevelPointerPressed);
        }

        if (_window is not null)
        {
            _window.Activated -= OnWindowActivated;
            _window.Deactivated -= OnWindowDeactivated;
        }

        foreach (var pane in _panes)
            pane.PropertyChanged -= OnPanePropertyChanged;

        _topLevel = null;
        _window = null;
        _panes = [];
        _focusedPane = null;
        _isKeyboardFocus = false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Detach();
        _focusedPaneProperty.Dispose();
    }
}
