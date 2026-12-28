using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Features.Keymap;

internal sealed partial class KeymapCommands(IViewTabs viewTabs)
{
    [RelayCommand]
    public Task OpenAsync() => viewTabs.OpenAsync(KnownWorkbenchIds.ViewTabs.Keymap);
}
