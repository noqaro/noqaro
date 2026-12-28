using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;
using Noqaro.Workbench.Workspace;
using R3;

namespace Noqaro.Workbench.Features.Workspace;

internal sealed partial class WorkspaceCommands : IDisposable
{
    private readonly IViewTabs _viewTabs;
    private readonly WorkspaceMountDialogService _mountDialogs;
    private readonly WorkspaceManifestTransferService _transfer;
    private readonly WorkspaceService _workspace;
    private readonly IDisposable _workspaceSubscription;

    public WorkspaceCommands(
        IViewTabs viewTabs,
        WorkspaceMountDialogService mountDialogs,
        WorkspaceManifestTransferService transfer,
        WorkspaceService workspace,
        IUiDispatcher ui)
    {
        _viewTabs = viewTabs;
        _mountDialogs = mountDialogs;
        _transfer = transfer;
        _workspace = workspace;

        _workspaceSubscription = _workspace.HostState.Skip(1).Subscribe(_ => ui.Post(() =>
        {
            MountFolderCommand.NotifyCanExecuteChanged();
            ExportManifestCommand.NotifyCanExecuteChanged();
            CloseCommand.NotifyCanExecuteChanged();
        }));
    }

    public bool HasActiveWorkspace => _workspace.Current.Id is not null;
    public bool CanCloseWorkspace => !_workspace.Current.IsEmpty;

    [RelayCommand]
    public Task ManageAsync() => _viewTabs.OpenAsync(KnownWorkbenchIds.ViewTabs.Workspaces);

    [RelayCommand(CanExecute = nameof(HasActiveWorkspace))]
    public async Task MountFolderAsync(CancellationToken ct)
    {
        if (_workspace.Current.Id is { } id)
            await _mountDialogs.ShowAddMountAsync(id, ct);
    }

    [RelayCommand]
    public async Task ImportManifestAsync(CancellationToken ct)
    {
        var imported = await _transfer.ImportFromPickerAsync(ct);
        if (imported is not null)
            await _viewTabs.OpenAsync(KnownWorkbenchIds.ViewTabs.Workspaces);
    }

    [RelayCommand(CanExecute = nameof(HasActiveWorkspace))]
    public async Task ExportManifestAsync(CancellationToken ct)
    {
        if (_workspace.Current.Id is { } id)
            await _transfer.ExportWorkspaceAsync(id, ct);
    }

    [RelayCommand(CanExecute = nameof(CanCloseWorkspace))]
    public async Task CloseAsync(CancellationToken ct)
    {
        if (await _mountDialogs.ConfirmCloseWorkspaceAsync())
            await _workspace.CloseAsync(ct);
    }

    public void Dispose() => _workspaceSubscription.Dispose();
}
