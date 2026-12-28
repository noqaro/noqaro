using System.Collections.Immutable;
using System.Windows.Input;
using Avalonia.Input;
using Noqaro.Jewel.Icons;
using R3;

namespace Noqaro.Workbench.Shell.Docking;

public enum DockLocation
{
    Left,
    Right,
    Bottom
}

public sealed record DockPaneTab(
    string Id,
    string Title,
    bool IsClosable = false,
    bool IsPinned = false,
    bool IsDirty = false,
    string? ToolTip = null);

public sealed record DockPaneCommandItem(
    string Title,
    ICommand Command,
    IconKey? Icon = null,
    KeyGesture? GestureHint = null);

public sealed record DockPaneToggleItem(
    string Title,
    ReadOnlyReactiveProperty<bool> IsChecked,
    ReadOnlyReactiveProperty<bool> IsEnabled,
    IconKey? Icon = null,
    KeyGesture? GestureHint = null,
    Action<bool>? OnToggle = null);

public sealed record DockPaneSeparatorItem
{
    private DockPaneSeparatorItem() { }
    public static DockPaneSeparatorItem Instance { get; } = new();
}

public union DockPaneToolbarItem(DockPaneCommandItem, DockPaneToggleItem);

public union DockPaneMenuItem(DockPaneCommandItem, DockPaneToggleItem, DockPaneSeparatorItem);

public sealed record DockPaneTitleHeader(string? Subtitle = null);

public sealed record DockPaneTabsHeader(
    ImmutableArray<DockPaneTab> Tabs,
    string? ActiveTabId = null,
    Action<string>? OnSelect = null,
    Action<string>? OnClose = null,
    DockPaneCommandItem? AddTabAction = null)
{
    public ImmutableArray<DockPaneTab> Tabs { get; init; } = Tabs.IsDefault ? [] : Tabs;
}

public union DockPaneHeader(DockPaneTitleHeader, DockPaneTabsHeader)
{
    public static DockPaneHeader Empty { get; } = new DockPaneTitleHeader();
}
