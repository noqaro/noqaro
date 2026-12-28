using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls;
using Xunit;

namespace Noqaro.Jewel.Tests;

public sealed class TreeDataGridCoreTests
{
    private sealed class TreeNode(string name, int weight, params TreeNode[] children)
    {
        public string Name { get; } = name;
        public int Weight { get; } = weight;
        public ObservableCollection<TreeNode> Children { get; } = new(children);
    }

    [AvaloniaFact]
    public void HierarchicalSource_ExpandCollapseAndExpandAll_UpdatesRowCountAccurately()
    {
        var roots = new ObservableCollection<TreeNode>
        {
            new("RootA", 1,
                new TreeNode("ChildA1", 10),
                new TreeNode("ChildA2", 20, new TreeNode("LeafA2a", 100))),
            new("RootB", 2,
                new TreeNode("ChildB1", 30))
        };

        var source = new HierarchicalTreeDataGridSource<TreeNode>(roots)
        {
            Columns =
            {
                new TreeDataGridHierarchicalExpanderColumn
                {
                    Header = "Name",
                    ChildrenBinding = new Binding(nameof(TreeNode.Children)),
                    Inner = new TreeDataGridTextColumn { Binding = new Binding(nameof(TreeNode.Name)) }
                },
                new TreeDataGridTextColumn { Header = "Weight", Binding = new Binding(nameof(TreeNode.Weight)) }
            }
        };

        var grid = new TreeDataGrid { Source = source };
        var win = new Window { Content = grid, Width = 500, Height = 400 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        // Initially collapsed: only 2 roots
        Assert.Equal(2, source.Rows.Count);

        source.Expand(new IndexPath(0));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, source.Rows.Count);

        source.ExpandAll();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(6, source.Rows.Count);

        source.CollapseAll();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, source.Rows.Count);

        win.Close();
    }

    [AvaloniaFact]
    public void FlatSource_SortAndFilter_ReordersAndFiltersVisibleRows()
    {
        var items = new ObservableCollection<TreeNode>
        {
            new("Charlie", 3),
            new("Alpha", 1),
            new("Bravo", 2),
            new("Delta", 4)
        };

        var nameColumn = new TreeDataGridTextColumn { Header = "Name", Binding = new Binding(nameof(TreeNode.Name)) };
        var source = new FlatTreeDataGridSource<TreeNode>(items)
        {
            Columns =
            {
                nameColumn,
                new TreeDataGridTextColumn { Header = "Weight", Binding = new Binding(nameof(TreeNode.Weight)) }
            }
        };

        var grid = new TreeDataGrid { Source = source };
        var win = new Window { Content = grid, Width = 500, Height = 400 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(4, source.Rows.Count);

        // Sort ascending by Name
        Assert.True(source.SortBy(nameColumn, System.ComponentModel.ListSortDirection.Ascending));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Alpha", ((TreeNode)source.Rows[0].Model!).Name);
        Assert.Equal("Delta", ((TreeNode)source.Rows[3].Model!).Name);

        // Filter to Weight >= 3
        source.Filter(n => n.Weight >= 3);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, source.Rows.Count);
        Assert.Equal("Charlie", ((TreeNode)source.Rows[0].Model!).Name);
        Assert.Equal("Delta", ((TreeNode)source.Rows[1].Model!).Name);

        // Clear filter restores all 4 rows in sorted order
        source.Filter(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, source.Rows.Count);

        win.Close();
    }

    private sealed class CountingRecyclingTemplate(string tag, Func<TreeNode, Control> factory) : IRecyclingDataTemplate
    {
        public int FreshBuildCount { get; private set; }
        public int ReuseCount { get; private set; }
        public string Tag { get; } = tag;

        public bool Match(object? data) => data is TreeNode;

        public Control? Build(object? data) => Build(data, null);

        public Control? Build(object? data, Control? existing)
        {
            if (existing is not null)
            {
                Assert.Equal(Tag, existing.Tag);
                ReuseCount++;
                return existing;
            }

            FreshBuildCount++;
            var created = factory((TreeNode)data!);
            created.Tag = Tag;
            return created;
        }
    }

    [AvaloniaFact]
    public void MultiTemplateColumns_VerticalScrolling_RecyclesSubtreesInPlaceWithoutCrossColumnThrashing()
    {
        var items = new ObservableCollection<TreeNode>(
            Enumerable.Range(0, 200).Select(i => new TreeNode($"Command {i}", i)));

        var col1Template = new CountingRecyclingTemplate("col-name", _ =>
        {
            var tb = new TextBlock();
            tb.Bind(TextBlock.TextProperty, new Binding(nameof(TreeNode.Name)));
            return tb;
        });

        var col2Template = new CountingRecyclingTemplate("col-kbd", _ =>
            new Kbd { Keys = "Ctrl+Shift+P", Classes = { "compact" } });

        var col3Template = new CountingRecyclingTemplate("col-source", _ =>
        {
            var tb = new TextBlock();
            tb.Bind(TextBlock.TextProperty, new Binding(nameof(TreeNode.Weight)));
            return tb;
        });

        var source = new FlatTreeDataGridSource<TreeNode>(items)
        {
            Columns =
            {
                new TreeDataGridTemplateColumn { Header = "Command", Width = new GridLength(2, GridUnitType.Star), CellTemplate = col1Template },
                new TreeDataGridTemplateColumn { Header = "Shortcut", Width = new GridLength(1.3, GridUnitType.Star), CellTemplate = col2Template },
                new TreeDataGridTemplateColumn { Header = "Source", Width = new GridLength(90, GridUnitType.Pixel), CellTemplate = col3Template }
            }
        };

        var grid = new TreeDataGrid { Source = source };
        var win = new Window { Content = grid, Width = 720, Height = 320 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var initialCol1Builds = col1Template.FreshBuildCount;
        var initialCol2Builds = col2Template.FreshBuildCount;
        var initialCol3Builds = col3Template.FreshBuildCount;
        Assert.InRange(initialCol1Builds, 1, 20);

        var scrollViewer = grid.GetVisualDescendants().OfType<ScrollViewer>().First();

        for (var y = 28.0; y <= 3600.0; y += 28.0)
        {
            scrollViewer.Offset = new Vector(0, y);
            Dispatcher.UIThread.RunJobs();
        }

        for (var y = 3600.0; y >= 0.0; y -= 28.0)
        {
            scrollViewer.Offset = new Vector(0, y);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.True(col1Template.FreshBuildCount <= initialCol1Builds + 4, $"Expected <= {initialCol1Builds + 4} fresh builds, got {col1Template.FreshBuildCount}");
        Assert.True(col2Template.FreshBuildCount <= initialCol2Builds + 4, $"Expected <= {initialCol2Builds + 4} fresh builds, got {col2Template.FreshBuildCount}");
        Assert.True(col3Template.FreshBuildCount <= initialCol3Builds + 4, $"Expected <= {initialCol3Builds + 4} fresh builds, got {col3Template.FreshBuildCount}");
        Assert.True(col1Template.ReuseCount > 150);
        Assert.True(col2Template.ReuseCount > 150);
        Assert.True(col3Template.ReuseCount > 150);

        win.Close();
    }
}
