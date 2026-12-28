using Avalonia.Controls;

using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class SplitButtonPage : GalleryPageView
{
    public SplitButtonPage()
        : base(
            "SplitButton",
            "Buttons & Links",
            "左侧执行主命令、右侧展开次级菜单或浮层的分离按钮。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var status = new TextBlock { Text = "就绪", Classes = { "medium", "info" } };

        MenuFlyout CreateMenu()
        {
            var menu = new MenuFlyout();
            foreach (var name in new[] { "Run Without Debugging", "Profile Memory", "Clean Solution" })
            {
                var mi = new MenuItem { Header = name };
                mi.Click += (_, _) => status.Text = name;
                menu.Items.Add(mi);
            }

            return menu;
        }

        var outlined = new SplitButton { Content = "Build", Flyout = CreateMenu() };
        outlined.Click += (_, _) => status.Text = "Build";

        var primary = new SplitButton { Content = "Run", Classes = { "default" }, Flyout = CreateMenu() };
        primary.Click += (_, _) => status.Text = "Run";

        var customPopup = new SplitButton
        {
            Content = "Popup Flyout",
            Flyout = new Flyout
            {
                Content = new StackPanel
                {
                    Spacing = 8,
                    Width = 200,
                    Children =
                    {
                        new TextBlock { Text = "Run Options", Classes = { "h4" } },
                        new CheckBox { Content = "Hot Reload", IsChecked = true },
                        new CheckBox { Content = "Collect GC Trace" },
                    },
                },
            },
        };

        var toggleSplit = new ToggleSplitButton { Content = "Watch", IsChecked = true, Flyout = CreateMenu() };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("SplitButton", GallerySectionHelper.WrapRow(
                outlined,
                primary,
                customPopup,
                new SplitButton { Content = "Disabled", IsEnabled = false }), status),
            GallerySectionHelper.Section("ToggleSplitButton", GallerySectionHelper.WrapRow(
                toggleSplit,
                new ToggleSplitButton { Content = "Unchecked", Flyout = CreateMenu() })));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <SplitButton Classes="default" Content="Run" Command="{Binding RunCommand}">
            <SplitButton.Flyout>
                <MenuFlyout>
                    <MenuItem Header="Debug" />
                    <MenuItem Header="Profile" />
                </MenuFlyout>
            </SplitButton.Flyout>
        </SplitButton>

        <ToggleSplitButton Content="Auto-Sync" IsChecked="{Binding AutoSync}" />
        ```
        """;
}
