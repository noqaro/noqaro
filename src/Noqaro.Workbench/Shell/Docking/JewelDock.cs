using System.Collections.Specialized;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using R3;

namespace Noqaro.Workbench.Shell.Docking;

[TemplatePart("PART_Layout", typeof(JewelDockLayout))]
public class JewelDock : ContentControl, IDisposable
{
    public static readonly StyledProperty<bool> ShowStripeLabelsProperty =
        AvaloniaProperty.Register<JewelDock, bool>(nameof(ShowStripeLabels), false);

    private JewelDockLayout? _layout;
    private bool _reordering;
    private readonly Subject<(DockLocation Location, IReadOnlyList<JewelDockPane> Panes)> _locationPanesReordered = new();

    public JewelDock()
    {
        Panes = new AvaloniaList<JewelDockPane>();
        Panes.CollectionChanged += OnPanesChanged;
    }

    public AvaloniaList<JewelDockPane> Panes { get; }

    public Observable<(DockLocation Location, IReadOnlyList<JewelDockPane> Panes)> LocationPanesReordered => _locationPanesReordered;

    public bool ShowStripeLabels
    {
        get => GetValue(ShowStripeLabelsProperty);
        set => SetValue(ShowStripeLabelsProperty, value);
    }

    internal JewelDockPane? GetActivePane(DockLocation location)
    {
        foreach (var pane in Panes)
        {
            if (pane.Location == location && pane.IsAvailable && pane.IsExpanded)
                return pane;
        }

        return null;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        _layout?.Detach();
        base.OnApplyTemplate(e);
        _layout = e.NameScope.Find<JewelDockLayout>("PART_Layout");
        _layout?.Attach(this);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ShowStripeLabelsProperty)
            _layout?.Refresh();
    }

    public void ReorderPanes(IReadOnlyList<JewelDockPane> desiredOrder)
    {
        if (desiredOrder.Count == 0 || Panes.SequenceEqual(desiredOrder))
            return;

        var seen = new HashSet<JewelDockPane>(ReferenceEqualityComparer.Instance);
        var targetOrder = new List<JewelDockPane>(Panes.Count);

        foreach (var pane in desiredOrder)
        {
            if (Panes.Contains(pane) && seen.Add(pane))
                targetOrder.Add(pane);
        }

        foreach (var pane in Panes)
        {
            if (seen.Add(pane))
                targetOrder.Add(pane);
        }

        if (Panes.SequenceEqual(targetOrder))
            return;

        var wasReordering = _reordering;
        _reordering = true;
        try
        {
            for (var i = 0; i < targetOrder.Count; i++)
            {
                var target = targetOrder[i];
                if (ReferenceEquals(Panes[i], target))
                    continue;

                var currentIndex = Panes.IndexOf(target);
                if (currentIndex >= 0 && currentIndex != i)
                    Panes.Move(currentIndex, i);
            }
        }
        finally
        {
            _reordering = wasReordering;
        }

        _layout?.Refresh();
    }

    internal void NotifyLocationReordered(DockLocation location, IReadOnlyList<JewelDockPane> orderedLocationPanes)
    {
        if (_reordering)
            return;

        var locationSet = new HashSet<JewelDockPane>(orderedLocationPanes, ReferenceEqualityComparer.Instance);
        var queue = new Queue<JewelDockPane>(orderedLocationPanes.Where(p => p.Location == location && Panes.Contains(p)));
        foreach (var pane in Panes)
        {
            if (pane.Location == location && !locationSet.Contains(pane))
                queue.Enqueue(pane);
        }

        var fullOrder = new List<JewelDockPane>(Panes.Count);
        foreach (var pane in Panes)
        {
            if (pane.Location == location && queue.Count > 0)
                fullOrder.Add(queue.Dequeue());
            else
                fullOrder.Add(pane);
        }

        ReorderPanes(fullOrder);
        _locationPanesReordered.OnNext((location, Panes.Where(p => p.Location == location).ToArray()));
    }

    internal void OnPanePropertyChanged(JewelDockPane pane, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == JewelDockPane.IsExpandedProperty)
        {
            var expanded = (bool)change.NewValue!;
            if (expanded)
            {
                if (pane.ToggleCommand is null)
                    CollapseUncontrolledSiblings(pane);

                Dispatcher.UIThread.Post(() => _layout?.BringButtonIntoView(pane), DispatcherPriority.Loaded);
            }

            _layout?.UpdateButton(pane);
            _layout?.Refresh();
        }
        else if (change.Property == JewelDockPane.LocationProperty ||
                 change.Property == JewelDockPane.IsAvailableProperty ||
                 change.Property == JewelDockPane.IsContextualProperty)
        {
            _layout?.UpdateButton(pane);
            _layout?.Refresh();
        }
        else if (change.Property == JewelDockPane.SizeProperty ||
                 change.Property == JewelDockPane.MinSizeProperty)
        {
            _layout?.InvalidateMeasure();
        }
        else if (change.Property == JewelDockPane.TitleProperty ||
                 change.Property == JewelDockPane.IconProperty)
        {
            _layout?.UpdateButton(pane);
        }
    }

    private void OnPanesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Move)
        {
            if (!_reordering)
                _layout?.Refresh();
            return;
        }

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            var currentSet = new HashSet<JewelDockPane>(Panes, ReferenceEqualityComparer.Instance);
            foreach (var child in LogicalChildren.OfType<JewelDockPane>().ToArray())
            {
                if (!currentSet.Contains(child))
                {
                    child.Owner = null;
                    LogicalChildren.Remove(child);
                    _layout?.RemovePane(child);
                }
            }

            foreach (var pane in Panes)
            {
                pane.Owner = this;
                if (!LogicalChildren.Contains(pane))
                    LogicalChildren.Add(pane);
                _layout?.AddPane(pane);
            }

            _layout?.Refresh();
            return;
        }

        if (e.OldItems is not null)
        {
            foreach (JewelDockPane pane in e.OldItems)
            {
                if (e.NewItems is not null && e.NewItems.Contains(pane))
                    continue;

                pane.Owner = null;
                LogicalChildren.Remove(pane);
                _layout?.RemovePane(pane);
            }
        }

        if (e.NewItems is not null)
        {
            foreach (JewelDockPane pane in e.NewItems)
            {
                pane.Owner = this;
                if (!LogicalChildren.Contains(pane))
                    LogicalChildren.Add(pane);
                if (pane.IsExpanded && pane.ToggleCommand is null)
                    CollapseUncontrolledSiblings(pane);
                _layout?.AddPane(pane);
            }
        }

        _layout?.Refresh();
    }

    private void CollapseUncontrolledSiblings(JewelDockPane active)
    {
        foreach (var pane in Panes)
        {
            if (!ReferenceEquals(pane, active) &&
                pane.ToggleCommand is null &&
                pane.Location == active.Location &&
                pane.IsExpanded)
            {
                pane.SetCurrentValue(JewelDockPane.IsExpandedProperty, false);
            }
        }
    }

    public void Dispose()
    {
        Panes.CollectionChanged -= OnPanesChanged;
        _locationPanesReordered.Dispose();
        _layout?.Detach();
    }
}
