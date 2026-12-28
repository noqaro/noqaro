using Avalonia.Controls;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class DropDownButtonPage : GalleryPageView
{
    public DropDownButtonPage()
        : base(
            "DropDownButton",
            "Buttons & Links",
            "点击直接展开关联 Flyout 菜单的下拉按钮。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var current = new TextBlock { Text = "Debug | Any CPU", Classes = { "medium", "info" } };

        MenuFlyout CreateFlyout()
        {
            var flyout = new MenuFlyout();
            foreach (var cfg in new[] { "Debug | Any CPU", "Release | Any CPU", "Release | x64" })
            {
                var item = new MenuItem { Header = cfg };
                item.Click += (_, _) => current.Text = cfg;
                flyout.Items.Add(item);
            }

            return flyout;
        }

        var standard = new DropDownButton { Content = "Configuration", Flyout = CreateFlyout() };
        ButtonAssist.SetIcon(standard, AllIconsKeys.General.Inspections.InspectionsOK);

        var slim = new DropDownButton { Content = "Slim", Classes = { "slim" }, Flyout = CreateFlyout() };
        var action = new DropDownButton { Content = "Action", Classes = { "action" }, Flyout = CreateFlyout() };
        var disabled = new DropDownButton { Content = "Disabled", IsEnabled = false };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("常用变体", GallerySectionHelper.WrapRow(standard, slim, action, disabled), current));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <DropDownButton Content="Target">
            <DropDownButton.Flyout>
                <MenuFlyout>
                    <MenuItem Header="Debug" />
                    <MenuItem Header="Release" />
                </MenuFlyout>
            </DropDownButton.Flyout>
        </DropDownButton>

        <!-- 顶栏/工具栏无框下拉 -->
        <DropDownButton Classes="action" Content="Workspace" />
        ```
        """;
}
