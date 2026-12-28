using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Noqaro.Workbench.Runtime;

namespace Noqaro.Workbench.Features.Settings;

public partial class AppearanceSettingsView : UserControl
{
    public AppearanceSettingsView()
    {
        InitializeComponent();
    }

    private AppearanceSettingsViewModel? ViewModel => DataContext as AppearanceSettingsViewModel;

    private void OnBrowseBackgroundClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
            vm.BrowseBackgroundImageAsync().ObserveBackground();
    }

    private void OnRecentImagesClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { HasRecentBackgroundImages: true } vm)
            return;

        var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight, VerticalOffset = 2 };
        foreach (var uri in vm.RecentBackgroundImages)
        {
            var captured = uri;
            var item = new MenuItem { Header = captured.ToString() };
            item.Click += (_, _) => vm.SetBackgroundImageAsync(captured).ObserveBackground();
            flyout.Items.Add(item);
        }

        flyout.Items.Add(new Separator());
        var clearItem = new MenuItem { Header = vm.Localize(L10n.Keys.AppearanceBgRecentClear) };
        clearItem.Classes.Add("danger");
        clearItem.Click += (_, _) => vm.ClearRecentBackgroundImagesAsync().ObserveBackground();
        flyout.Items.Add(clearItem);

        flyout.ShowAt(BackgroundPathBox);
    }

    private void OnBackgroundPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } vm)
        {
            vm.CommitBackgroundPathCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnBackgroundPathLostFocus(object? sender, RoutedEventArgs e) =>
        ViewModel?.CommitBackgroundPathCommand.Execute(null);
}
