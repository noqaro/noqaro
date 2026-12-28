using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Noqaro.Workbench.Runtime;

namespace Noqaro.Workbench.Features.Settings;

public partial class EditorAssociationsView : UserControl
{
    public EditorAssociationsView()
    {
        InitializeComponent();
    }

    private void OnQuickAddKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is EditorAssociationsViewModel vm)
        {
            vm.AddRuleCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnInlinePatternKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: AssociationRowViewModel row })
            return;

        if (e.Key == Key.Enter)
        {
            row.CommitPatternEditAsync().ObserveBackground();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            row.RevertPatternEdit();
            e.Handled = true;
        }
    }

    private void OnInlinePatternLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: AssociationRowViewModel row })
            row.CommitPatternEditAsync().ObserveBackground();
    }
}
