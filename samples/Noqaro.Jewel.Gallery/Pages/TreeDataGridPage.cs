using Avalonia.Controls;
using Avalonia.Data;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class TreeDataGridPage : GalleryPageView
{
    private sealed record SampleRow(string Name, string Kind, string Status);

    public TreeDataGridPage()
        : base(
            "TreeDataGrid",
            "Collections & Navigation",
            "内置于 Noqaro.Jewel 的 IntUI 树表控件，支持 24px 紧凑行高、失焦/聚焦双态选中、SpeedSearch 与 EmptyContent。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var rows = new[]
        {
            new SampleRow("Noqaro.Jewel", "Library", "Active"),
            new SampleRow("Noqaro.Shell", "Application", "Active"),
            new SampleRow("Noqaro.Extensibility", "Contract", "Stable"),
        };

        var grid = new TreeDataGrid
        {
            ItemsSource = rows,
            Columns =
            {
                new TreeDataGridTextColumn { Header = "Name", Binding = new Binding(nameof(SampleRow.Name)) },
                new TreeDataGridTextColumn { Header = "Kind", Binding = new Binding(nameof(SampleRow.Kind)) },
                new TreeDataGridTextColumn { Header = "Status", Binding = new Binding(nameof(SampleRow.Status)) },
            },
            Height = 160,
            EmptyContent = new EmptyState { Text = "No rows" },
        };
        SpeedSearch.SetIsEnabled(grid, true);
        SpeedSearch.SetItemTextSelector(grid, item => item is SampleRow r ? r.Name : string.Empty);

        var decorator = new TableToolbarDecorator
        {
            Content = grid,
            RightHeaderContent = new TextBlock { Text = "Type to SpeedSearch", Classes = { "small", "info" } },
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("TreeDataGrid + TableToolbarDecorator", decorator));
    }

    private const string DocsMarkdown = """
        ```xaml
        <jewel:TreeDataGrid Source="{Binding Source}" jewel:SpeedSearch.IsEnabled="True">
            <jewel:TreeDataGrid.EmptyContent>
                <jewel:EmptyState Text="No items" />
            </jewel:TreeDataGrid.EmptyContent>
        </jewel:TreeDataGrid>
        ```
        """;
}
