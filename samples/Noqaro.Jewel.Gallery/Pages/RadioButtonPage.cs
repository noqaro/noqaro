using Avalonia.Controls;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class RadioButtonPage : GalleryPageView
{
    public RadioButtonPage()
        : base(
            "RadioButton",
            "Inputs & Selection",
            "通过 GroupName 互斥的单选按钮。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var warn = new RadioButton { Content = "Full Windows PDB", GroupName = "pdb" };
        OutlineAssist.SetOutline(warn, OutlineKind.Warning);

        var group = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new RadioButton { Content = "Portable PDB", GroupName = "pdb", IsChecked = true },
                new RadioButton { Content = "Embedded PDB", GroupName = "pdb" },
                warn,
            },
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("单选组", GallerySectionHelper.SurfaceCard(group)),
            GallerySectionHelper.Section("禁用", GallerySectionHelper.WrapRow(
                new RadioButton { Content = "Selected", GroupName = "dis", IsChecked = true, IsEnabled = false },
                new RadioButton { Content = "Unselected", GroupName = "dis", IsEnabled = false })));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <RadioButton GroupName="gc" Content="Workstation GC" IsChecked="True" />
        <RadioButton GroupName="gc" Content="Server GC" />
        ```
        """;
}
