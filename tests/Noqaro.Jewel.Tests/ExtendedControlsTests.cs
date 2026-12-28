using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls;
using Xunit;

namespace Noqaro.Jewel.Tests;

public sealed class ExtendedControlsTests
{
    [AvaloniaFact]
    public void ClosableTabControl_Supports_Pinned_Dirty_Badge_And_Close_Guards()
    {
        var pinnedDirty = new ClosableTabItem { Header = "PinnedDirty", IsPinned = true, IsDirty = true };
        var cancelable = new ClosableTabItem { Header = "Dirty", IsDirty = true };
        cancelable.Closing += (_, e) => e.Cancel = true;
        var closable = new ClosableTabItem { Header = "Normal" };

        var tabs = new ClosableTabControl
        {
            Variant = TabVariant.Editor,
            Items = { pinnedDirty, cancelable, closable },
        };

        var win = new DecoratedWindow { Content = tabs, Width = 520, Height = 300 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var pinIcon = pinnedDirty.GetVisualDescendants().OfType<Icon>().First(i => i.Name == "PART_PinIcon");
        var dirtyDot = pinnedDirty.GetVisualDescendants().OfType<Ellipse>().First(e => e.Name == "PART_DirtyDot");
        Assert.True(pinIcon.IsVisible);
        Assert.NotNull(pinIcon.BadgeBrush);
        Assert.False(dirtyDot.IsVisible);

        Assert.False(pinnedDirty.RequestClose());
        Assert.False(cancelable.RequestClose());
        Assert.Equal(3, tabs.Items.Count);

        Assert.True(closable.RequestClose());
        Assert.Equal(2, tabs.Items.Count);

        win.Close();
    }

    [AvaloniaFact]
    public void ClosableTabStrip_Supports_KeyboardNavigation_CloseGuard_And_Events()
    {
        var first = new ClosableTabStripItem { Content = "First", IsDirty = true };
        var second = new ClosableTabStripItem { Content = "Second" };
        var third = new ClosableTabStripItem { Content = "Third" };

        var closedItems = new List<object?>();
        var strip = new ClosableTabStrip
        {
            Variant = TabVariant.Editor,
            Items = { first, second, third },
            SelectedIndex = 0,
        };
        strip.TabClosing += (_, e) =>
        {
            if (ReferenceEquals(e.Item, first))
                e.Cancel = true;
        };
        strip.TabClosed += (_, e) => closedItems.Add(e.Item);

        var win = new DecoratedWindow { Content = strip, Width = 520, Height = 120 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        // Left wraps from index 0 to index 2.
        first.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left, Source = first });
        Assert.Equal(2, strip.SelectedIndex);

        // Right wraps from index 2 to index 0.
        third.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right, Source = third });
        Assert.Equal(0, strip.SelectedIndex);

        // End jumps to last; Home jumps to first.
        first.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.End, Source = first });
        Assert.Equal(2, strip.SelectedIndex);
        third.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Home, Source = third });
        Assert.Equal(0, strip.SelectedIndex);

        // Delete on guarded first tab is canceled; Delete on second tab closes it and raises TabClosed.
        first.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete, Source = first });
        Assert.Equal(3, strip.Items.Count);
        Assert.Empty(closedItems);

        second.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete, Source = second });
        Assert.Equal(2, strip.Items.Count);
        Assert.Single(closedItems);

        win.Close();
    }

    [AvaloniaFact]
    public void SegmentedControl_Supports_Keyboard_WrapAround_Navigation()
    {
        var seg = new SegmentedControl
        {
            ItemsSource = new[] { "One", "Two", "Three" },
            SelectedIndex = 1,
        };

        var win = new Window { Content = seg, Width = 320, Height = 100 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var firstItem = Assert.IsType<SegmentedControlItem>(seg.ContainerFromIndex(0));
        Assert.False(firstItem.Focusable);

        seg.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
        Assert.Equal(2, seg.SelectedIndex);

        seg.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
        Assert.Equal(0, seg.SelectedIndex);

        win.Close();
    }

    [AvaloniaFact]
    public void GotItFlyout_Opens_And_Closes_Via_PopupFlyoutBase()
    {
        var target = new Button { Content = "Anchor" };
        var win = new Window { Content = target, Width = 400, Height = 300 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var flyout = new GotItFlyout
        {
            Header = "Quick Tip",
            Text = "Body",
            BalloonPlacement = GotItPlacement.Top,
        };

        flyout.ShowAt(target);
        Dispatcher.UIThread.RunJobs();
        Assert.True(flyout.IsOpen);

        flyout.Hide();
        Dispatcher.UIThread.RunJobs();
        Assert.False(flyout.IsOpen);

        win.Close();
    }

    [AvaloniaFact]
    public void CompactMenu_Maintains_Fixed_Footprint_Switches_On_Hover_And_Occludes_Overlapped_Siblings()
    {
        var logo = new Border { Width = 22, Height = 22 };
        var compactMenu = new CompactMenu
        {
            Items =
            {
                new MenuItem { Header = "文件(_F)", Items = { new MenuItem { Header = "新建" } } },
                new MenuItem { Header = "编辑(_E)", Items = { new MenuItem { Header = "复制" } } },
                new MenuItem { Header = "视图(_V)", Items = { new MenuItem { Header = "状态栏" } } },
            },
        };
        var adjacentButton = new Button { Classes = { "icon" }, Width = 28, Height = 28 };
        var farRightButton = new Button { Classes = { "icon" }, Width = 28, Height = 28 };

        var win = new DecoratedWindow
        {
            Width = 640,
            Height = 320,
            TitleBarLeftContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { logo, compactMenu, adjacentButton },
            },
            TitleBarRightContent = farRightButton,
        };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(32.0, compactMenu.Bounds.Width);

        compactMenu.ExpandAndOpenFirst();
        Dispatcher.UIThread.RunJobs();

        Assert.True(compactMenu.IsExpanded);
        Assert.Equal(32.0, compactMenu.Bounds.Width);
        Assert.Equal(1.0, logo.Opacity);
        Assert.Equal(0.0, adjacentButton.Opacity);
        Assert.Equal(1.0, farRightButton.Opacity);

        var fileItem = Assert.IsType<MenuItem>(compactMenu.ContainerFromIndex(0));
        var editItem = Assert.IsType<MenuItem>(compactMenu.ContainerFromIndex(1));
        Assert.True(fileItem.IsSubMenuOpen);

        var editCenter = editItem.TranslatePoint(new Point(editItem.Bounds.Width / 2, editItem.Bounds.Height / 2), win)!.Value;
        win.MouseMove(editCenter);
        Dispatcher.UIThread.RunJobs();
        Assert.False(fileItem.IsSubMenuOpen);
        Assert.True(editItem.IsSubMenuOpen);

        compactMenu.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1.0, adjacentButton.Opacity);
        Assert.True(adjacentButton.IsHitTestVisible);

        win.Close();
    }
}
