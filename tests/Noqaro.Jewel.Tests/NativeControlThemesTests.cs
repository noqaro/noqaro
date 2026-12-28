using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Icons;
using Xunit;

namespace Noqaro.Jewel.Tests;

public sealed class NativeControlThemesTests
{
    [AvaloniaFact]
    public void All_Native_Controls_Apply_Jewel_ControlThemes_Cleanly()
    {
        var btnDefault = new Button { Content = "Primary", Classes = { "default" } };
        ButtonAssist.SetIcon(btnDefault, AllIconsKeys.Actions.AddFile);

        var warnCheck = new CheckBox { Content = "Warn" };
        OutlineAssist.SetOutline(warnCheck, OutlineKind.Warning);

        var errRadio = new RadioButton { Content = "Err" };
        OutlineAssist.SetOutline(errRadio, OutlineKind.Error);

        var stack = new StackPanel
        {
            Children =
            {
                btnDefault,
                new Button { Content = "Slim", Classes = { "slim" } },
                new RepeatButton { Content = "Repeat" },
                new ToggleButton { Content = "Toggle", IsChecked = true },
                new DropDownButton { Content = "Dropdown" },
                new SplitButton { Content = "Split", Classes = { "default" } },
                new ToggleSplitButton { Content = "ToggleSplit", IsChecked = true },
                new HyperlinkButton { Content = "External", Classes = { "external" } },
                new ToggleSwitch { IsChecked = true },
                warnCheck,
                errRadio,
                new Slider { Minimum = 0, Maximum = 100, Value = 50, TickFrequency = 10, TickPlacement = TickPlacement.BottomRight },
                new TextBox { Classes = { "search", "clearButton" }, Text = "query" },
                new ComboBox { ItemsSource = new[] { "One", "Two" }, SelectedIndex = 0 },
                new ComboBox { ItemsSource = new[] { "One", "Two" }, SelectedIndex = 1, IsEditable = true },
                new ProgressBar { IsIndeterminate = true },
                new Expander { Header = "More", IsExpanded = true, Content = new TextBlock { Text = "Body" } },
            },
        };

        var win = new Window { Content = stack, Width = 600, Height = 760 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(btnDefault.Bounds.Width > 0);
        win.Close();
    }

    [AvaloniaFact]
    public void Indeterminate_ProgressBar_Resolves_Gradient_And_Tracks_VisualTree_Lifecycle()
    {
        var horizontal = new ProgressBar { IsIndeterminate = true, Width = 320 };
        var win = new Window
        {
            RequestedThemeVariant = ThemeVariant.Dark,
            Content = horizontal,
            Width = 400,
            Height = 120,
        };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var indicator = horizontal.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(b => b.Name == "IndeterminateProgressBarIndicator");
        Assert.NotNull(indicator);

        var brush = Assert.IsAssignableFrom<ILinearGradientBrush>(indicator.Background);
        Assert.Equal(GradientSpreadMethod.Reflect, brush.SpreadMethod);
        Assert.All(brush.GradientStops, stop => Assert.Equal(255, stop.Color.A));

        Assert.Contains(":in-visual-tree", indicator.Classes);
        win.Content = null;
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(":in-visual-tree", indicator.Classes);

        win.Content = horizontal;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(":in-visual-tree", indicator.Classes);

        win.Close();
    }

    [AvaloniaFact]
    public void Popups_In_ComboBox_And_Menu_Align_Visual_Border_Without_Double_Shadow_Margin_Shift()
    {
        var combo = new ComboBox
        {
            Width = 220,
            ItemsSource = new[] { "Follow System", "English (United States)" },
            SelectedIndex = 0,
        };

        var subChild = new MenuItem { Header = "Workspace 1" };
        var subParent = new MenuItem { Header = "Open Recent", ItemsSource = new[] { subChild } };
        var topFile = new MenuItem
        {
            Header = "_File",
            ItemsSource = new object[]
            {
                new MenuItem { Header = "_Open Folder..." },
                subParent,
            },
        };
        var menu = new Menu { ItemsSource = new[] { topFile } };

        var root = new StackPanel
        {
            Margin = new Thickness(80, 60, 0, 0),
            Spacing = 24,
            Children = { menu, combo },
        };

        var win = new Window
        {
            Content = root,
            Width = 800,
            Height = 600,
        };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        // 1. ComboBox dropdown alignment & width
        combo.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();

        var comboPopup = combo.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
        var comboCard = Assert.IsType<Border>(comboPopup.Child);
        Assert.NotNull(TopLevel.GetTopLevel(comboCard));
        Assert.True(comboCard.Bounds.Width >= combo.Bounds.Width - 0.5, $"Expected card width >= {combo.Bounds.Width}, got {comboCard.Bounds.Width}");

        var comboTargetOrigin = combo.PointToScreen(new Point(0, combo.Bounds.Height));
        var comboCardOrigin = comboCard.PointToScreen(default);
        Assert.InRange(comboCardOrigin.X - comboTargetOrigin.X, -1, 1);
        Assert.InRange(comboCardOrigin.Y - comboTargetOrigin.Y, 1, 4);
        combo.IsDropDownOpen = false;
        Dispatcher.UIThread.RunJobs();

        // 2. Top-level Menu dropdown & cascading submenu alignment
        topFile.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();

        var topPopup = topFile.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
        var topCard = Assert.IsType<Border>(topPopup.Child);
        var topTargetOrigin = topFile.PointToScreen(new Point(0, topFile.Bounds.Height));
        var topCardOrigin = topCard.PointToScreen(default);
        Assert.InRange(topCardOrigin.X - topTargetOrigin.X, -1, 1);
        Assert.InRange(topCardOrigin.Y - topTargetOrigin.Y, 1, 4);

        subParent.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();

        var subPopup = subParent.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
        var subCard = Assert.IsType<Border>(subPopup.Child);
        var subParentTopRight = subParent.PointToScreen(new Point(subParent.Bounds.Width, 0));
        var subCardOrigin = subCard.PointToScreen(default);
        var firstSubItemOrigin = subChild.PointToScreen(default);
        Assert.InRange(subCardOrigin.X - subParentTopRight.X, 2, 6);
        Assert.InRange(firstSubItemOrigin.Y - subParentTopRight.Y, -1, 1);

        win.Close();
    }

    [AvaloniaFact]
    public void TabStrip_Overflow_ShowsTopScrollBar_FadesEdges_AndScrollsWithWheel()
    {
        var strip = new TabStrip
        {
            Width = 180,
            ItemsSource = new[] { "Workspace Tab 1", "Workspace Tab 2", "Workspace Tab 3", "Workspace Tab 4" },
            SelectedIndex = 0
        };

        var win = new Window { Content = strip, Width = 220, Height = 100 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var scroller = strip.GetVisualDescendants().OfType<Controls.TabScrollViewer>().Single();
        var scrollBar = scroller.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Name == "PART_HorizontalScrollBar");
        var presenter = scroller.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>().Single();

        Assert.True(scroller.Extent.Width > scroller.Viewport.Width);
        Assert.True(scrollBar.IsVisible);
        Assert.Equal(Avalonia.Layout.VerticalAlignment.Top, scrollBar.VerticalAlignment);
        Assert.NotNull(presenter.OpacityMask);

        // Selecting the last tab brings it into view and activates left-edge fade
        strip.SelectedIndex = 3;
        Dispatcher.UIThread.RunJobs();
        Assert.True(scroller.Offset.X > 0);

        // Vertical wheel scrolls horizontally
        var beforeWheel = scroller.Offset.X;
        scroller.RaiseEvent(new Avalonia.Input.PointerWheelEventArgs(
            scroller,
            new Avalonia.Input.Pointer(1, Avalonia.Input.PointerType.Mouse, true),
            win,
            new Point(40, 16),
            0,
            new Avalonia.Input.PointerPointProperties(),
            Avalonia.Input.KeyModifiers.None,
            new Vector(0, 1)));
        Dispatcher.UIThread.RunJobs();
        Assert.True(scroller.Offset.X < beforeWheel);

        win.Close();
    }

    private sealed class DerivedSettingsPage : UserControl;

    [AvaloniaFact]
    public void DerivedUserControl_DisablesClipToBounds_WhileRespectingExplicitLocalTrue()
    {
        var defaultPage = new DerivedSettingsPage();
        var explicitClippedPage = new DerivedSettingsPage { ClipToBounds = true };

        var win = new Window
        {
            Content = new StackPanel { Children = { defaultPage, explicitClippedPage } },
            Width = 300,
            Height = 200
        };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.False(defaultPage.ClipToBounds);
        Assert.True(explicitClippedPage.ClipToBounds);

        win.Close();
    }

    [AvaloniaFact]
    public void JewelBorder_ProjectsOutsetFocusAndValidationRingsToBodyAdornerLayer_AndTracksVisibility()
    {
        var primaryBtn = new Button { Content = "+ 添加", Classes = { "default" } };
        var errorBox = new TextBox { Text = "bad" };
        OutlineAssist.SetOutline(errorBox, OutlineKind.Error);
        var iconBtn = new Button { Classes = { "icon" } };

        var pageSection = new StackPanel
        {
            Spacing = 8,
            Children = { primaryBtn, errorBox, iconBtn }
        };
        var page = new DerivedSettingsPage { Content = pageSection };
        var footerBtn = new Button { Content = "Close" };

        var win = new Controls.DecoratedWindow
        {
            Width = 480,
            Height = 320,
            Padding = new Thickness(20, 16),
            Content = page,
            FooterContent = footerBtn
        };
        win.Show();
        primaryBtn.Focus();
        Dispatcher.UIThread.RunJobs();

        Assert.False(page.ClipToBounds);

        var primaryBorder = primaryBtn.GetVisualDescendants().OfType<Primitives.JewelBorder>().Single();
        var errorBorder = errorBox.GetVisualDescendants().OfType<Primitives.JewelBorder>().Single();
        var iconBorder = iconBtn.GetVisualDescendants().OfType<Primitives.JewelBorder>().Single();

        // Both focused primary button and validation-error TextBox project simultaneous adorners onto AdornerLayer
        var primaryAdorner = AdornerLayer.GetAdorner(primaryBorder);
        var errorAdorner = AdornerLayer.GetAdorner(errorBorder);
        Assert.NotNull(primaryAdorner);
        Assert.NotNull(errorAdorner);
        Assert.NotNull(primaryAdorner.GetVisualParent());
        Assert.Same(primaryAdorner.GetVisualParent(), errorAdorner.GetVisualParent());

        // Inset outline control (Button.icon has OutlineExpand = -1, thickness = 2 -> 0 outset bleed) uses zero adorner
        iconBtn.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(AdornerLayer.GetAdorner(iconBorder));
        Assert.Null(AdornerLayer.GetAdorner(primaryBorder));
        Assert.NotNull(AdornerLayer.GetAdorner(errorBorder));

        // Body adorner layer is isolated from root window VisualLayerManager, while OverlayLayer still resolves at TopLevel
        var bodyAdornerLayer = Assert.IsType<AdornerLayer>(errorAdorner.GetVisualParent());
        footerBtn.Focus();
        Dispatcher.UIThread.RunJobs();
        var footerBorder = footerBtn.GetVisualDescendants().OfType<Primitives.JewelBorder>().Single();
        var footerAdorner = AdornerLayer.GetAdorner(footerBorder);
        Assert.NotNull(footerAdorner);
        Assert.NotSame(bodyAdornerLayer, footerAdorner.GetVisualParent());
        Assert.NotNull(OverlayLayer.GetOverlayLayer(errorBox));

        // Hiding an ancestor section immediately hides the persistent validation adorner (no ghost rings across tabs)
        pageSection.IsVisible = false;
        Dispatcher.UIThread.RunJobs();
        Assert.False(errorAdorner.IsVisible);

        pageSection.IsVisible = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(errorAdorner.IsVisible);

        win.Close();
    }

    [AvaloniaFact]
    public void SegmentedControl_SwitchingSelection_DoesNotShrinkWidth_AndProjectsFocusAdorner()
    {
        var segmented = new Controls.SegmentedControl
        {
            Items =
            {
                new Controls.SegmentedControlItem { Content = "全局默认" },
                new Controls.SegmentedControlItem { Content = "当前工作区" }
            },
            SelectedIndex = 0
        };

        var win = new Window { Content = segmented, Width = 320, Height = 120 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var initialWidth = segmented.Bounds.Width;
        Assert.True(initialWidth > 0);

        segmented.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(initialWidth, segmented.Bounds.Width, precision: 3);

        segmented.Focus();
        Dispatcher.UIThread.RunJobs();
        var focusBorder = segmented.GetVisualDescendants().OfType<Primitives.JewelBorder>()
            .Single(b => b.Name == "PART_FocusBorder");
        Assert.NotNull(AdornerLayer.GetAdorner(focusBorder));

        win.Close();
    }

    [AvaloniaFact]
    public void ToggleChip_RadioChip_RadioCard_TabItems_AndBadge_MaintainExactBoundsAcrossStates()
    {
        var toggleChipCustom = new Controls.ToggleChip
        {
            Content = "显示已禁用",
            MinHeight = 24,
            Padding = new Thickness(10, 2)
        };
        var toggleChipDefault = new Controls.ToggleChip { Content = "Default Chip" };
        var radioChipCustom = new Controls.RadioChip
        {
            Content = "全部 41",
            MinHeight = 24,
            Padding = new Thickness(10, 2)
        };
        var cardA = new RadioButton { Classes = { "card" }, Content = "填充", MinWidth = 58, Height = 50, Padding = new Thickness(6, 4), IsChecked = true };
        var cardB = new RadioButton { Classes = { "card" }, Content = "适应", MinWidth = 58, Height = 50, Padding = new Thickness(6, 4) };
        var badge = new Controls.Badge { Text = "41" };
        var tabItem = new Controls.ClosableTabItem { Header = "Document.txt" };

        var stack = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 6,
            Children = { toggleChipCustom, toggleChipDefault, radioChipCustom, cardA, cardB, badge, tabItem }
        };

        var win = new Window { Content = stack, Width = 800, Height = 120 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var customChipSizeBefore = toggleChipCustom.Bounds.Size;
        var defaultChipSizeBefore = toggleChipDefault.Bounds.Size;
        var radioChipSizeBefore = radioChipCustom.Bounds.Size;
        var cardASizeBefore = cardA.Bounds.Size;
        var cardBSizeBefore = cardB.Bounds.Size;
        var tabSizeBefore = tabItem.Bounds.Size;

        toggleChipCustom.IsChecked = true;
        toggleChipDefault.IsChecked = true;
        radioChipCustom.IsChecked = true;
        cardB.IsChecked = true;
        tabItem.Focus(Avalonia.Input.NavigationMethod.Tab);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(customChipSizeBefore.Width, toggleChipCustom.Bounds.Width, precision: 3);
        Assert.Equal(customChipSizeBefore.Height, toggleChipCustom.Bounds.Height, precision: 3);
        Assert.Equal(defaultChipSizeBefore.Width, toggleChipDefault.Bounds.Width, precision: 3);
        Assert.Equal(defaultChipSizeBefore.Height, toggleChipDefault.Bounds.Height, precision: 3);
        Assert.Equal(radioChipSizeBefore.Width, radioChipCustom.Bounds.Width, precision: 3);
        Assert.Equal(radioChipSizeBefore.Height, radioChipCustom.Bounds.Height, precision: 3);
        Assert.Equal(cardASizeBefore, cardA.Bounds.Size);
        Assert.Equal(cardBSizeBefore, cardB.Bounds.Size);
        Assert.False(cardA.IsChecked == true);
        Assert.Equal(tabSizeBefore.Width, tabItem.Bounds.Width, precision: 3);
        Assert.Equal(tabSizeBefore.Height, tabItem.Bounds.Height, precision: 3);

        var badgeText = badge.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Text");
        Assert.NotNull(badgeText.FontFeatures);
        Assert.NotEmpty(badgeText.FontFeatures);

        win.Close();
    }
}
