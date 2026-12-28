using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Shell.ToolWindows;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Features.Terminal;

internal sealed partial class TerminalCommands(
    ToolWindowHost toolWindows,
    TerminalViewModel terminal,
    IViewTabs viewTabs,
    TerminalProfileService profiles,
    WorkbenchTabHost tabs,
    DocumentCloseCoordinator closeCoordinator)
{

    [RelayCommand]
    public void Toggle() => toolWindows.Toggle(KnownWorkbenchIds.ToolWindows.Terminal);

    [RelayCommand]
    public void New()
    {
        var hadSessions = terminal.HasSessions;
        toolWindows.Show(KnownWorkbenchIds.ToolWindows.Terminal);
        if (hadSessions || !terminal.HasSessions)
            terminal.NewDefaultSession();
    }

    [RelayCommand]
    public Task NewInEditorAsync()
    {
        var key = profiles.CreateEditorInstanceKey(profiles.DefaultProfile);
        return viewTabs.OpenAsync<TerminalTabViewModel>(key);
    }

    [RelayCommand]
    public void Clear()
    {
        if (tabs.SelectedViewTab is { ViewModel: TerminalTabViewModel tabVm })
            tabVm.Session.Clear();
        else
            terminal.ClearActiveSession();
    }

    [RelayCommand]
    public Task CloseAsync()
    {
        if (tabs.SelectedViewTab is { ViewModel: TerminalTabViewModel } tab)
            return closeCoordinator.CloseTabAsync(tab);

        terminal.CloseActiveTab();
        return Task.CompletedTask;
    }
}
