using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Bootstrap;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Features.About;

internal sealed partial class AboutCommands(IWorkbenchNavigator navigator)
{
    [RelayCommand]
    public Task OpenAsync(CancellationToken ct) => navigator.ShowAboutAsync(ct);
}

internal sealed class AboutDialogLauncher(
    WorkbenchWindowHost windowHost,
    WorkbenchProductInfoProvider productInfo,
    ILocalization localization)
{
    public async Task ShowAboutAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var window = new AboutWindow(productInfo, localization);
        if (windowHost.Window is { } ownerWindow)
            await window.ShowDialog(ownerWindow);
        else
            window.Show();
    }
}
