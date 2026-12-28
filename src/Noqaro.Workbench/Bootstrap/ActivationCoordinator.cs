using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Activation;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Platform.Activation;
using R3;

namespace Noqaro.Workbench.Bootstrap;

internal sealed class ActivationCoordinator : IAsyncDisposable
{
    private readonly SerialQueue _activationQueue = new();
    private SingleInstanceActivationBridge? _bridge;
    private IDisposable? _bridgeSubscription;

    private ActivationCoordinator(
        Window mainWindow,
        IServiceProvider services,
        Avalonia.Application application,
        string? initialPayload,
        SingleInstanceActivationBridge? bridge,
        Window? postEulaSplashWindow,
        ILogger logger,
        Task? startupPrerequisite)
    {
        _bridge = bridge;

        void QueueActivation(string? payload, bool isInitial = false) =>
            _activationQueue.EnqueueAsync(async ct =>
                {
                    if (startupPrerequisite is not null)
                        await startupPrerequisite.WaitAsync(ct).ConfigureAwait(false);

                    await Dispatcher.UIThread.InvokeAsync(() =>
                        DispatchOnUiAsync(payload, isInitial, mainWindow, services, logger, ct));
                })
                .ObserveBackground(ex => logger.LogWarning(ex, "Activation handling failed."));

        mainWindow.Opened += (_, _) =>
        {
            if (postEulaSplashWindow is WorkbenchSplashWindow splash)
            {
                splash.CompleteAndFadeOutAsync()
                    .ObserveBackground(ex => logger.LogWarning(ex, "Splash fade-out failed."));
            }
            else if (postEulaSplashWindow is not null)
            {
                Dispatcher.UIThread.Post(postEulaSplashWindow.Close, DispatcherPriority.Background);
            }

            if (initialPayload is not null)
                QueueActivation(initialPayload, isInitial: true);

            _bridgeSubscription = bridge?.Activations.Subscribe(payload => QueueActivation(payload));
            if (application.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            {
                activatable.Activated += (_, evt) =>
                {
                    switch (evt)
                    {
                        case ProtocolActivatedEventArgs protocol:
                            QueueActivation(protocol.Uri.OriginalString);
                            break;
                        case FileActivatedEventArgs files when files.Files.Count > 0:
                            QueueActivation(files.Files[0].Path.LocalPath);
                            break;
                    }
                };
            }
        };
    }

    public static ActivationCoordinator Start(
        Window mainWindow,
        IServiceProvider services,
        Avalonia.Application application,
        string? initialPayload,
        SingleInstanceActivationBridge? bridge,
        Window? postEulaSplashWindow,
        ILogger logger,
        Task? startupPrerequisite = null) =>
        new(mainWindow, services, application, initialPayload, bridge, postEulaSplashWindow, logger, startupPrerequisite);

    private static async Task DispatchOnUiAsync(
        string? payload,
        bool isInitial,
        Window mainWindow,
        IServiceProvider services,
        ILogger logger,
        CancellationToken ct)
    {
        try
        {
            if (mainWindow.WindowState == WindowState.Minimized)
                mainWindow.WindowState = WindowState.Normal;
            mainWindow.Activate();

            if (string.IsNullOrWhiteSpace(payload))
                return;

            var product = services.GetRequiredService<ProductIdentity>();
            var trimmed = payload.Trim();
            if (trimmed.StartsWith($"{product.UriScheme}:", StringComparison.OrdinalIgnoreCase))
            {
                var dispatcher = services.GetRequiredService<AppUriDispatcher>();
                await dispatcher.DispatchUriAsync(trimmed, ct).ConfigureAwait(false);
                return;
            }

            var targetPath = Path.GetFullPath(trimmed);
            var fileSystems = services.GetRequiredService<FileSystemRegistry>();
            var resource = fileSystems.FromLocalPath(targetPath);

            if (File.Exists(targetPath) &&
                targetPath.EndsWith(HostContract.PackageFileExtension, StringComparison.OrdinalIgnoreCase))
            {
                var dispatcher = services.GetRequiredService<AppUriDispatcher>();
                await dispatcher.DispatchIntentAsync(
                    new InstallExtensionPackageIntent(resource),
                    ct).ConfigureAwait(false);
                return;
            }

            var workspace = services.GetRequiredService<WorkspaceService>();
            if (File.Exists(targetPath) && targetPath.EndsWith(product.WorkspaceFileExtension, StringComparison.OrdinalIgnoreCase))
            {
                var transfer = services.GetRequiredService<Noqaro.Workbench.Features.Workspace.WorkspaceManifestTransferService>();
                var imported = await transfer.ImportFromFileAsync(resource, ct).ConfigureAwait(false);
                if (imported is not null)
                {
                    var viewTabs = services.GetRequiredService<IViewTabs>();
                    await Dispatcher.UIThread.InvokeAsync(() => viewTabs.OpenAsync(Shell.Windowing.KnownWorkbenchIds.ViewTabs.Workspaces));
                }
            }
            else if (File.Exists(targetPath))
            {
                var editors = services.GetRequiredService<IEditors>();
                var opened = await editors.OpenAsync(resource, chooseEditor: false, ct).ConfigureAwait(false);
                if (isInitial && workspace.Current.IsEmpty && opened.Value is ResourceOpened)
                {
                    var toolWindows = services.GetRequiredService<Shell.ToolWindows.ToolWindowHost>();
                    if (toolWindows is { IsLeftPaneVisible: true })
                        await Dispatcher.UIThread.InvokeAsync(() => toolWindows.TogglePane(ToolWindowLocation.Left));
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to process OS activation payload '{Payload}'.", payload);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _bridgeSubscription, null)?.Dispose();
        if (Interlocked.Exchange(ref _bridge, null) is { } bridge)
            await bridge.DisposeAsync().ConfigureAwait(false);

        _activationQueue.Dispose();
    }
}
