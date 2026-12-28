using Avalonia.Controls;
using Avalonia.Layout;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class TreeViewPage : GalleryPageView
{
    public TreeViewPage()
        : base(
            "TreeView",
            "Collections & Navigation",
            "整行高亮层级树视图，支持展开折叠与自动层级缩进。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var tree = new TreeView
        {
            Width = 300,
            Height = 230,
            Items =
            {
                Node("Noqaro.Jewel", AllIconsKeys.Actions.ProjectDirectory, true,
                    Node("Palettes", AllIconsKeys.Actions.NewFolder, true,
                        Node("IntUiPalette.axaml", AllIconsKeys.Actions.AddFile)),
                    Node("Tokens", AllIconsKeys.Actions.NewFolder, true,
                        Node("GlobalColors.axaml", AllIconsKeys.Actions.AddFile),
                        Node("ComponentTokens.axaml", AllIconsKeys.Actions.AddFile)),
                    Node("Primitives", AllIconsKeys.Actions.NewFolder, true,
                        Node("JewelBorder.cs", AllIconsKeys.Actions.Generated))),
            },
        };

        var expandBtn = new Button { Content = "Expand", Classes = { "slim" } };
        var collapseBtn = new Button { Content = "Collapse", Classes = { "slim" } };
        expandBtn.Click += (_, _) => SetExpanded(tree.Items, true);
        collapseBtn.Click += (_, _) => SetExpanded(tree.Items, false);

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("目录树", tree, GallerySectionHelper.WrapRow(expandBtn, collapseBtn)));
    }

    private static TreeViewItem Node(string name, IconKey icon, bool expanded = false, params TreeViewItem[] children)
    {
        var item = new TreeViewItem
        {
            IsExpanded = expanded,
            Header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new Icon { Key = icon, IconSize = 16, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        foreach (var child in children)
        {
            item.Items.Add(child);
        }

        return item;
    }

    private static void SetExpanded(ItemCollection items, bool expanded)
    {
        foreach (var obj in items)
        {
            if (obj is TreeViewItem tvi)
            {
                tvi.IsExpanded = expanded;
                SetExpanded(tvi.Items, expanded);
            }
        }
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <TreeView ItemsSource="{Binding Nodes}" jewel:SpeedSearch.IsEnabled="True">
            <TreeView.ItemTemplate>
                <TreeDataTemplate ItemsSource="{Binding Children}">
                    <TextBlock Text="{Binding Name}" />
                </TreeDataTemplate>
            </TreeView.ItemTemplate>
        </TreeView>
        ```
        """;
}
