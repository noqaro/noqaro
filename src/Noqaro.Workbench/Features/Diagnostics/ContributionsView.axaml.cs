using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Noqaro.Workbench.Runtime;
using Noqaro.Jewel.Controls;

namespace Noqaro.Workbench.Features.Diagnostics;

public partial class ContributionsView : UserControl
{
    public ContributionsView()
    {
        InitializeComponent();
        if (ContributionsGrid.Columns.FirstOrDefault() is TreeDataGridHierarchicalExpanderColumn expanderColumn)
        {
            expanderColumn.CompareAscending = CompareNodesAscending;
            expanderColumn.CompareDescending = CompareNodesDescending;
        }
    }

    private void OnCopyIdClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ContributionsViewModel { SelectedIdentifier: { Length: > 0 } id } &&
            TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            clipboard.SetTextAsync(id).ObserveBackground();
        }
    }

    private static int CompareNodesAscending(object? left, object? right) =>
        string.Compare(
            (left as ContributionTreeNode)?.Name,
            (right as ContributionTreeNode)?.Name,
            StringComparison.OrdinalIgnoreCase);

    private static int CompareNodesDescending(object? left, object? right) =>
        CompareNodesAscending(right, left);
}
