using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Noqaro.Jewel.Assists;

namespace Noqaro.Workbench.Features.FileAssociations;

public partial class FileAssociationsView : UserControl
{
    public FileAssociationsView()
    {
        InitializeComponent();

        SpeedSearch.SetItemTextSelector(
            FlatGrid,
            static item => item is PatternRowViewModel row ? $"{row.Pattern} {row.EditorSummary}" : string.Empty);

        SpeedSearch.SetItemTextSelector(
            GroupedGrid,
            static item => item is AssociationTreeNodeViewModel node ? $"{node.Title} {node.Detail}" : string.Empty);

        SpeedSearch.SetItemTextSelector(
            AssignedEditorList,
            static item => item is EditorPickerItemViewModel ed ? $"{ed.DisplayName} {ed.ProviderSubtitle}" : string.Empty);

        SpeedSearch.SetItemTextSelector(
            NewEditorList,
            static item => item is EditorPickerItemViewModel ed ? $"{ed.DisplayName} {ed.ProviderSubtitle}" : string.Empty);
    }

    private void OnNewAssociationButtonClicked(object? sender, RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (NewPatternBox.IsEffectivelyVisible)
            {
                NewPatternBox.Focus();
                NewPatternBox.CaretIndex = NewPatternBox.Text?.Length ?? 0;
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnNewPatternKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not FileAssociationsViewModel { Inspector: var inspector })
            return;

        if (e.Key == Key.Enter && inspector.CommitCreateCommand.CanExecute(null))
        {
            inspector.CommitCreateCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            inspector.CancelCreateCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnEditCustomPatternKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not FileAssociationsViewModel { Inspector: var inspector })
            return;

        if (e.Key == Key.Enter)
        {
            inspector.CommitCustomPatternEditCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            inspector.CancelCustomPatternEditCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnEditCustomPatternLostFocus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is FileAssociationsViewModel { Inspector: var inspector })
            inspector.CommitOrRevertCustomPatternOnFocusLostCommand.Execute(null);
    }
}
