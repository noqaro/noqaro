using Avalonia.Controls;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class CheckBoxPage : GalleryPageView
{
    public CheckBoxPage()
        : base(
            "CheckBox",
            "Inputs & Selection",
            "支持未选、选中、三态不确定态与校验轮廓。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var warn = new CheckBox { Content = "Warning", IsChecked = true };
        OutlineAssist.SetOutline(warn, OutlineKind.Warning);

        var err = new CheckBox { Content = "Error" };
        OutlineAssist.SetOutline(err, OutlineKind.Error);

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("状态", GallerySectionHelper.WrapRow(
                new CheckBox { Content = "Unchecked" },
                new CheckBox { Content = "Checked", IsChecked = true },
                new CheckBox { Content = "Indeterminate", IsThreeState = true, IsChecked = null },
                warn,
                err)),
            GallerySectionHelper.Section("禁用", GallerySectionHelper.WrapRow(
                new CheckBox { Content = "Off", IsEnabled = false },
                new CheckBox { Content = "On", IsChecked = true, IsEnabled = false })));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <CheckBox Content="Deterministic build" IsChecked="{Binding IsDeterministic}" />
        <CheckBox Content="Select all" IsThreeState="True" IsChecked="{Binding AllSelected}" />
        ```
        """;
}
