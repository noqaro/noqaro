using System.Collections.Immutable;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Workbench.Bootstrap;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Features.Keyboard;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Shell;

internal sealed class WorkbenchDropHandler(ActivationTargetDispatcher targetDispatcher)
{
    public Task HandleDroppedItemsAsync(IStorageItem[] items)
    {
        if (items.Length == 0)
            return Task.CompletedTask;

        var paths = ImmutableArray.CreateBuilder<string>(items.Length);
        foreach (var item in items)
        {
            var localPath = item.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
                paths.Add(localPath);
        }

        return paths.Count == 0
            ? Task.CompletedTask
            : targetDispatcher.DispatchAsync(paths.ToImmutable(), ActivationOrigin.WindowDrop);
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
