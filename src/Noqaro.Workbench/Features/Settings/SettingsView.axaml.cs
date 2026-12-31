using Avalonia.Controls;
using Avalonia.Input;
using Noqaro.Extensibility;
using Noqaro.Jewel.Assists;

namespace Noqaro.Workbench.Features.Settings;

internal sealed partial class SettingsView : UserControl, IDisposable
{
    private readonly SettingsViewModel _viewModel;

    public SettingsView()
    {
        InitializeComponent();
        _viewModel = null!;
    }

    internal SettingsView(
        ExtensionRegistry extensions,
        ContributionRegistry contributions,
        ILocalization localization,
        IUiDispatcher ui,
        ProductIdentity product)
    {
        InitializeComponent();
        SpeedSearch.SetItemTextSelector(
            NavigationTree,
            static item => item is SettingsNavNode node ? node.Title : string.Empty);

        _viewModel = new SettingsViewModel(extensions, contributions, localization, ui, product);
        DataContext = _viewModel;
    }

    internal Control InitialFocusTarget => NavigationTree;

    internal void SelectTarget(string? targetKey) => _viewModel.SelectTarget(targetKey);

    internal Task<bool> CanCloseAsync() => _viewModel.CanCloseAsync();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            SearchBox.Focus(NavigationMethod.Directional);
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }

    public void Dispose() => _viewModel.Dispose();
}
