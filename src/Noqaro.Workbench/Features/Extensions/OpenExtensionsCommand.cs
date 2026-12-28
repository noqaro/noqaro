using CommunityToolkit.Mvvm.Input;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Features.Extensions;

internal sealed partial class ExtensionCommands(IWorkbenchNavigator navigator)
{
    [RelayCommand]
    public Task OpenAsync(CancellationToken ct) =>
        navigator.ShowExtensionsAsync(focusExtensionId: null, ct);
}
