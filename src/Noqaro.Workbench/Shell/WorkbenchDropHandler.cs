using Avalonia.Platform.Storage;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Workspace;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Features.Keyboard;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Shell;

internal sealed class WorkbenchDropHandler(
    ProductIdentity product,
    FileSystemRegistry fileSystems,
    IEditors editors,
    Extensibility.ExtensionManager extensionManager,
    Activation.IAppUriConfirmationPort confirmation,
    IWorkbenchNavigator navigator)
{
    public async Task HandleDroppedItemsAsync(IStorageItem[] items)
    {
        var fileFs = fileSystems.TryGet(ResourceScheme.File);
        if (fileFs is null)
            return;

        foreach (var item in items)
        {
            var localPath = item.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(localPath) ||
                !File.Exists(localPath) ||
                localPath.EndsWith(product.WorkspaceFileExtension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fullPath = Path.GetFullPath(localPath);
            if (fullPath.EndsWith(HostContract.PackageFileExtension, StringComparison.OrdinalIgnoreCase))
            {
                await HandleDroppedPackageAsync(fullPath);
                continue;
            }

            var resource = ResourceUri.File(await fileFs.ConvertPathFromInternalAsync(fullPath).ConfigureAwait(false));
            await editors.OpenAsync(resource, chooseEditor: false);
        }
    }

    private async Task HandleDroppedPackageAsync(string packageFilePath)
    {
        ExtensionManifest manifest;
        try
        {
            manifest = await extensionManager.InspectPackageManifestAsync(packageFilePath);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            await confirmation.ShowUriNoticeAsync(product.DisplayName, ex.Message, MessageKind.Warning);
            return;
        }

        var decision = await confirmation.ConfirmInstallPackageAsync(manifest, packageFilePath);
        if (!decision.Confirmed)
            return;

        var result = await extensionManager.InstallPackageAsync(packageFilePath, overwrite: false);
        if (result.Value is Extensibility.ExtensionAlreadyExists exists)
        {
            var replaceDecision = await confirmation.ConfirmReplaceExtensionAsync(exists.Existing, exists.Incoming);
            if (!replaceDecision.Confirmed)
                return;

            result = await extensionManager.InstallPackageAsync(packageFilePath, overwrite: true);
        }

        switch (result.Value)
        {
            case Extensibility.ExtensionInstallRejected rejected:
                await confirmation.ShowUriNoticeAsync(product.DisplayName, rejected.Reason, MessageKind.Warning);
                break;

            case Extensibility.ExtensionStaged staged:
                await navigator.ShowExtensionsAsync(staged.Entry.Id);
                break;
        }
    }
}

internal sealed class MainWindowServices(
    ProductIdentity product,
    WorkbenchStore store,
    WorkbenchWindowHost windowHost,
    WorkbenchRestartSignal restartSignal,
    WindowFocusService focusService,
    DocumentCloseCoordinator closeCoordinator,
    KeyboardShortcutRouter shortcutRouter,
    KeyBindingService keyBindings,
    ICommandTargetProvider commandTargets,
    WorkbenchDropHandler dropHandler,
    IUiDispatcher ui,
    ILogger<MainWindow> logger)
{
    public ProductIdentity Product { get; } = product;
    public WorkbenchStore Store { get; } = store;
    public WorkbenchWindowHost WindowHost { get; } = windowHost;
    public WorkbenchRestartSignal RestartSignal { get; } = restartSignal;
    public WindowFocusService FocusService { get; } = focusService;
    public DocumentCloseCoordinator CloseCoordinator { get; } = closeCoordinator;
    public KeyboardShortcutRouter ShortcutRouter { get; } = shortcutRouter;
    public KeyBindingService KeyBindings { get; } = keyBindings;
    public ICommandTargetProvider CommandTargets { get; } = commandTargets;
    public WorkbenchDropHandler DropHandler { get; } = dropHandler;
    public IUiDispatcher Ui { get; } = ui;
    public ILogger<MainWindow> Logger { get; } = logger;
}
