using System.Collections;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Noqaro.Jewel.Controls;

namespace Noqaro.Jewel.Assists;

public interface ISpeedSearchTarget
{
    bool ApplySpeedSearch(string query, bool filterMode);
    bool JumpSpeedSearchMatch(string query, bool forward);
    void ClearSpeedSearch();
}

public sealed class SpeedSearch
{
    private static readonly ConditionalWeakTable<Control, Controller> Controllers = new();

    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<SpeedSearch, Control, bool>("IsEnabled");

    public static readonly AttachedProperty<bool> FilterModeProperty =
        AvaloniaProperty.RegisterAttached<SpeedSearch, Control, bool>("FilterMode");

    public static readonly AttachedProperty<string> SearchTextProperty =
        AvaloniaProperty.RegisterAttached<SpeedSearch, Visual, string>(
            "SearchText",
            defaultValue: string.Empty,
            inherits: true);

    public static readonly AttachedProperty<bool> HasMatchProperty =
        AvaloniaProperty.RegisterAttached<SpeedSearch, Control, bool>("HasMatch", defaultValue: true);

    public static readonly AttachedProperty<Func<object?, string>?> ItemTextSelectorProperty =
        AvaloniaProperty.RegisterAttached<SpeedSearch, Control, Func<object?, string>?>("ItemTextSelector");

    static SpeedSearch()
    {
        IsEnabledProperty.Changed.AddClassHandler<Control>(OnIsEnabledChanged);
        FilterModeProperty.Changed.AddClassHandler<Control>(OnFilterModeChanged);
    }

    private SpeedSearch()
    {
    }

    public static bool GetIsEnabled(Control element) => element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(Control element, bool value) => element.SetValue(IsEnabledProperty, value);

    public static bool GetFilterMode(Control element) => element.GetValue(FilterModeProperty);

    public static void SetFilterMode(Control element, bool value) => element.SetValue(FilterModeProperty, value);

    public static string GetSearchText(Visual element) => element.GetValue(SearchTextProperty);

    public static void SetSearchText(Visual element, string value) => element.SetValue(SearchTextProperty, value);

    public static bool GetHasMatch(Control element) => element.GetValue(HasMatchProperty);

    public static void SetHasMatch(Control element, bool value) => element.SetValue(HasMatchProperty, value);

    public static Func<object?, string>? GetItemTextSelector(Control element) => element.GetValue(ItemTextSelectorProperty);

    public static void SetItemTextSelector(Control element, Func<object?, string>? value) => element.SetValue(ItemTextSelectorProperty, value);

    private static void OnIsEnabledChanged(Control target, AvaloniaPropertyChangedEventArgs e)
    {
        if (Controllers.TryGetValue(target, out var existing))
        {
            existing.Dispose();
            Controllers.Remove(target);
        }

        if (e.GetNewValue<bool>())
        {
            var controller = new Controller(target);
            Controllers.AddOrUpdate(target, controller);
        }
    }

    private static void OnFilterModeChanged(Control target, AvaloniaPropertyChangedEventArgs e)
    {
        if (Controllers.TryGetValue(target, out var controller))
        {
            controller.RefreshMode();
        }
    }

    private sealed class Controller : IDisposable
    {
        private readonly Control _owner;
        private readonly ItemsControl? _itemsOwner;
        private readonly ISpeedSearchTarget? _customTarget;
        private readonly StringBuilder _query = new();
        private readonly Popup _popup;
        private readonly SpeedSearchBar _bar;

        public Controller(Control owner)
        {
            _owner = owner;
            _itemsOwner = owner as ItemsControl;
            _customTarget = owner as ISpeedSearchTarget;
            _owner.Focusable = true;

            _bar = new SpeedSearchBar();
            _popup = new Popup
            {
                PlacementTarget = _owner,
                Placement = PlacementMode.AnchorAndGravity,
                PlacementAnchor = PopupAnchor.TopLeft,
                PlacementGravity = PopupGravity.BottomRight,
                VerticalOffset = -28,
                IsLightDismissEnabled = false,
                WindowManagerAddShadowHint = false,
                Focusable = false,
                Child = _bar,
            };

            _owner.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Tunnel | RoutingStrategies.Bubble);
            _owner.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel | RoutingStrategies.Bubble);
            if (_itemsOwner is not null)
            {
                _itemsOwner.ContainerPrepared += OnContainerPrepared;
                _itemsOwner.ContainerClearing += OnContainerClearing;
            }
            _owner.LostFocus += OnOwnerLostFocus;
            _owner.DetachedFromVisualTree += OnOwnerDetached;
        }

        public void RefreshMode()
        {
            if (_query.Length == 0)
            {
                RestoreContainerVisibility();
                return;
            }

            RestoreContainerVisibility();
            ApplyQuery();
        }

        private void OnContainerPrepared(object? sender, ContainerPreparedEventArgs e)
        {
            if (_itemsOwner is null)
            {
                return;
            }

            if (_query.Length > 0 && GetFilterMode(_owner))
            {
                var item = _itemsOwner.ItemFromContainer(e.Container);
                e.Container.IsVisible = Matches(GetItemText(item), _query.ToString());
            }
            else
            {
                e.Container.IsVisible = true;
            }
        }

        private static void OnContainerClearing(object? sender, ContainerClearingEventArgs e)
        {
            e.Container.IsVisible = true;
        }

        private void OnTextInput(object? sender, TextInputEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Text))
            {
                return;
            }

            var appended = false;
            foreach (var ch in e.Text)
            {
                if (!char.IsControl(ch))
                {
                    _query.Append(ch);
                    appended = true;
                }
            }

            if (appended)
            {
                e.Handled = true;
                ApplyQuery();
            }
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (_query.Length == 0)
            {
                return;
            }

            if (e.Key == Key.Escape)
            {
                ClearQuery();
                e.Handled = true;
            }
            else if (e.Key == Key.Back)
            {
                _query.Length--;
                if (_query.Length == 0)
                {
                    ClearQuery();
                }
                else
                {
                    ApplyQuery();
                }

                e.Handled = true;
            }
            else if (e.Key is Key.Down or Key.Up)
            {
                JumpMatch(forward: e.Key == Key.Down);
                e.Handled = true;
            }
            else if (e.Key is Key.Left or Key.Right && e.KeyModifiers == KeyModifiers.None)
            {
                ClearQuery();
            }
        }

        private void OnOwnerLostFocus(object? sender, RoutedEventArgs e)
        {
            if (!_owner.IsKeyboardFocusWithin)
            {
                ClearQuery();
            }
        }

        private void OnOwnerDetached(object? sender, VisualTreeAttachmentEventArgs e) => ClearQuery();

        private void ApplyQuery()
        {
            var q = _query.ToString();
            SetSearchText(_owner, q);
            _bar.SearchText = q;

            var hasMatch = _customTarget is not null
                ? _customTarget.ApplySpeedSearch(q, GetFilterMode(_owner))
                : GetFilterMode(_owner)
                    ? ApplyNonDestructiveFilter(q)
                    : JumpToFirstMatch(q);

            SetHasMatch(_owner, hasMatch);
            _bar.HasMatch = hasMatch;

            if (!_popup.IsOpen && TopLevel.GetTopLevel(_owner) is not null)
            {
                ((ISetLogicalParent)_popup).SetParent(_owner);
                _popup.IsOpen = true;
            }
        }

        public void ClearQuery()
        {
            _query.Clear();
            SetSearchText(_owner, string.Empty);
            SetHasMatch(_owner, true);
            _bar.SearchText = string.Empty;
            _bar.HasMatch = true;
            _popup.IsOpen = false;
            _customTarget?.ClearSpeedSearch();
            RestoreContainerVisibility();
        }

        private void RestoreContainerVisibility()
        {
            if (_itemsOwner is null)
            {
                return;
            }

            foreach (var container in _itemsOwner.GetRealizedContainers())
            {
                container.IsVisible = true;
            }

            _itemsOwner.InvalidateMeasure();
        }

        private bool ApplyNonDestructiveFilter(string query)
        {
            if (_itemsOwner is null)
            {
                return false;
            }

            var firstMatchIndex = -1;
            var index = 0;
            foreach (var item in _itemsOwner.Items)
            {
                var isMatch = Matches(GetItemText(item), query);
                if (isMatch && firstMatchIndex < 0)
                {
                    firstMatchIndex = index;
                }

                if (_itemsOwner.ContainerFromIndex(index) is { } container)
                {
                    container.IsVisible = isMatch;
                }

                index++;
            }

            _itemsOwner.InvalidateMeasure();

            if (firstMatchIndex >= 0 && _itemsOwner is SelectingItemsControl selecting)
            {
                selecting.SelectedIndex = firstMatchIndex;
                selecting.ScrollIntoView(firstMatchIndex);
                selecting.ContainerFromIndex(firstMatchIndex)?.BringIntoView();
            }

            return firstMatchIndex >= 0;
        }

        private bool JumpToFirstMatch(string query)
        {
            if (_owner is TreeView treeView)
            {
                var entries = CollectTreeEntries(treeView);
                foreach (var entry in entries)
                {
                    if (Matches(GetItemText(entry.Item), query))
                    {
                        SelectAndRevealTreeEntry(treeView, entry);
                        return true;
                    }
                }

                return false;
            }

            if (_owner is SelectingItemsControl selecting)
            {
                var idx = 0;
                foreach (var item in selecting.Items)
                {
                    if (Matches(GetItemText(item), query))
                    {
                        selecting.SelectedIndex = idx;
                        selecting.ScrollIntoView(idx);
                        selecting.ContainerFromIndex(idx)?.BringIntoView();
                        return true;
                    }

                    idx++;
                }

                return false;
            }

            return false;
        }

        private void JumpMatch(bool forward)
        {
            var query = _query.ToString();
            if (_customTarget is not null)
            {
                _customTarget.JumpSpeedSearchMatch(query, forward);
                return;
            }

            if (_owner is TreeView treeView)
            {
                var entries = CollectTreeEntries(treeView);
                var count = entries.Count;
                if (count == 0)
                {
                    return;
                }

                var currentIndex = -1;
                var selectedItem = treeView.SelectedItem;
                if (selectedItem is not null)
                {
                    for (var i = 0; i < count; i++)
                    {
                        if (Equals(entries[i].Item, selectedItem))
                        {
                            currentIndex = i;
                            break;
                        }
                    }
                }

                var start = currentIndex >= 0 ? currentIndex : (forward ? -1 : 0);
                for (var step = 1; step <= count; step++)
                {
                    var idx = forward
                        ? (start + step) % count
                        : ((start - step) % count + count) % count;
                    var entry = entries[idx];
                    if (Matches(GetItemText(entry.Item), query))
                    {
                        SelectAndRevealTreeEntry(treeView, entry);
                        return;
                    }
                }

                return;
            }

            if (_owner is SelectingItemsControl selecting && selecting.ItemCount > 0)
            {
                var count = selecting.ItemCount;
                var start = selecting.SelectedIndex >= 0 ? selecting.SelectedIndex : (forward ? -1 : 0);
                for (var step = 1; step <= count; step++)
                {
                    var idx = forward
                        ? (start + step) % count
                        : ((start - step) % count + count) % count;
                    var item = selecting.Items[idx];
                    if (Matches(GetItemText(item), query))
                    {
                        selecting.SelectedIndex = idx;
                        selecting.ScrollIntoView(idx);
                        selecting.ContainerFromIndex(idx)?.BringIntoView();
                        return;
                    }
                }
            }
        }

        private readonly record struct TreeEntry(object? Item, TreeViewItem? Container, object[] AncestorItems);

        private sealed class ChildrenProbe : AvaloniaObject
        {
            public static readonly StyledProperty<IEnumerable?> ItemsProperty =
                AvaloniaProperty.Register<ChildrenProbe, IEnumerable?>(nameof(Items));

            public IEnumerable? Items
            {
                get => GetValue(ItemsProperty);
                set => SetValue(ItemsProperty, value);
            }
        }

        private static List<TreeEntry> CollectTreeEntries(TreeView treeView)
        {
            var results = new List<TreeEntry>();
            var ancestorStack = new List<object>();
            var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
            CollectFromEnumerable(treeView, treeView, treeView.Items, ancestorStack, visited, results, depth: 0);
            return results;
        }

        private static void CollectFromEnumerable(
            TreeView treeView,
            ItemsControl? parentControl,
            IEnumerable items,
            List<object> ancestorStack,
            HashSet<object> visited,
            List<TreeEntry> results,
            int depth)
        {
            if (depth > 32)
            {
                return;
            }

            var index = 0;
            foreach (var item in items)
            {
                if (item is not null && !item.GetType().IsValueType && item is not string && !visited.Add(item))
                {
                    index++;
                    continue;
                }

                var container = item as TreeViewItem ?? parentControl?.ContainerFromIndex(index) as TreeViewItem;
                results.Add(new TreeEntry(
                    item,
                    container,
                    ancestorStack.Count == 0 ? [] : [.. ancestorStack]));

                if (container is not null && container.Items.Count > 0)
                {
                    ancestorStack.Add(item!);
                    CollectFromEnumerable(treeView, container, container.Items, ancestorStack, visited, results, depth + 1);
                    ancestorStack.RemoveAt(ancestorStack.Count - 1);
                }
                else if (container is null && item is not null)
                {
                    var template = treeView.ItemTemplate as ITreeDataTemplate
                        ?? treeView.FindDataTemplate(item) as ITreeDataTemplate;
                    if (template is not null && template.Match(item))
                    {
                        var probe = new ChildrenProbe();
                        using (template.BindChildren(probe, ChildrenProbe.ItemsProperty, item))
                        {
                            if (probe.Items is { } childItems)
                            {
                                var materialized = new List<object?>();
                                foreach (var child in childItems)
                                {
                                    materialized.Add(child);
                                }

                                if (materialized.Count > 0)
                                {
                                    ancestorStack.Add(item);
                                    CollectFromEnumerable(treeView, null, materialized, ancestorStack, visited, results, depth + 1);
                                    ancestorStack.RemoveAt(ancestorStack.Count - 1);
                                }
                            }
                        }
                    }
                }

                if (item is not null && !item.GetType().IsValueType && item is not string)
                {
                    visited.Remove(item);
                }

                index++;
            }
        }

        private static void SelectAndRevealTreeEntry(TreeView treeView, TreeEntry entry)
        {
            ItemsControl currentParent = treeView;
            var anyExpanded = false;

            foreach (var ancestor in entry.AncestorItems)
            {
                var ancContainer = ancestor as TreeViewItem
                    ?? currentParent.ContainerFromItem(ancestor) as TreeViewItem
                    ?? treeView.TreeContainerFromItem(ancestor) as TreeViewItem;
                if (ancContainer is null)
                {
                    treeView.UpdateLayout();
                    ancContainer = currentParent.ContainerFromItem(ancestor) as TreeViewItem
                        ?? treeView.TreeContainerFromItem(ancestor) as TreeViewItem;
                }

                if (ancContainer is not null)
                {
                    if (!ancContainer.IsExpanded)
                    {
                        ancContainer.IsExpanded = true;
                        anyExpanded = true;
                        treeView.UpdateLayout();
                    }

                    currentParent = ancContainer;
                }
            }

            if (anyExpanded)
            {
                treeView.UpdateLayout();
            }

            treeView.SelectedItem = entry.Item;
            var targetContainer = entry.Container
                ?? (entry.Item is not null
                    ? (currentParent.ContainerFromItem(entry.Item) ?? treeView.TreeContainerFromItem(entry.Item))
                    : null);
            targetContainer?.BringIntoView();
        }

        private string GetItemText(object? item)
        {
            if (GetItemTextSelector(_owner) is { } selector)
            {
                return selector(item);
            }

            return ExtractText(item);
        }

        private static string ExtractText(object? value) => value switch
        {
            null => string.Empty,
            string s => s,
            TextBlock tb => tb.Text ?? string.Empty,
            HeaderedItemsControl hic => ExtractText(hic.Header),
            HeaderedContentControl hcc => ExtractText(hcc.Header),
            ContentControl cc => ExtractText(cc.Content),
            _ => value.ToString() ?? string.Empty,
        };

        private static bool Matches(string text, string query) =>
            !string.IsNullOrEmpty(text) && text.Contains(query, StringComparison.OrdinalIgnoreCase);

        public void Dispose()
        {
            ClearQuery();
            _owner.RemoveHandler(InputElement.TextInputEvent, OnTextInput);
            _owner.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
            if (_itemsOwner is not null)
            {
                _itemsOwner.ContainerPrepared -= OnContainerPrepared;
                _itemsOwner.ContainerClearing -= OnContainerClearing;
            }
            _owner.LostFocus -= OnOwnerLostFocus;
            _owner.DetachedFromVisualTree -= OnOwnerDetached;
        }
    }
}
