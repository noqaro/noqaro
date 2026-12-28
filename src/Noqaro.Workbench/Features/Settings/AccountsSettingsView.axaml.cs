using Avalonia.Controls;

namespace Noqaro.Workbench.Features.Settings;

internal sealed partial class AccountsSettingsView : UserControl
{
    public AccountsSettingsView(AccountsSettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
