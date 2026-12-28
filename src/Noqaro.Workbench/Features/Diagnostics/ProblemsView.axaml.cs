using Avalonia.Controls;
using Avalonia.Input;

namespace Noqaro.Workbench.Features.Diagnostics;

public partial class ProblemsView : UserControl
{
    public ProblemsView()
    {
        InitializeComponent();
    }

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is ProblemsViewModel vm && vm.SelectedItem is { } item)
            vm.ActivateItem(item);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is ProblemsViewModel vm && vm.SelectedItem is { } item)
        {
            vm.ActivateItem(item);
            e.Handled = true;
        }
    }
}
