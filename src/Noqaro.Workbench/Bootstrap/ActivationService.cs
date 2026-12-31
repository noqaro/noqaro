using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Noqaro.Kernel.Activation;
using R3;

namespace Noqaro.Workbench.Bootstrap;

internal sealed class ActivationService : IAsyncDisposable
{
    private readonly AsyncLock _activationLock = new();
    private readonly LifetimeDefinition _lifetime = new();
    private SingleInstanceChannel? _channel;

    private ActivationService(
        Window mainWindow,
        IServiceProvider services,
        Avalonia.Application application,
        ImmutableArray<string> initialTargets,
        SingleInstanceChannel? channel,
        Window? postEulaSplashWindow,
        ILogger logger,
        Task? startupPrerequisite)
    {
        _channel = channel;

        void QueueActivation(ActivationMessage message, ActivationOrigin origin) =>
            _lifetime.Lifetime.RunBackground(
                async ct =>
                {
                    using (await _activationLock.AcquireAsync(ct).ConfigureAwait(false))
                    {
                        if (startupPrerequisite is not null)
                            await startupPrerequisite.WaitAsync(ct).ConfigureAwait(false);

                        await Dispatcher.UIThread.InvokeAsync(() =>
                            DispatchOnUiAsync(message, origin, mainWindow, services, logger, ct));
                    }
                },
                ex => logger.LogWarning(ex, "Activation handling failed."));

        mainWindow.Opened += (_, _) =>
        {
            if (postEulaSplashWindow is WorkbenchSplashWindow splash)
            {
                _lifetime.Lifetime.RunBackground(
                    _ => splash.CompleteAndFadeOutAsync(),
                    ex => logger.LogWarning(ex, "Splash fade-out failed."));
            }
            else if (postEulaSplashWindow is not null)
            {
                Dispatcher.UIThread.Post(postEulaSplashWindow.Close, DispatcherPriority.Background);
            }

            if (!initialTargets.IsDefaultOrEmpty)
                QueueActivation(new ActivationMessage.OpenTargets(initialTargets), ActivationOrigin.ColdStart);

            channel?.Activations
                .Subscribe(msg => QueueActivation(msg, ActivationOrigin.ExternalInstance))
                .AttachTo(_lifetime.Lifetime);

            if (application.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            {
                EventHandler<ActivatedEventArgs> onActivated = (_, evt) =>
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

                activatable.Activated += onActivated;
                _lifetime.Lifetime.OnTermination(() => activatable.Activated -= onActivated);
            }
        };
    }

    public static ActivationService Start(
        Window mainWindow,
        IServiceProvider services,
        Avalonia.Application application,
        ImmutableArray<string> initialTargets,
        SingleInstanceChannel? channel,
        Window? postEulaSplashWindow,
        ILogger logger,
        Task? startupPrerequisite = null) =>
        new(mainWindow, services, application, initialTargets, channel, postEulaSplashWindow, logger, startupPrerequisite);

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
        _lifetime.Dispose();
        if (Interlocked.Exchange(ref _channel, null) is { } channel)
            await channel.DisposeAsync().ConfigureAwait(false);

        _activationLock.Dispose();
    }
}
