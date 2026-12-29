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
    public void AdvancedTabStrip_Supports_KeyboardNavigation_CloseGuard_And_Events()
    {
        var first = new AdvancedTabStripItem { Content = "First", IsDirty = true };
        var second = new AdvancedTabStripItem { Content = "Second" };
        var third = new AdvancedTabStripItem { Content = "Third" };

        var closedItems = new List<object?>();
        var strip = new AdvancedTabStrip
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
    public void AdvancedTabStrip_StickyPinnedZone_FreezesPinnedTabs_HardClipsUnpinned_AndCapsDualOverflow()
    {
        var pinned = new AdvancedTabStripItem { Content = "Decorations.cs", IsPinned = true, Width = 120 };
        var u1 = new AdvancedTabStripItem { Content = "Preview README.md", Width = 140 };
        var u2 = new AdvancedTabStripItem { Content = "FileExplorer.axaml.cs", Width = 150 };
        var u3 = new AdvancedTabStripItem { Content = "WorkbenchTabHost.cs", Width = 150 };

        var strip = new AdvancedTabStrip
        {
            Variant = TabVariant.Editor,
            Width = 360,
            LeftContent = new TextBlock { Text = "Lead" },
            Items = { pinned, u1, u2, u3 },
            SelectedIndex = 0,
        };

        var win = new Window { Content = strip, Width = 400, Height = 100 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var panel = strip.GetVisualDescendants().OfType<AdvancedTabStripPanel>().Single();
        var scroller = strip.GetVisualDescendants().OfType<TabScrollViewer>().Single();

        Assert.Equal(120.0, panel.PinnedViewportWidth, 1);
        Assert.Equal(121.0, panel.UnpinnedViewportLeft, 1);
        Assert.Equal(0.0, pinned.Bounds.X, 1);

        // Scroll unpinned viewport by 44px: pinned tab stays frozen at X=0, while u1 slides behind and gets hard-clipped.
        scroller.Offset = new Vector(44, 0);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0.0, pinned.Bounds.X, 1);
        Assert.Equal(121.0 - 44.0, u1.Bounds.X, 1);
        var clip = Assert.IsType<Avalonia.Media.RectangleGeometry>(u1.Clip);
        Assert.Equal(44.0, clip.Rect.X, 1);
        Assert.Equal(140.0 - 44.0, clip.Rect.Width, 1);

        // Add more pinned tabs so both pinned and unpinned overflow: pinned viewport caps at MaxPinnedWidthRatio (50%)
        // and each zone scrolls independently via mouse wheel.
        for (var i = 0; i < 4; i++)
            strip.Items.Insert(1, new AdvancedTabStripItem { Content = $"Pinned{i}.cs", IsPinned = true, Width = 110 });
        Dispatcher.UIThread.RunJobs();

        Assert.True(panel.PinnedExtentWidth > panel.PinnedViewportWidth);
        Assert.True(panel.PinnedViewportWidth <= (panel.Bounds.Width * 0.5) + 1.0);

        var unpinBefore = scroller.Offset.X;
        scroller.RaiseEvent(new PointerWheelEventArgs(
            scroller,
            new Pointer(11, PointerType.Mouse, true),
            win,
            panel.TranslatePoint(new Point(20, 16), win)!.Value,
            0,
            new PointerPointProperties(),
            KeyModifiers.None,
            new Vector(0, -1)));
        Dispatcher.UIThread.RunJobs();

        Assert.True(panel.PinnedOffsetX > 0);
        Assert.Equal(unpinBefore, scroller.Offset.X, 1);

        win.Close();
    }

    [AvaloniaFact]
    public void AdvancedTabStrip_Supports_PartitionConstrained_DragReorder_EscapeCancel_And_AltArrow()
    {
        var pinA = new AdvancedTabStripItem { Content = "PinA", IsPinned = true, Width = 90 };
        var pinB = new AdvancedTabStripItem { Content = "PinB", IsPinned = true, Width = 90 };
        var tab1 = new AdvancedTabStripItem { Content = "Tab1", Width = 100 };
        var tab2 = new AdvancedTabStripItem { Content = "Tab2", Width = 100 };
        var tab3 = new AdvancedTabStripItem { Content = "Tab3", Width = 100 };

        var reorders = new List<(object? Item, int OldIndex, int NewIndex)>();
        var strip = new AdvancedTabStrip
        {
            Variant = TabVariant.Editor,
            Width = 560,
            Items = { pinA, pinB, tab1, tab2, tab3 },
            SelectedIndex = 2,
        };
        strip.TabReordered += (_, e) => reorders.Add((e.Item, e.OldIndex, e.NewIndex));

        var win = new Window { Content = strip, Width = 600, Height = 100 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        // 1. Drag tab1向右越过 tab2 中线并释放 -> Tab1 从 #2 移至 #3
        var start1 = tab1.TranslatePoint(new Point(50, 20), win)!.Value;
        win.MouseMove(start1);
        win.MouseDown(start1, MouseButton.Left);
        win.MouseMove(new Point(start1.X + 115, start1.Y), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        win.MouseUp(new Point(start1.X + 115, start1.Y), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Single(reorders);
        Assert.Equal((tab1, 2, 3), reorders[0]);
        Assert.Same(tab2, strip.Items[2]);
        Assert.Same(tab1, strip.Items[3]);

        // 2. 将普通标签向左强行拖入固定区 (X = 10) -> 严格钳制在普通区首槽 (#2)，绝不混入固定区 (#0/#1)
        var start3 = tab3.TranslatePoint(new Point(50, 20), win)!.Value;
        win.MouseMove(start3);
        win.MouseDown(start3, MouseButton.Left);
        win.MouseMove(new Point(10, start3.Y), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        win.MouseUp(new Point(10, start3.Y), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, reorders.Count);
        Assert.Equal((tab3, 4, 2), reorders[1]);
        Assert.Same(pinA, strip.Items[0]);
        Assert.Same(pinB, strip.Items[1]);
        Assert.Same(tab3, strip.Items[2]);

        // 3. 拖拽途中按 Escape 取消 -> 不触发 TabReordered，顺序完全保持原样
        var startCancel = tab3.TranslatePoint(new Point(50, 20), win)!.Value;
        win.MouseMove(startCancel);
        win.MouseDown(startCancel, MouseButton.Left);
        win.MouseMove(new Point(startCancel.X + 160, startCancel.Y), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        win.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        win.MouseUp(new Point(startCancel.X + 160, startCancel.Y), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, reorders.Count);
        Assert.Same(tab3, strip.Items[2]);

        // 4. Alt + Right 键盘分区内调序；在固定区右边界按 Alt + Right 不可越界进入普通区
        pinA.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Right,
            KeyModifiers = KeyModifiers.Alt,
            Source = pinA,
        });
        Assert.Equal(3, reorders.Count);
        Assert.Equal((pinA, 0, 1), reorders[2]);
        Assert.Same(pinB, strip.Items[0]);
        Assert.Same(pinA, strip.Items[1]);

        pinA.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Right,
            KeyModifiers = KeyModifiers.Alt,
            Source = pinA,
        });
        Assert.Equal(3, reorders.Count);
        Assert.Same(pinA, strip.Items[1]);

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

    [AvaloniaFact]
    public void AdvancedTabStrip_BoundObservableCollectionMove_PreservesSelectedContainerAndItem()
    {
        var items = new System.Collections.ObjectModel.ObservableCollection<string> { "ViewTests", "LocalizationTests", "Csproj" };
        var strip = new AdvancedTabStrip
        {
            Variant = TabVariant.Editor,
            Width = 560,
            ItemsSource = items,
            SelectedItem = items[1],
        };
        strip.TabReordered += (_, e) => items.Move(e.OldIndex, e.NewIndex);

        var win = new Window { Content = strip, Width = 600, Height = 100 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var c0Before = Assert.IsType<AdvancedTabStripItem>(strip.ContainerFromIndex(0));
        var c1Before = Assert.IsType<AdvancedTabStripItem>(strip.ContainerFromIndex(1));
        var c2Before = Assert.IsType<AdvancedTabStripItem>(strip.ContainerFromIndex(2));
        var w1Before = c1Before.Bounds.Width;
        var x0Before = c0Before.Bounds.X;
        var x2Before = c2Before.Bounds.X;

        // Dragging slightly (+10px) without changing slot must keep width, borderless style, and neighbor X untouched
        var pStart = c1Before.TranslatePoint(new Point(40, 20), win)!.Value;
        win.MouseMove(pStart);
        win.MouseDown(pStart, MouseButton.Left);
        win.MouseMove(new Point(pStart.X + 10, pStart.Y), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(new Thickness(0), c1Before.BorderThickness);
        Assert.Equal(w1Before, c1Before.Bounds.Width, 1);
        Assert.Equal(x0Before, c0Before.Bounds.X, 1);
        Assert.Equal(x2Before, c2Before.Bounds.X, 1);

        // Continue dragging c1Before left past c0Before and drop
        win.MouseMove(new Point(10, pStart.Y), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        win.MouseUp(new Point(10, pStart.Y), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        var c0 = Assert.IsType<AdvancedTabStripItem>(strip.ContainerFromIndex(0));
        var c1 = Assert.IsType<AdvancedTabStripItem>(strip.ContainerFromIndex(1));
        var c2 = Assert.IsType<AdvancedTabStripItem>(strip.ContainerFromIndex(2));

        var panelOrder = strip.GetVisualDescendants().OfType<AdvancedTabStripPanel>().Single()
            .Children.OfType<AdvancedTabStripItem>().Select(x => $"{x.DataContext}:{x.IsSelected}@{x.Bounds.X:0}").ToArray();

        Assert.True(
            c0.IsSelected && Equals(c0.DataContext, "LocalizationTests") && c0.Bounds.X < c1.Bounds.X,
            $"Panel children: [{string.Join(", ", panelOrder)}]; SelectedItem={strip.SelectedItem}; SelectedIndex={strip.SelectedIndex}");

        win.Close();
    }
}
