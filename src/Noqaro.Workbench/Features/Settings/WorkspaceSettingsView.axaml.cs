using Avalonia.Controls;
using Avalonia.Input;

namespace Noqaro.Workbench.Features.Settings;

internal sealed partial class WorkspaceSettingsView : UserControl
{
    private readonly WorkspaceSettingsViewModel _viewModel;

    public WorkspaceSettingsView(WorkspaceSettingsViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnNewPatternKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _viewModel.AddRuleCommand.Execute(null);
        }
    }
}
