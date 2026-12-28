using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Features.Diagnostics;

internal sealed partial class ContributionsCommands(IViewTabs viewTabs)
{
    [RelayCommand]
    public Task OpenAsync() => viewTabs.OpenAsync(KnownWorkbenchIds.ViewTabs.Contributions);
}
