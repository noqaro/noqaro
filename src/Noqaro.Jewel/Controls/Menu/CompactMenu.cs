using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Converters;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

/// <summary>
/// Hamburger-button menu that expands its horizontal <see cref="Menu"/> bar in an overlay while occluding overlapped toolbar siblings.
/// </summary>
[TemplatePart("PART_TriggerButton", typeof(Button))]
[TemplatePart("PART_OverlayPopup", typeof(Popup))]
[TemplatePart("PART_OverlayBar", typeof(Border))]
[PseudoClasses(":expanded")]
public class CompactMenu : Menu
{
    public static readonly StyledProperty<IconKey?> IconProperty =
        AvaloniaProperty.Register<CompactMenu, IconKey?>(
            nameof(Icon),
            AllIconsKeys.General.WindowsMenu20x20);

    public static readonly StyledProperty<double> IconSizeProperty =
        AvaloniaProperty.Register<CompactMenu, double>(nameof(IconSize), 20.0);

    public static readonly StyledProperty<string?> ToolTipHeaderProperty =
        AvaloniaProperty.Register<CompactMenu, string?>(nameof(ToolTipHeader), "Main Menu");

    public static readonly StyledProperty<KeyGesture?> ToggleGestureProperty =
        AvaloniaProperty.Register<CompactMenu, KeyGesture?>(
            nameof(ToggleGesture),
            new KeyGesture(Key.OemPeriod, KeyModifiers.Alt));

    public static readonly StyledProperty<bool> OccludesSiblingsProperty =
        AvaloniaProperty.Register<CompactMenu, bool>(nameof(OccludesSiblings), true);

    public static readonly AttachedProperty<bool> IsOcclusionScopeProperty =
        AvaloniaProperty.RegisterAttached<CompactMenu, Visual, bool>("IsOcclusionScope");

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<CompactMenu, bool>(
            nameof(IsExpanded),
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly DirectProperty<CompactMenu, double> OverlayMaxWidthProperty =
        AvaloniaProperty.RegisterDirect<CompactMenu, double>(
            nameof(OverlayMaxWidth),
            o => o.OverlayMaxWidth);

    public static readonly DirectProperty<CompactMenu, string?> ToggleGestureTextProperty =
        AvaloniaProperty.RegisterDirect<CompactMenu, string?>(
            nameof(ToggleGestureText),
            o => o.ToggleGestureText);

    private readonly Dictionary<Control, (double Opacity, bool IsHitTestVisible)> _occludedSiblings = [];
    private Button? _triggerButton;
    private Popup? _overlayPopup;
    private Border? _overlayBar;
    private TopLevel? _attachedTopLevel;
    private double _overlayMaxWidth = 800.0;
    private string? _toggleGestureText;
    private bool _suppressExpandedCallback;

    static CompactMenu()
    {
        IsExpandedProperty.Changed.AddClassHandler<CompactMenu>((m, e) => m.OnIsExpandedChanged(e.GetNewValue<bool>()));
        OccludesSiblingsProperty.Changed.AddClassHandler<CompactMenu>((m, _) => m.UpdateSiblingOcclusion());
        ToggleGestureProperty.Changed.AddClassHandler<CompactMenu>((m, _) => m.UpdateToggleGestureText());
    }

    public CompactMenu()
    {
        UpdateToggleGestureText();
    }

    protected override Type StyleKeyOverride => typeof(CompactMenu);

    public IconKey? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public double IconSize
    {
        get => GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public string? ToolTipHeader
    {
        get => GetValue(ToolTipHeaderProperty);
        set => SetValue(ToolTipHeaderProperty, value);
    }

    public KeyGesture? ToggleGesture
    {
        get => GetValue(ToggleGestureProperty);
        set => SetValue(ToggleGestureProperty, value);
    }

    public bool OccludesSiblings
    {
        get => GetValue(OccludesSiblingsProperty);
        set => SetValue(OccludesSiblingsProperty, value);
    }

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public double OverlayMaxWidth
    {
        get => _overlayMaxWidth;
        private set => SetAndRaise(OverlayMaxWidthProperty, ref _overlayMaxWidth, value);
    }

    public string? ToggleGestureText
    {
        get => _toggleGestureText;
        private set => SetAndRaise(ToggleGestureTextProperty, ref _toggleGestureText, value);
    }

    public static bool GetIsOcclusionScope(Visual element) =>
        element.GetValue(IsOcclusionScopeProperty);

    public static void SetIsOcclusionScope(Visual element, bool value) =>
        element.SetValue(IsOcclusionScopeProperty, value);

    public override void Open()
    {
        if (!IsExpanded)
        {
            ExpandAndOpenItem(0, openSubMenu: false);
            return;
        }

        base.Open();
    }

    public override void Close()
    {
        base.Close();

        if (IsExpanded)
        {
            _suppressExpandedCallback = true;
            try
            {
                SetCurrentValue(IsExpandedProperty, false);
            }
            finally
            {
                _suppressExpandedCallback = false;
            }

            PseudoClasses.Set(":expanded", false);
        }

        RestoreOccludedSiblings();
    }

    public void ExpandAndOpenFirst() => ExpandAndOpenItem(0, openSubMenu: true);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_triggerButton is not null)
        {
            _triggerButton.Click -= OnTriggerButtonClick;
        }

        if (_overlayPopup is not null)
        {
            _overlayPopup.Closed -= OnOverlayPopupClosed;
        }

        if (_overlayBar is not null)
        {
            _overlayBar.SizeChanged -= OnOverlayBarSizeChanged;
        }

        base.OnApplyTemplate(e);

        _triggerButton = e.NameScope.Find<Button>("PART_TriggerButton");
        _overlayPopup = e.NameScope.Find<Popup>("PART_OverlayPopup");
        _overlayBar = e.NameScope.Find<Border>("PART_OverlayBar");

        if (_triggerButton is not null)
        {
            _triggerButton.Click += OnTriggerButtonClick;
        }

        if (_overlayPopup is not null)
        {
            _overlayPopup.Closed += OnOverlayPopupClosed;
        }

        if (_overlayBar is not null)
        {
            _overlayBar.SizeChanged += OnOverlayBarSizeChanged;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        DetachTopLevelHandlers();
        _attachedTopLevel = TopLevel.GetTopLevel(this);
        if (_attachedTopLevel is not null)
        {
            _attachedTopLevel.AddHandler(KeyDownEvent, OnTopLevelPreviewKeyDown, RoutingStrategies.Tunnel);
            _attachedTopLevel.SizeChanged += OnTopLevelSizeChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Close();
        RestoreOccludedSiblings();
        DetachTopLevelHandlers();
        base.OnDetachedFromVisualTree(e);
    }

    private void DetachTopLevelHandlers()
    {
        if (_attachedTopLevel is not null)
        {
            _attachedTopLevel.RemoveHandler(KeyDownEvent, OnTopLevelPreviewKeyDown);
            _attachedTopLevel.SizeChanged -= OnTopLevelSizeChanged;
            _attachedTopLevel = null;
        }
    }

    private void OnTriggerButtonClick(object? sender, RoutedEventArgs e)
    {
        if (IsExpanded)
        {
            Close();
        }
        else
        {
            ExpandAndOpenItem(0, openSubMenu: true);
        }
    }

    private void OnOverlayPopupClosed(object? sender, EventArgs e)
    {
        if (IsOpen || IsExpanded)
        {
            Close();
        }
        else
        {
            RestoreOccludedSiblings();
        }
    }

    private void OnOverlayBarSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (IsExpanded)
        {
            UpdateSiblingOcclusion();
        }
    }

    private void OnTopLevelSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (IsExpanded)
        {
            RefreshOverlayMaxWidth();
            Dispatcher.UIThread.Post(UpdateSiblingOcclusion, DispatcherPriority.Loaded);
        }
    }

    private void OnTopLevelPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !IsEffectivelyEnabled || !IsEffectivelyVisible)
        {
            return;
        }

        if (ToggleGesture is { } gesture && gesture.Matches(e))
        {
            if (IsExpanded)
            {
                Close();
            }
            else
            {
                ExpandAndOpenItem(0, openSubMenu: true);
            }

            e.Handled = true;
            return;
        }

        if (!IsExpanded &&
            e.KeyModifiers == KeyModifiers.Alt &&
            e.Key is not (Key.LeftAlt or Key.RightAlt))
        {
            var matchedIndex = FindMnemonicItemIndex(e);
            if (matchedIndex >= 0)
            {
                ExpandAndOpenItem(matchedIndex, openSubMenu: true);
                e.Handled = true;
            }
        }
    }

    private void OnIsExpandedChanged(bool expanded)
    {
        PseudoClasses.Set(":expanded", expanded);
        if (_suppressExpandedCallback)
        {
            return;
        }

        if (expanded)
        {
            RefreshOverlayMaxWidth();
            base.Open();
            ScheduleSiblingOcclusionUpdate();
            SelectRealizedItemWhenReady(0, openSubMenu: true);
        }
        else
        {
            base.Close();
            RestoreOccludedSiblings();
        }
    }

    private void ExpandAndOpenItem(int index, bool openSubMenu)
    {
        RefreshOverlayMaxWidth();

        _suppressExpandedCallback = true;
        try
        {
            SetCurrentValue(IsExpandedProperty, true);
        }
        finally
        {
            _suppressExpandedCallback = false;
        }

        PseudoClasses.Set(":expanded", true);
        base.Open();
        ScheduleSiblingOcclusionUpdate();
        SelectRealizedItemWhenReady(index, openSubMenu);
    }

    private void ScheduleSiblingOcclusionUpdate()
    {
        UpdateSiblingOcclusion();
        Dispatcher.UIThread.Post(UpdateSiblingOcclusion, DispatcherPriority.Loaded);
    }

    private void SelectRealizedItemWhenReady(int index, bool openSubMenu)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsExpanded || ItemCount == 0)
            {
                return;
            }

            UpdateSiblingOcclusion();

            var clamped = Math.Clamp(index, 0, ItemCount - 1);
            if (ContainerFromIndex(clamped) is MenuItem target && target.IsEffectivelyEnabled)
            {
                SelectedItem = target;
                target.Focus();
                if (openSubMenu && target.ItemCount > 0)
                {
                    target.IsSubMenuOpen = true;
                }
            }
        }, DispatcherPriority.Input);
    }

    private void RefreshOverlayMaxWidth()
    {
        var topLevel = _attachedTopLevel ?? TopLevel.GetTopLevel(this);
        if (topLevel is null || topLevel.Bounds.Width <= 0)
        {
            return;
        }

        var origin = this.TranslatePoint(default, topLevel) ?? default;
        var rightReserve = topLevel is DecoratedWindow dw && origin.Y <= dw.TitleBarHeight + 8.0
            ? (dw.CanResize ? 140.0 : 96.0)
            : 8.0;
        var rightLimit = topLevel.Bounds.Width - rightReserve;

        foreach (var ancestor in this.GetVisualAncestors())
        {
            if (ReferenceEquals(ancestor, topLevel))
            {
                break;
            }

            if (ancestor.ClipToBounds && ancestor.Bounds.Width > 0)
            {
                if (ancestor.TranslatePoint(new Point(ancestor.Bounds.Width, 0), topLevel) is { } clipRight)
                {
                    rightLimit = Math.Min(rightLimit, clipRight.X - 6.0);
                }
            }
        }

        OverlayMaxWidth = Math.Max(120.0, rightLimit - origin.X);
    }

    private void UpdateSiblingOcclusion()
    {
        if (!IsExpanded || !OccludesSiblings)
        {
            RestoreOccludedSiblings();
            return;
        }

        var topLevel = _attachedTopLevel ?? TopLevel.GetTopLevel(this);
        if (topLevel is null || _overlayBar is not { Bounds.Width: > 0 })
        {
            return;
        }

        var scopeRoot = FindOcclusionScopeRoot(topLevel);
        if (scopeRoot is null)
        {
            return;
        }

        if (this.TranslatePoint(default, topLevel) is not { } origin)
        {
            return;
        }

        var overlayLeft = origin.X - 2.0;
        var overlayRight = origin.X + _overlayBar.Bounds.Width + 6.0;
        var rowTop = origin.Y - 10.0;
        var rowBottom = origin.Y + Math.Max(28.0, Bounds.Height) + 10.0;

        var ancestorsOfMenu = new HashSet<Visual>(this.GetVisualAncestors());
        var candidates = new List<Control>();
        CollectOccludableItems(scopeRoot, scopeRoot, ancestorsOfMenu, parentUnwrappedSlot: false, candidates);

        var currentlyOverlapped = new HashSet<Control>();
        foreach (var item in candidates)
        {
            if (!item.IsVisible || item.Bounds.Width <= 0 || item.Bounds.Height <= 0)
            {
                continue;
            }

            if (item.TranslatePoint(default, topLevel) is not { } itemOrigin)
            {
                continue;
            }

            var itemLeft = itemOrigin.X;
            var itemRight = itemOrigin.X + item.Bounds.Width;
            var itemTop = itemOrigin.Y;
            var itemBottom = itemOrigin.Y + item.Bounds.Height;

            if (itemRight > overlayLeft &&
                itemLeft < overlayRight &&
                itemBottom > rowTop &&
                itemTop < rowBottom)
            {
                currentlyOverlapped.Add(item);
                if (!_occludedSiblings.ContainsKey(item))
                {
                    _occludedSiblings[item] = (item.Opacity, item.IsHitTestVisible);
                    item.SetCurrentValue(OpacityProperty, 0.0);
                    item.SetCurrentValue(IsHitTestVisibleProperty, false);
                }
            }
        }

        if (_occludedSiblings.Count > currentlyOverlapped.Count)
        {
            var toRestore = new List<Control>();
            foreach (var kvp in _occludedSiblings)
            {
                if (!currentlyOverlapped.Contains(kvp.Key))
                {
                    kvp.Key.SetCurrentValue(OpacityProperty, kvp.Value.Opacity);
                    kvp.Key.SetCurrentValue(IsHitTestVisibleProperty, kvp.Value.IsHitTestVisible);
                    toRestore.Add(kvp.Key);
                }
            }

            foreach (var key in toRestore)
            {
                _occludedSiblings.Remove(key);
            }
        }
    }

    private void RestoreOccludedSiblings()
    {
        if (_occludedSiblings.Count == 0)
        {
            return;
        }

        foreach (var (control, state) in _occludedSiblings)
        {
            control.SetCurrentValue(OpacityProperty, state.Opacity);
            control.SetCurrentValue(IsHitTestVisibleProperty, state.IsHitTestVisible);
        }

        _occludedSiblings.Clear();
    }

    private Visual? FindOcclusionScopeRoot(TopLevel topLevel)
    {
        foreach (var ancestor in this.GetVisualAncestors())
        {
            if (ReferenceEquals(ancestor, topLevel))
            {
                break;
            }

            if (GetIsOcclusionScope(ancestor))
            {
                return ancestor;
            }
        }

        return this.GetVisualParent() as Panel;
    }

    private void CollectOccludableItems(
        Visual node,
        Visual scopeRoot,
        HashSet<Visual> ancestorsOfMenu,
        bool parentUnwrappedSlot,
        List<Control> results)
    {
        if (ReferenceEquals(node, this))
        {
            return;
        }

        if (node is Control ctrl)
        {
            var role = WindowDecorationProperties.GetElementRole(ctrl);
            if (role is WindowDecorationsElementRole.TitleBar
                or WindowDecorationsElementRole.MinimizeButton
                or WindowDecorationsElementRole.MaximizeButton
                or WindowDecorationsElementRole.CloseButton
                or WindowDecorationsElementRole.FullScreenButton)
            {
                return;
            }
        }

        var isScopeRoot = ReferenceEquals(node, scopeRoot);
        var isMenuAncestor = ancestorsOfMenu.Contains(node);

        if (isScopeRoot && node is Decorator decorator)
        {
            if (decorator.Child is { } child)
            {
                CollectOccludableItems(child, scopeRoot, ancestorsOfMenu, parentUnwrappedSlot: true, results);
            }

            return;
        }

        if (node is ContentPresenter presenter)
        {
            if (presenter.Child is { } child)
            {
                CollectOccludableItems(child, scopeRoot, ancestorsOfMenu, parentUnwrappedSlot: true, results);
            }

            return;
        }

        if (node is Grid or DockPanel)
        {
            foreach (var child in node.GetVisualChildren())
            {
                CollectOccludableItems(child, scopeRoot, ancestorsOfMenu, parentUnwrappedSlot: true, results);
            }

            return;
        }

        if (node is Panel && (isScopeRoot || isMenuAncestor || parentUnwrappedSlot))
        {
            foreach (var child in node.GetVisualChildren())
            {
                CollectOccludableItems(child, scopeRoot, ancestorsOfMenu, parentUnwrappedSlot: false, results);
            }

            return;
        }

        if (node is Control item)
        {
            results.Add(item);
        }
    }

    private int FindMnemonicItemIndex(KeyEventArgs e)
    {
        var candidate = !string.IsNullOrEmpty(e.KeySymbol)
            ? e.KeySymbol
            : e.Key.ToString();
        if (string.IsNullOrEmpty(candidate) || candidate.Length != 1)
        {
            return -1;
        }

        var targetChar = char.ToUpperInvariant(candidate[0]);
        for (var i = 0; i < ItemCount; i++)
        {
            var item = Items[i];
            var headerText = item switch
            {
                MenuItem mi => mi.Header as string,
                string s => s,
                _ => null,
            };

            if (TryExtractMnemonic(headerText) is { } mnemonic &&
                char.ToUpperInvariant(mnemonic) == targetChar)
            {
                return i;
            }
        }

        return -1;
    }

    private static char? TryExtractMnemonic(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        for (var i = 0; i < text.Length - 1; i++)
        {
            if (text[i] == '_')
            {
                if (text[i + 1] == '_')
                {
                    i++;
                    continue;
                }

                var rune = Rune.GetRuneAt(text, i + 1);
                var str = rune.ToString();
                return str.Length > 0 ? str[0] : null;
            }
        }

        return null;
    }

    private void UpdateToggleGestureText()
    {
        ToggleGestureText = ToggleGesture is { } g
            ? PlatformKeyGestureConverter.ToPlatformString(g)
            : null;
    }
}
