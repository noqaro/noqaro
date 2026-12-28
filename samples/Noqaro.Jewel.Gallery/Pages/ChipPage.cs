using Avalonia.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class ChipPage : GalleryPageView
{
    public ChipPage()
        : base(
            "Chip",
            "Inputs & Selection",
            "动作胶囊 Chip、多选过滤 ToggleChip 与互斥单选 RadioChip。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var tagsWrap = GallerySectionHelper.WrapRow();
        void ResetTags()
        {
            tagsWrap.Children.Clear();
            foreach (var tag in new[] { "Avalonia 12", "Net11", "Lookless" })
            {
                var chip = new Chip { Content = tag, IsDeletable = true };
                chip.Deleted += (_, _) => tagsWrap.Children.Remove(chip);
                tagsWrap.Children.Add(chip);
            }
        }

        ResetTags();
        var resetBtn = new Button { Content = "Reset", Classes = { "slim" } };
        resetBtn.Click += (_, _) => ResetTags();

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("动作与可删除标签 (Chip)", GallerySectionHelper.WrapRow(
                new Chip { Content = "Format", LeadingIcon = AllIconsKeys.Actions.ReformatCode },
                tagsWrap), resetBtn),
            GallerySectionHelper.Section("多选筛选 (ToggleChip)", GallerySectionHelper.WrapRow(
                new ToggleChip { Content = "Errors", LeadingIcon = AllIconsKeys.Status.Error, IsChecked = true },
                new ToggleChip { Content = "Warnings", LeadingIcon = AllIconsKeys.Status.Warning, IsChecked = true },
                new ToggleChip { Content = "Info", LeadingIcon = AllIconsKeys.Status.Info },
                new ToggleChip { Content = "Disabled", IsEnabled = false })),
            GallerySectionHelper.Section("单选互斥 (RadioChip)", GallerySectionHelper.WrapRow(
                new RadioChip { Content = "All", GroupName = "scope", IsChecked = true },
                new RadioChip { Content = "Open Files", GroupName = "scope" },
                new RadioChip { Content = "Modified", GroupName = "scope" })));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <jewel:Chip Content="tag:ui" IsDeletable="True" Deleted="OnDeleted" />

        <jewel:ToggleChip Content="Errors"
                          LeadingIcon="{x:Static jewel:AllIconsKeys+Status.Error}"
                          IsChecked="{Binding ShowErrors}" />

        <jewel:RadioChip GroupName="sort" Content="Name" IsChecked="True" />
        ```
        """;
}
