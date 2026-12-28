using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;
using Noqaro.Jewel.Primitives;
using Xunit;

namespace Noqaro.Jewel.Tests;

public sealed class IconAndAssistTests
{
    [AvaloniaFact]
    public void IconKey_Resolves_20x20_And_Selected_Variants()
    {
        var dark20 = new IconKey("expui/stub.svg").ResolveUri(isDark: true, sizeHint: 20);
        Assert.EndsWith("stub@20x20_dark.svg", dark20.AbsolutePath);

        var selected = AllIconsKeys.General.Pin.ResolveUri(isDark: false, sizeHint: 16, isSelected: true);
        Assert.EndsWith("pinSelected.svg", selected.AbsolutePath);
    }

    [AvaloniaFact]
    public void Icon_Renders_InlineSvg_LightAndDarkVariants_WithZeroGeometryDependency()
    {
        var key = IconKey.FromSvg(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\"><circle cx=\"8\" cy=\"8\" r=\"6\" fill=\"#6C707E\"/></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\"><rect x=\"2\" y=\"2\" width=\"12\" height=\"12\" fill=\"#CED0D6\"/></svg>");

        Assert.True(key.IsInlineSvg);
        Assert.True(key.HasDarkVariant);

        var icon = new Icon
        {
            Key = key,
            IconSize = 18,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top
        };
        var win = new Window
        {
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light,
            Content = icon,
            Width = 80,
            Height = 80
        };
        win.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new Avalonia.Size(18, 18), icon.Bounds.Size);

        using (var lightTarget = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(18, 18)))
        {
            lightTarget.Render(icon);
        }

        win.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Dispatcher.UIThread.RunJobs();
        using (var darkTarget = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(18, 18)))
        {
            darkTarget.Render(icon);
        }

        win.Close();
    }

    [AvaloniaFact]
    public void Checked_IconAction_ToggleButton_Propagates_StrokeBrush_To_Child_Icon()
    {
        var icon = new Icon { Key = AllIconsKeys.General.Settings, IconSize = 16 };
        var toggleBtn = new ToggleButton
        {
            Classes = { "icon-action" },
            IsChecked = true,
            Content = icon,
        };

        var win = new Window { Content = toggleBtn, Width = 120, Height = 80 };
        win.Show();
        WindowActivationScope.SetIsWindowActive(win, true);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(Icon.GetStrokeBrush(icon));

        toggleBtn.IsChecked = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Null(Icon.GetStrokeBrush(icon));

        win.Close();
    }

    [AvaloniaFact]
    public void OutlineAssist_Toggles_Warning_And_Error_PseudoClasses()
    {
        var box = new TextBox();
        OutlineAssist.SetOutline(box, OutlineKind.Warning);
        Assert.Contains(":outline-warning", box.Classes);
        Assert.DoesNotContain(":outline-error", box.Classes);

        OutlineAssist.SetOutline(box, OutlineKind.Error);
        Assert.DoesNotContain(":outline-warning", box.Classes);
        Assert.Contains(":outline-error", box.Classes);

        OutlineAssist.SetOutline(box, OutlineKind.None);
        Assert.DoesNotContain(":outline-warning", box.Classes);
        Assert.DoesNotContain(":outline-error", box.Classes);
    }

    [AvaloniaFact]
    public void TextBox_Search_And_ClearButton_Preserve_User_InnerLeft_And_InnerRight_Slots()
    {
        var leftPrefix = new TextBlock { Text = "$" };
        var rightSuffix = new TextBlock { Text = "USD" };
        var historyFlyout = new MenuFlyout();

        var tb = new TextBox
        {
            Classes = { "search", "clearButton" },
            Text = "42.00",
            InnerLeftContent = leftPrefix,
            InnerRightContent = rightSuffix,
        };
        SearchBoxAssist.SetHistoryFlyout(tb, historyFlyout);

        var win = new Window { Content = tb, Width = 280, Height = 80 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Same(leftPrefix, tb.InnerLeftContent);
        Assert.Same(rightSuffix, tb.InnerRightContent);
        Assert.Same(historyFlyout, SearchBoxAssist.GetHistoryFlyout(tb));

        win.Close();
    }

    [AvaloniaFact]
    public void SpeedSearch_FilterMode_Filters_Containers_Without_Overwriting_ItemsSource()
    {
        var source = new ObservableCollection<string> { "Alpha", "Beta", "Gamma", "Delta" };
        var list = new ListBox
        {
            ItemsSource = source,
            SelectedIndex = 0,
            Width = 220,
            Height = 200,
        };
        SpeedSearch.SetIsEnabled(list, true);
        SpeedSearch.SetFilterMode(list, true);

        var win = new Window { Content = list, Width = 240, Height = 220 };
        win.Show();
        list.Focus();
        Dispatcher.UIThread.RunJobs();

        list.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "gam" });
        Dispatcher.UIThread.RunJobs();

        Assert.Same(source, list.ItemsSource);
        Assert.Equal(2, list.SelectedIndex);

        var alphaContainer = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        var gammaContainer = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(2));
        Assert.False(alphaContainer.IsVisible);
        Assert.True(gammaContainer.IsVisible);

        list.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();
        Assert.True(alphaContainer.IsVisible);

        win.Close();
    }

    [AvaloniaFact]
    public void SpeedSearchHighlightText_Highlights_Contiguous_And_Subsequence_Matches()
    {
        var highlight = new SpeedSearchHighlightText
        {
            SourceText = "CommandPaletteViewModel.cs",
            HighlightQuery = "Palette",
        };
        var win = new Window { Content = highlight, Width = 320, Height = 60 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var contiguousRuns = highlight.Inlines!.OfType<Avalonia.Controls.Documents.Run>().ToArray();
        Assert.Contains(contiguousRuns, r => r.Text == "Palette" && r.Background is not null);

        highlight.HighlightQuery = "cpvm";
        Dispatcher.UIThread.RunJobs();

        var fuzzyRuns = highlight.Inlines!.OfType<Avalonia.Controls.Documents.Run>().ToArray();
        var highlightedChars = string.Concat(fuzzyRuns.Where(r => r.Background is not null).Select(r => r.Text));
        Assert.Equal("CPVM", highlightedChars);

        highlight.HighlightQuery = "zzzz";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("CommandPaletteViewModel.cs", highlight.Text);

        win.Close();
    }
}
