using Avalonia.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class ToggleSwitchPage : GalleryPageView
{
    public ToggleSwitchPage()
        : base(
            "ToggleSwitch",
            "Inputs & Selection",
            "胶囊拨动开关，支持自定义右侧状态文本。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground() =>
        GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("交互态", GallerySectionHelper.WrapRow(
                new ToggleSwitch { Content = "Hot Reload", OffContent = "Off", OnContent = "On", IsChecked = true },
                new ToggleSwitch { Content = "Code Lens", OffContent = "Off", OnContent = "On" },
                new ToggleSwitch { OffContent = null, OnContent = null, IsChecked = true })),
            GallerySectionHelper.Section("禁用", GallerySectionHelper.WrapRow(
                new ToggleSwitch { Content = "On", IsChecked = true, IsEnabled = false },
                new ToggleSwitch { Content = "Off", IsEnabled = false })));

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <ToggleSwitch Content="Auto Save" OnContent="On" OffContent="Off" IsChecked="{Binding AutoSave}" />

        <!-- 纯开关（隐藏状态文字） -->
        <ToggleSwitch OnContent="{x:Null}" OffContent="{x:Null}" IsChecked="{Binding Enabled}" />
        ```
        """;
}
