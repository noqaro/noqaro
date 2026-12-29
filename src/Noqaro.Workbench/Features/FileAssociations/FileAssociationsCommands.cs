using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Features.FileAssociations;

internal sealed partial class FileAssociationsCommands(IViewTabs viewTabs)
{
    [RelayCommand]
    public Task OpenAsync() => viewTabs.OpenAsync(KnownWorkbenchIds.ViewTabs.FileAssociations);
}
