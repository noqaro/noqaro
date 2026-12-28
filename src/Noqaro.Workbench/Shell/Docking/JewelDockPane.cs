using System.Collections.Immutable;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;
using R3;

namespace Noqaro.Workbench.Shell.Docking;

[PseudoClasses(":chrome-pinned", ":has-tabs", ":chromeless")]
[TemplatePart("PART_Header", typeof(Border))]
[TemplatePart("PART_TabStrip", typeof(ClosableTabStrip))]
[TemplatePart("PART_Subtitle", typeof(TextBlock))]
[TemplatePart("PART_TitleAddHost", typeof(ContentPresenter))]
[TemplatePart("PART_ActionsHost", typeof(StackPanel))]
[TemplatePart("PART_MoreButton", typeof(IconActionButton))]
[TemplatePart("PART_HideButton", typeof(Button))]
[TemplatePart("PART_ContentPresenter", typeof(ContentPresenter))]
public class JewelDockPane : HeaderedContentControl
{
    public const double DefaultLeftSize = 280;
    public const double DefaultRightSize = 280;
    public const double DefaultBottomSize = 260;
    public const double DefaultMinSize = 120;

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<JewelDockPane, string?>(nameof(Title));

    public static readonly StyledProperty<IconKey?> IconProperty =
        AvaloniaProperty.Register<JewelDockPane, IconKey?>(nameof(Icon));

    public static readonly StyledProperty<DockLocation> LocationProperty =
        AvaloniaProperty.Register<JewelDockPane, DockLocation>(nameof(Location), DockLocation.Left);

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<JewelDockPane, bool>(nameof(IsExpanded), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<JewelDockPane, double>(nameof(Size), double.NaN, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> MinSizeProperty =
        AvaloniaProperty.Register<JewelDockPane, double>(nameof(MinSize), DefaultMinSize);

    public static readonly StyledProperty<DockPaneHeader> PaneHeaderProperty =
        AvaloniaProperty.Register<JewelDockPane, DockPaneHeader>(nameof(PaneHeader), DockPaneHeader.Empty);

    public static readonly StyledProperty<ImmutableArray<DockPaneToolbarItem>> ToolbarActionsProperty =
        AvaloniaProperty.Register<JewelDockPane, ImmutableArray<DockPaneToolbarItem>>(nameof(ToolbarActions), []);

    public static readonly StyledProperty<ImmutableArray<DockPaneMenuItem>> OverflowActionsProperty =
        AvaloniaProperty.Register<JewelDockPane, ImmutableArray<DockPaneMenuItem>>(nameof(OverflowActions), []);

    public static readonly StyledProperty<bool> AlwaysShowActionsProperty =
        AvaloniaProperty.Register<JewelDockPane, bool>(nameof(AlwaysShowActions));

    public static readonly StyledProperty<ICommand?> ToggleCommandProperty =
        AvaloniaProperty.Register<JewelDockPane, ICommand?>(nameof(ToggleCommand));

    public static readonly StyledProperty<string> MoreOptionsTooltipProperty =
        AvaloniaProperty.Register<JewelDockPane, string>(nameof(MoreOptionsTooltip), "More Options");

    public static readonly StyledProperty<string> HideTooltipProperty =
        AvaloniaProperty.Register<JewelDockPane, string>(nameof(HideTooltip), "Hide");

    public static readonly StyledProperty<bool> IsChromelessProperty =
        AvaloniaProperty.Register<JewelDockPane, bool>(nameof(IsChromeless));

    public static readonly StyledProperty<bool> IsContextualProperty =
        AvaloniaProperty.Register<JewelDockPane, bool>(nameof(IsContextual));

    public static readonly StyledProperty<bool> IsAvailableProperty =
        AvaloniaProperty.Register<JewelDockPane, bool>(nameof(IsAvailable), true);

    private Border? _header;
    private ClosableTabStrip? _tabStrip;
    private TextBlock? _subtitle;
    private ContentPresenter? _titleAddHost;
    private StackPanel? _actionsHost;
    private IconActionButton? _moreButton;
    private Button? _hideButton;
    private MenuFlyout? _overflowFlyout;
    private ImmutableArray<DockPaneTab> _renderedTabs = [];
    private DockPaneCommandItem? _renderedAddAction;
    private DockPaneTabsHeader? _activeTabsHeader;
    private DisposableBag _headerSubscriptions;
    private DisposableBag _toolbarSubscriptions;
    private DisposableBag _overflowSubscriptions;
    private bool _isOverflowMenuOpen;
    private bool _syncingTabs;

    public JewelDockPane()
    {
        Focusable = true;
        ClipToBounds = true;
        Classes.CollectionChanged += (_, _) => SyncTabStripActiveState();
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public IconKey? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public DockLocation Location
    {
        get => GetValue(LocationProperty);
        set => SetValue(LocationProperty, value);
    }

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public double MinSize
    {
        get => GetValue(MinSizeProperty);
        set => SetValue(MinSizeProperty, value);
    }

    public DockPaneHeader PaneHeader
    {
        get => GetValue(PaneHeaderProperty);
        set => SetValue(PaneHeaderProperty, value);
    }

    public ImmutableArray<DockPaneToolbarItem> ToolbarActions
    {
        get => GetValue(ToolbarActionsProperty);
        set => SetValue(ToolbarActionsProperty, value);
    }

    public ImmutableArray<DockPaneMenuItem> OverflowActions
    {
        get => GetValue(OverflowActionsProperty);
        set => SetValue(OverflowActionsProperty, value);
    }

    public bool AlwaysShowActions
    {
        get => GetValue(AlwaysShowActionsProperty);
        set => SetValue(AlwaysShowActionsProperty, value);
    }

    public ICommand? ToggleCommand
    {
        get => GetValue(ToggleCommandProperty);
        set => SetValue(ToggleCommandProperty, value);
    }

    public string MoreOptionsTooltip
    {
        get => GetValue(MoreOptionsTooltipProperty);
        set => SetValue(MoreOptionsTooltipProperty, value);
    }

    public string HideTooltip
    {
        get => GetValue(HideTooltipProperty);
        set => SetValue(HideTooltipProperty, value);
    }

    public bool IsChromeless
    {
        get => GetValue(IsChromelessProperty);
        set => SetValue(IsChromelessProperty, value);
    }

    public bool IsContextual
    {
        get => GetValue(IsContextualProperty);
        set => SetValue(IsContextualProperty, value);
    }

    public bool IsAvailable
    {
        get => GetValue(IsAvailableProperty);
        set => SetValue(IsAvailableProperty, value);
    }

    internal JewelDock? Owner { get; set; }
    public object? PaneKey { get; set; }
    public ContentPresenter? ContentHost { get; private set; }

    internal double ValidMinSize => double.IsFinite(MinSize) && MinSize > 0 ? MinSize : DefaultMinSize;

    internal double PreferredSize
    {
        get
        {
            var defaultSize = Location switch
            {
                DockLocation.Left => DefaultLeftSize,
                DockLocation.Right => DefaultRightSize,
                _ => DefaultBottomSize
            };
            var value = double.IsFinite(Size) && Size > 0 ? Size : defaultSize;
            return Math.Max(value, ValidMinSize);
        }
    }

    internal void RequestToggle()
    {
        if (ToggleCommand is { } command)
        {
            if (command.CanExecute(null))
                command.Execute(null);
            return;
        }

        SetCurrentValue(IsExpandedProperty, !IsExpanded);
    }

    public void ReleaseContentControls()
    {
        _headerSubscriptions.Dispose();
        _headerSubscriptions = default;
        _toolbarSubscriptions.Dispose();
        _toolbarSubscriptions = default;
        _overflowSubscriptions.Dispose();
        _overflowSubscriptions = default;

        if (ContentHost is not null)
        {
            ContentHost.Content = null;
            ContentHost.UpdateChild();
        }

        Content = null;
        PaneHeader = DockPaneHeader.Empty;
        ToolbarActions = [];
        OverflowActions = [];
        AlwaysShowActions = false;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_hideButton is not null)
            _hideButton.Click -= OnHideClicked;
        if (_header is not null)
            _header.PointerPressed -= OnHeaderPointerPressed;
        if (_tabStrip is not null)
        {
            _tabStrip.SelectionChanged -= OnTabSelectionChanged;
            _tabStrip.TabClosed -= OnTabClosed;
        }
        if (_overflowFlyout is not null)
        {
            _overflowFlyout.Opened -= OnOverflowOpened;
            _overflowFlyout.Closed -= OnOverflowClosed;
        }

        base.OnApplyTemplate(e);

        _header = e.NameScope.Find<Border>("PART_Header");
        _tabStrip = e.NameScope.Find<ClosableTabStrip>("PART_TabStrip");
        _subtitle = e.NameScope.Find<TextBlock>("PART_Subtitle");
        _titleAddHost = e.NameScope.Find<ContentPresenter>("PART_TitleAddHost");
        _actionsHost = e.NameScope.Find<StackPanel>("PART_ActionsHost");
        _moreButton = e.NameScope.Find<IconActionButton>("PART_MoreButton");
        _hideButton = e.NameScope.Find<Button>("PART_HideButton");
        ContentHost = e.NameScope.Find<ContentPresenter>("PART_ContentPresenter");

        if (_hideButton is not null)
            _hideButton.Click += OnHideClicked;
        if (_header is not null)
            _header.PointerPressed += OnHeaderPointerPressed;
        if (_tabStrip is not null)
        {
            _tabStrip.SelectionChanged += OnTabSelectionChanged;
            _tabStrip.TabClosed += OnTabClosed;
            SyncTabStripActiveState();
        }

        if (_moreButton is not null)
        {
            _overflowFlyout = new MenuFlyout
            {
                Placement = PlacementMode.BottomEdgeAlignedRight,
                VerticalOffset = 2
            };
            _overflowFlyout.Opened += OnOverflowOpened;
            _overflowFlyout.Closed += OnOverflowClosed;
            _moreButton.Flyout = _overflowFlyout;
        }

        ApplyPaneHeader(PaneHeader);
        ApplyToolbarActions(ToolbarActions);
        ApplyOverflowActions(OverflowActions);
        UpdateChromePinned();
        PseudoClasses.Set(":chromeless", IsChromeless);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _headerSubscriptions.Dispose();
        _headerSubscriptions = default;
        _toolbarSubscriptions.Dispose();
        _toolbarSubscriptions = default;
        _overflowSubscriptions.Dispose();
        _overflowSubscriptions = default;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyPaneHeader(PaneHeader);
        if (_actionsHost is not null && _actionsHost.Children.Count == 0 && !ToolbarActions.IsDefaultOrEmpty)
            ApplyToolbarActions(ToolbarActions);
        if (_overflowFlyout is not null && _overflowFlyout.Items.Count == 0 && !OverflowActions.IsDefaultOrEmpty)
            ApplyOverflowActions(OverflowActions);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PaneHeaderProperty)
            ApplyPaneHeader(change.GetNewValue<DockPaneHeader>());
        else if (change.Property == ToolbarActionsProperty)
            ApplyToolbarActions(change.GetNewValue<ImmutableArray<DockPaneToolbarItem>>());
        else if (change.Property == OverflowActionsProperty)
            ApplyOverflowActions(change.GetNewValue<ImmutableArray<DockPaneMenuItem>>());
        else if (change.Property == AlwaysShowActionsProperty)
            UpdateChromePinned();
        else if (change.Property == IsChromelessProperty)
            PseudoClasses.Set(":chromeless", change.GetNewValue<bool>());

        Owner?.OnPanePropertyChanged(this, change);
    }

    private void ApplyPaneHeader(DockPaneHeader header)
    {
        _headerSubscriptions.Dispose();
        _headerSubscriptions = default;
        _renderedAddAction = null;

        _activeTabsHeader = header.Value as DockPaneTabsHeader;
        var tabs = _activeTabsHeader?.Tabs ?? [];
        var hasTabs = !tabs.IsDefaultOrEmpty;
        PseudoClasses.Set(":has-tabs", hasTabs);

        if (_tabStrip is not null)
        {
            _syncingTabs = true;
            try
            {
                var nextTabs = hasTabs ? tabs : [];
                if (!_renderedTabs.SequenceEqual(nextTabs))
                {
                    _renderedTabs = nextTabs;
                    _tabStrip.ItemsSource = hasTabs ? nextTabs : null;
                }

                if (hasTabs)
                {
                    var activeId = _activeTabsHeader!.ActiveTabId ?? nextTabs[0].Id;
                    var targetIndex = 0;
                    for (var i = 0; i < nextTabs.Length; i++)
                    {
                        if (string.Equals(nextTabs[i].Id, activeId, StringComparison.Ordinal))
                        {
                            targetIndex = i;
                            break;
                        }
                    }

                    _tabStrip.SelectedIndex = targetIndex;
                }
                else
                {
                    _tabStrip.SelectedIndex = -1;
                }

                var stripAdd = hasTabs ? _activeTabsHeader?.AddTabAction : null;
                if (!Equals(_renderedAddAction, stripAdd))
                {
                    _renderedAddAction = stripAdd;
                    _tabStrip.RightContent = stripAdd is not null ? CreateAddTabButton(stripAdd, ref _headerSubscriptions) : null;
                }
                else if (stripAdd is null)
                {
                    _tabStrip.RightContent = null;
                }
            }
            finally
            {
                _syncingTabs = false;
            }
        }

        if (_titleAddHost is not null)
        {
            // When in tabs mode with 0 open tabs (e.g. last terminal session closed), keep the "+" button accessible next to the title.
            var fallbackAdd = !hasTabs ? _activeTabsHeader?.AddTabAction : null;
            _titleAddHost.Content = fallbackAdd is not null ? CreateAddTabButton(fallbackAdd, ref _headerSubscriptions) : null;
            _titleAddHost.IsVisible = fallbackAdd is not null;
        }

        if (_subtitle is not null)
        {
            var subtitleText = header.Value is DockPaneTitleHeader titleHeader ? titleHeader.Subtitle : null;
            var hasSubtitle = !string.IsNullOrWhiteSpace(subtitleText);
            _subtitle.Text = subtitleText ?? string.Empty;
            _subtitle.IsVisible = hasSubtitle && !hasTabs;
        }
    }

    private void ApplyToolbarActions(ImmutableArray<DockPaneToolbarItem> actions)
    {
        _toolbarSubscriptions.Dispose();
        _toolbarSubscriptions = default;

        if (_actionsHost is null)
            return;

        _actionsHost.Children.Clear();
        if (!actions.IsDefaultOrEmpty)
        {
            foreach (var item in actions)
            {
                switch (item.Value)
                {
                    case DockPaneCommandItem cmd:
                    {
                        var btn = new IconActionButton
                        {
                            IconSize = 16
                        };
                        ApplyIconToButton(btn, cmd.Icon);
                        ToolTip.SetTip(btn, FormatActionTooltip(cmd.Title, cmd.GestureHint));
                        AutomationProperties.SetName(btn, cmd.Title);
                        BindCommandToButton(btn, cmd.Command, ref _toolbarSubscriptions);
                        _actionsHost.Children.Add(btn);
                        break;
                    }
                    case DockPaneToggleItem toggle:
                    {
                        var btn = new ToggleIconActionButton
                        {
                            IconSize = 16,
                            IsChecked = toggle.IsChecked.CurrentValue,
                            IsEnabled = toggle.IsEnabled.CurrentValue
                        };
                        ApplyIconToToggleButton(btn, toggle.Icon);
                        ToolTip.SetTip(btn, FormatActionTooltip(toggle.Title, toggle.GestureHint));
                        AutomationProperties.SetName(btn, toggle.Title);

                        _toolbarSubscriptions.Add(toggle.IsChecked.Subscribe(isChecked =>
                        {
                            btn.SetCurrentValue(ToggleButton.IsCheckedProperty, isChecked);
                            UpdateChromePinned();
                        }));
                        _toolbarSubscriptions.Add(toggle.IsEnabled.Subscribe(isEnabled =>
                        {
                            btn.SetCurrentValue(IsEnabledProperty, isEnabled);
                        }));

                        btn.Click += (_, _) =>
                        {
                            var nextChecked = !toggle.IsChecked.CurrentValue;
                            toggle.OnToggle?.Invoke(nextChecked);
                            btn.SetCurrentValue(ToggleButton.IsCheckedProperty, toggle.IsChecked.CurrentValue);
                        };
                        _actionsHost.Children.Add(btn);
                        break;
                    }
                }
            }
        }

        UpdateChromePinned();
    }

    private void ApplyOverflowActions(ImmutableArray<DockPaneMenuItem> items)
    {
        _overflowSubscriptions.Dispose();
        _overflowSubscriptions = default;

        if (_moreButton is null || _overflowFlyout is null)
            return;

        var hasOverflow = !items.IsDefaultOrEmpty;
        _moreButton.IsVisible = hasOverflow;
        _overflowFlyout.Items.Clear();

        if (hasOverflow)
        {
            foreach (var item in items)
            {
                switch (item.Value)
                {
                    case DockPaneSeparatorItem:
                        _overflowFlyout.Items.Add(new Separator());
                        break;
                    case DockPaneCommandItem cmd:
                    {
                        var mi = new MenuItem
                        {
                            Header = cmd.Title,
                            InputGesture = cmd.GestureHint
                        };
                        if (cmd.Icon is not null)
                            mi.Icon = new Icon { IconSize = 14, Key = cmd.Icon };
                        BindCommandToMenuItem(mi, cmd.Command, ref _overflowSubscriptions);
                        _overflowFlyout.Items.Add(mi);
                        break;
                    }
                    case DockPaneToggleItem toggle:
                    {
                        var mi = new MenuItem
                        {
                            Header = toggle.Title,
                            ToggleType = MenuItemToggleType.CheckBox,
                            IsChecked = toggle.IsChecked.CurrentValue,
                            IsEnabled = toggle.IsEnabled.CurrentValue,
                            InputGesture = toggle.GestureHint
                        };
                        if (toggle.Icon is not null)
                            mi.Icon = new Icon { IconSize = 14, Key = toggle.Icon };

                        _overflowSubscriptions.Add(toggle.IsChecked.Subscribe(isChecked =>
                        {
                            mi.SetCurrentValue(MenuItem.IsCheckedProperty, isChecked);
                        }));
                        _overflowSubscriptions.Add(toggle.IsEnabled.Subscribe(isEnabled =>
                        {
                            mi.SetCurrentValue(IsEnabledProperty, isEnabled);
                        }));

                        mi.Click += (_, _) =>
                        {
                            var nextChecked = !toggle.IsChecked.CurrentValue;
                            toggle.OnToggle?.Invoke(nextChecked);
                            mi.SetCurrentValue(MenuItem.IsCheckedProperty, toggle.IsChecked.CurrentValue);
                        };
                        _overflowFlyout.Items.Add(mi);
                        break;
                    }
                }
            }
        }
        else if (_isOverflowMenuOpen)
        {
            _overflowFlyout.Hide();
        }
    }

    private static IconActionButton CreateAddTabButton(DockPaneCommandItem addAction, ref DisposableBag subscriptions)
    {
        var addBtn = new IconActionButton
        {
            IconSize = 14
        };
        ApplyIconToButton(addBtn, addAction.Icon);
        ToolTip.SetTip(addBtn, FormatActionTooltip(addAction.Title, addAction.GestureHint));
        AutomationProperties.SetName(addBtn, addAction.Title);
        BindCommandToButton(addBtn, addAction.Command, ref subscriptions);
        return addBtn;
    }

    // JewelDockPaneHost attaches panes as visual children (not logical children), which causes Avalonia's built-in
    // Button.Command / MenuItem.Command CanExecute listener to short-circuit on IsAttachedToLogicalTree == false.
    // Explicit binding keeps IsEnabled synchronized in-place regardless of logical-tree attachment.
    private static void BindCommandToButton(Button button, ICommand command, ref DisposableBag subscriptions)
    {
        void SyncCanExecute() => button.SetCurrentValue(IsEnabledProperty, command.CanExecute(null));
        EventHandler handler = (_, _) => SyncCanExecute();

        SyncCanExecute();
        command.CanExecuteChanged += handler;
        subscriptions.Add(Disposable.Create(() => command.CanExecuteChanged -= handler));
        button.Click += (_, _) =>
        {
            if (command.CanExecute(null))
                command.Execute(null);
        };
    }

    private static void BindCommandToMenuItem(MenuItem menuItem, ICommand command, ref DisposableBag subscriptions)
    {
        void SyncCanExecute() => menuItem.SetCurrentValue(IsEnabledProperty, command.CanExecute(null));
        EventHandler handler = (_, _) => SyncCanExecute();

        SyncCanExecute();
        command.CanExecuteChanged += handler;
        subscriptions.Add(Disposable.Create(() => command.CanExecuteChanged -= handler));
        menuItem.Click += (_, _) =>
        {
            if (command.CanExecute(null))
                command.Execute(null);
        };
    }

    private void UpdateChromePinned() =>
        PseudoClasses.Set(":chrome-pinned", AlwaysShowActions || HasActiveToggle() || _isOverflowMenuOpen);

    private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingTabs)
            return;

        if (_tabStrip?.SelectedItem is DockPaneTab tab)
            _activeTabsHeader?.OnSelect?.Invoke(tab.Id);
    }

    private void OnTabClosed(object? sender, TabClosedEventArgs e)
    {
        if (e.Item is DockPaneTab tab)
            _activeTabsHeader?.OnClose?.Invoke(tab.Id);
    }

    private void SyncTabStripActiveState()
    {
        if (_tabStrip is not null)
            _tabStrip.IsActive = Classes.Contains("pane-focused");
    }

    private static void ApplyIconToButton(IconActionButton button, IconKey? icon) =>
        button.Icon = icon ?? AllIconsKeys.General.RunAnything;

    private static void ApplyIconToToggleButton(ToggleIconActionButton button, IconKey? icon) =>
        button.Icon = icon ?? AllIconsKeys.General.RunAnything;

    private static string FormatActionTooltip(string title, KeyGesture? gestureHint) =>
        gestureHint is null ? title : $"{title} ({gestureHint})";

    private void OnOverflowOpened(object? sender, EventArgs e)
    {
        _isOverflowMenuOpen = true;
        UpdateChromePinned();
    }

    private void OnOverflowClosed(object? sender, EventArgs e)
    {
        _isOverflowMenuOpen = false;
        UpdateChromePinned();
    }

    private bool HasActiveToggle() =>
        !ToolbarActions.IsDefaultOrEmpty &&
        ToolbarActions.Any(static a => a.Value is DockPaneToggleItem { IsChecked.CurrentValue: true });

    private void OnHideClicked(object? sender, RoutedEventArgs e)
    {
        if (IsExpanded)
            RequestToggle();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.Handled)
            Focus(NavigationMethod.Pointer);
    }
}
