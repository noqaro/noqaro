using Avalonia.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class ExpanderGroupHeaderPage : GalleryPageView
{
    public ExpanderGroupHeaderPage()
        : base(
            "Expander & GroupHeader",
            "Layout & Window",
            "可折叠分组面板 Expander 与带右侧插槽的分割标题 GroupHeader。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground() =>
        GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("GroupHeader", new GroupHeader
            {
                Text = "Compiler",
                RightContent = new HyperlinkButton { Content = "Reset" },
            }),
            GallerySectionHelper.Section("Expander", new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new Expander
                    {
                        Header = "Diagnostics",
                        IsExpanded = true,
                        Content = new StackPanel
                        {
                            Spacing = 6,
                            Children =
                            {
                                new CheckBox { Content = "Binary log (.binlog)", IsChecked = true },
                                new CheckBox { Content = "Deterministic build", IsChecked = true },
                            },
                        },
                    },
                    new Expander
                    {
                        Header = "Preview Features",
                        Content = new TextBlock { Text = "Union types & closed hierarchies.", Classes = { "info" } },
                    },
                },
            }));

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <jewel:GroupHeader Text="Code Style">
            <jewel:GroupHeader.RightContent>
                <jewel:Badge Text="Modified" />
            </jewel:GroupHeader.RightContent>
        </jewel:GroupHeader>

        <Expander Header="Advanced" IsExpanded="True">
            <CheckBox Content="Parallel restore" />
        </Expander>
        ```
        """;
}
