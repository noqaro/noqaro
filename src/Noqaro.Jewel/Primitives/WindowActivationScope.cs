using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Noqaro.Jewel.Primitives;

public sealed class WindowActivationScope
{
    public const string WindowInactivePseudoClass = ":window-inactive";

    private static readonly object Sentinel = new();
    private static readonly ConditionalWeakTable<Window, object> TrackedWindows = new();
    private static readonly ConditionalWeakTable<PopupRoot, IDisposable> TrackedPopups = new();

    public static readonly AttachedProperty<bool> IsWindowActiveProperty =
        AvaloniaProperty.RegisterAttached<WindowActivationScope, Visual, bool>(
            "IsWindowActive",
            defaultValue: true,
            inherits: true);

    public static readonly AttachedProperty<bool> TrackActivationProperty =
        AvaloniaProperty.RegisterAttached<WindowActivationScope, Control, bool>("TrackActivation");

    static WindowActivationScope()
    {
        TrackActivationProperty.Changed.AddClassHandler<Control>(OnTrackActivationChanged);
        IsWindowActiveProperty.Changed.AddClassHandler<Control>(OnIsWindowActiveChanged);
    }

    private WindowActivationScope()
    {
    }

    public static bool GetIsWindowActive(Visual element) => element.GetValue(IsWindowActiveProperty);

    public static void SetIsWindowActive(Visual element, bool value) => element.SetValue(IsWindowActiveProperty, value);

    public static bool GetTrackActivation(Control element) => element.GetValue(TrackActivationProperty);

    public static void SetTrackActivation(Control element, bool value) => element.SetValue(TrackActivationProperty, value);

    public static void AttachWindow(Window window)
    {
        EnsureWindowSubscribed(window);
        if (window.IsLoaded)
        {
            SetIsWindowActive(window, window.IsActive);
        }
    }

    private static void EnsureWindowSubscribed(Window window)
    {
        if (TrackedWindows.TryAdd(window, Sentinel))
        {
            window.Activated += OnWindowActivated;
            window.Deactivated += OnWindowDeactivated;
            if (window.IsLoaded && !window.IsSet(IsWindowActiveProperty))
            {
                SetIsWindowActive(window, window.IsActive);
            }
        }
    }

    private static void EnsurePopupSubscribed(PopupRoot popupRoot, Window ownerWindow)
    {
        EnsureWindowSubscribed(ownerWindow);
        if (!TrackedPopups.TryGetValue(popupRoot, out _))
        {
            var sub = ownerWindow
                .GetObservable(IsWindowActiveProperty)
                .Subscribe(new WindowActiveObserver(popupRoot));
            if (TrackedPopups.TryAdd(popupRoot, sub))
            {
                popupRoot.Closed += static (s, _) =>
                {
                    if (s is PopupRoot pr && TrackedPopups.TryGetValue(pr, out var d))
                    {
                        d.Dispose();
                        TrackedPopups.Remove(pr);
                    }
                };
            }
            else
            {
                sub.Dispose();
            }
        }
    }

    private static Window? ResolveOwningWindow(Visual? rootVisual)
    {
        var current = rootVisual;
        while (current is PopupRoot popupRoot)
        {
            current = popupRoot.ParentTopLevel;
        }

        return current as Window;
    }

    private static void OnWindowActivated(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            SetIsWindowActive(window, true);
        }
    }

    private static void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            SetIsWindowActive(window, false);
        }
    }

    private static void OnTrackActivationChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        control.AttachedToVisualTree -= OnControlAttached;
        if (e.GetNewValue<bool>())
        {
            control.AttachedToVisualTree += OnControlAttached;
            if (TopLevel.GetTopLevel(control) is Visual root)
            {
                AttachRoot(root);
            }

            SyncControlState(control);
        }
        else
        {
            ((IPseudoClasses)control.Classes).Set(WindowInactivePseudoClass, false);
        }
    }

    private static void OnControlAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control control)
        {
            if (e.RootVisual is Visual root)
            {
                AttachRoot(root);
            }

            SyncControlState(control);
        }
    }

    private static void AttachRoot(Visual root)
    {
        if (root is Window window)
        {
            EnsureWindowSubscribed(window);
        }
        else if (root is PopupRoot popupRoot && ResolveOwningWindow(popupRoot) is { } ownerWindow)
        {
            EnsurePopupSubscribed(popupRoot, ownerWindow);
        }
    }

    private static void OnIsWindowActiveChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        if (GetTrackActivation(control))
        {
            ((IPseudoClasses)control.Classes).Set(WindowInactivePseudoClass, !e.GetNewValue<bool>());
        }
    }

    private static void SyncControlState(Control control)
    {
        var isActive = GetIsWindowActive(control);
        ((IPseudoClasses)control.Classes).Set(WindowInactivePseudoClass, !isActive);
    }

    private sealed class WindowActiveObserver(PopupRoot popupRoot) : IObserver<bool>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(bool value) => SetIsWindowActive(popupRoot, value);
    }
}
