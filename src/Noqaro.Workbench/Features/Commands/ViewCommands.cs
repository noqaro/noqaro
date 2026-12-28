using Avalonia.Styling;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.ToolWindows;
using Noqaro.Workbench.Chrome;

namespace Noqaro.Workbench.Features.Commands;

internal sealed partial class ViewCommands(
    WorkbenchStore store,
    ToolWindowHost toolWindows,
    WindowFocusService focusService,
    ISettings settings)
{
    public static readonly CommandId FocusNextPaneId = new($"{HostContract.WorkbenchOwnerId}/view.focus-next-pane");

    [RelayCommand]
    public void SearchEverywhere() => store.OpenCommandPalette(CommandPaletteScope.All);

    [RelayCommand]
    public void OpenCommandPalette() => store.OpenCommandPalette(CommandPaletteScope.Commands);

    [RelayCommand]
    public void OpenFilePalette() => store.OpenCommandPalette(CommandPaletteScope.Files);

    [RelayCommand]
    public void OpenToolWindowsPalette() => store.OpenCommandPalette(CommandPaletteScope.Tools);

    [RelayCommand]
    public void ToggleLeftSidebar() => toolWindows.TogglePane(ToolWindowLocation.Left);

    [RelayCommand]
    public void ToggleBottomPanel() => toolWindows.TogglePane(ToolWindowLocation.Bottom);

    [RelayCommand]
    public void ToggleRightSidebar() => toolWindows.TogglePane(ToolWindowLocation.Right);

    [RelayCommand]
    public void FocusNextPane() => focusService.CycleFocusedPane(backwards: false);

    [RelayCommand]
    public void FocusPreviousPane() => focusService.CycleFocusedPane(backwards: true);

    [RelayCommand]
    public Task ToggleThemeAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var next = Avalonia.Application.Current?.ActualThemeVariant == ThemeVariant.Dark
            ? ThemeMode.Light
            : ThemeMode.Dark;
        return settings.SetAsync(AppearanceSettings.Theme, next);
    }
}
