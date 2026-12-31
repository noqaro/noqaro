using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Platform.Activation;
using Noqaro.Workbench.Runtime;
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
        ImmutableArray<string> initialTargets,
        SingleInstanceActivationBridge? bridge,
        Window? postEulaSplashWindow,
        ILogger logger,
        Task? startupPrerequisite)
    {
        _bridge = bridge;

        void QueueActivation(ActivationMessage message, ActivationOrigin origin) =>
            _activationQueue.EnqueueAsync(async ct =>
                {
                    if (startupPrerequisite is not null)
                        await startupPrerequisite.WaitAsync(ct).ConfigureAwait(false);

                    await Dispatcher.UIThread.InvokeAsync(() =>
                        DispatchOnUiAsync(message, origin, mainWindow, services, logger, ct));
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

            if (!initialTargets.IsDefaultOrEmpty)
                QueueActivation(new ActivationMessage.OpenTargets(initialTargets), ActivationOrigin.ColdStart);

            _bridgeSubscription = bridge?.Activations.Subscribe(
                msg => QueueActivation(msg, ActivationOrigin.ExternalInstance));

            if (application.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            {
                activatable.Activated += (_, evt) =>
                {
                    switch (evt)
                    {
                        case ProtocolActivatedEventArgs protocol:
                            QueueActivation(
                                new ActivationMessage.OpenTargets([protocol.Uri.OriginalString]),
                                ActivationOrigin.SystemEvent);
                            break;

                        case FileActivatedEventArgs files when files.Files.Count > 0:
                            var paths = files.Files
                                .Select(static f => f.Path.LocalPath)
                                .Where(static p => !string.IsNullOrWhiteSpace(p))
                                .ToImmutableArray();
                            if (!paths.IsEmpty)
                            {
                                QueueActivation(
                                    new ActivationMessage.OpenTargets(paths),
                                    ActivationOrigin.SystemEvent);
                            }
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
        ImmutableArray<string> initialTargets,
        SingleInstanceActivationBridge? bridge,
        Window? postEulaSplashWindow,
        ILogger logger,
        Task? startupPrerequisite = null) =>
        new(mainWindow, services, application, initialTargets, bridge, postEulaSplashWindow, logger, startupPrerequisite);

    private static async Task DispatchOnUiAsync(
        ActivationMessage message,
        ActivationOrigin origin,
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

            switch (message)
            {
                case ActivationMessage.FocusWindow:
                    return;

                case ActivationMessage.OpenTargets(var targets):
                    var dispatcher = services.GetRequiredService<ActivationTargetDispatcher>();
                    await dispatcher.DispatchAsync(targets, origin, ct).ConfigureAwait(false);
                    return;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to process OS activation message '{Message}'.", message);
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
